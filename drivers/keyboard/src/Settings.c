/*
 * Orchard keyboard driver: the FnMapping registry value and the diagnostics values.
 *
 * FnMapping lives under HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\
 * Parameters (REG_SZ "LeftCtrl" | "F24" | "None", or REG_DWORD 0 | 1 | 2). The driver watches the key,
 * so a change applies to the next report without restarting the keyboard. LockMapping (1.6.0.0, same key):
 * REG_SZ "Delete" (default, also when missing) | "None", or REG_DWORD 0 | 1: what the lock key does.
 * ModifierLayout (1.7.0.0, same key): REG_SZ "Native" (default, also when missing) | "SwapCommandOption" |
 * "SwapCommandControl", or REG_DWORD 0 | 2 | 1: which modifier keys trade places in the report.
 *
 * Diagnostics (under the device's hardware key): once per start, the report descriptor and where the Fn
 * bit was found; while running, OrchardGuardStats, the key-state guard's counters (polls, corrections of
 * lost reports, all-keys-up reports, reader failures). No key presses are ever written anywhere.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

/* Reads a REG_SZ or REG_DWORD setting under Parameters. Returns 1 with *Number for a DWORD, 2 with Text
   (ASCII, cut to TextSize - 1 characters; *TooLong then says the value was longer), 0 if missing. */
static int ReadSetting(_In_ PDEVICE_CONTEXT Context, _In_z_ PCWSTR Name, _Out_ DWORD* Number,
                       _Out_writes_z_(TextSize) char* Text, _In_ size_t TextSize, _Out_ BOOL* TooLong)
{
    BYTE data[64];
    DWORD type = 0;
    DWORD size = sizeof(data) - sizeof(WCHAR);

    *Number = 0;
    *TooLong = FALSE;
    Text[0] = 0;
    RtlZeroMemory(data, sizeof(data));
    if (Context->ParametersKey == NULL ||
        RegQueryValueExW(Context->ParametersKey, Name, NULL, &type, data, &size) != ERROR_SUCCESS) {
        return 0;
    }
    if (type == REG_DWORD && size == sizeof(DWORD)) {
        *Number = *(DWORD*)data;
        return 1;
    }
    if (type == REG_SZ || type == REG_EXPAND_SZ) {
        const WCHAR* w = (const WCHAR*)data;
        size_t i;
        for (i = 0; i < TextSize - 1 && w[i] != 0; i++) {
            Text[i] = (w[i] < 0x80) ? (char)w[i] : '?';
        }
        Text[i] = 0;
        *TooLong = (w[i] != 0);
        return 2;
    }
    return 0;
}

static VOID ReadMode(_In_ PDEVICE_CONTEXT Context)
{
    FNREMAP_MODE mode = FnRemapLeftCtrl;
    int lockNone = 0;
    int swap = 0;
    DWORD number;
    char text[32];
    BOOL tooLong;
    int kind;

    kind = ReadSetting(Context, ORCHARD_MAPPING_VALUE, &number, text, sizeof(text), &tooLong);
    if (kind == 1) {
        mode = FnRemapModeFromNumber(number);
    } else if (kind == 2) {
        mode = tooLong ? FnRemapLeftCtrl : FnRemapParseMode(text);
    }

    /* 1.6.0.0: the lock key. Missing or unknown means Delete. */
    kind = ReadSetting(Context, ORCHARD_LOCK_VALUE, &number, text, sizeof(text), &tooLong);
    if (kind == 1) {
        lockNone = FnRemapLockModeFromNumber(number);
    } else if (kind == 2) {
        lockNone = tooLong ? 0 : FnRemapParseLockMode(text);
    }

    /* 1.7.0.0: the modifier swap. Missing or unknown means no swap. */
    kind = ReadSetting(Context, ORCHARD_MODIFIER_VALUE, &number, text, sizeof(text), &tooLong);
    if (kind == 1) {
        swap = FnRemapModifierLayoutFromNumber(number);
    } else if (kind == 2) {
        swap = tooLong ? 0 : FnRemapParseModifierLayout(text);
    }
    InterlockedExchange(&Context->Mode, (LONG)FNREMAP_WITH_LAYOUT(FNREMAP_MAKE_MODE(mode, lockNone), swap));

    /* Opt-in trace (report IDs, lengths and the Fn bit only): DWORD DiagTrace = 1. */
    {
        DWORD trace = 0;
        DWORD traceSize = sizeof(trace);
        DWORD type = 0;
        if (Context->ParametersKey == NULL ||
            RegQueryValueExW(Context->ParametersKey, ORCHARD_TRACE_VALUE, NULL, &type, (LPBYTE)&trace, &traceSize) != ERROR_SUCCESS ||
            type != REG_DWORD) {
            trace = 0;
        }
        InterlockedExchange(&Context->TraceEnabled, trace == 1 ? 1 : 0);
    }
}

#ifndef REG_NOTIFY_THREAD_AGNOSTIC
#define REG_NOTIFY_THREAD_AGNOSTIC 0x10000000L
#endif

static BOOL ArmWatch(_In_ PDEVICE_CONTEXT Context)
{
    if (Context->ParametersKey == NULL || Context->ParametersEvent == NULL || Context->ParametersWait == NULL) {
        return FALSE;
    }
    /* Thread-agnostic: the registration must outlive the thread-pool thread that made it. */
    if (RegNotifyChangeKeyValue(Context->ParametersKey, FALSE, REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                                Context->ParametersEvent, TRUE) != ERROR_SUCCESS) {
        return FALSE;
    }
    SetThreadpoolWait(Context->ParametersWait, Context->ParametersEvent, NULL);
    return TRUE;
}

/* 1.7.0.0: the key is missing (an install that recreated the service key had not written it back yet) or could
   not be watched: look again in ORCHARD_SETTINGS_RETRY_MS, so values written later still apply without a restart
   of the keyboard. Before 1.7.0.0 a device that started without the key kept the defaults until it restarted. */
static VOID ScheduleRetry(_In_ PDEVICE_CONTEXT Context)
{
    FILETIME due;
    ULARGE_INTEGER relative;
    if (Context->ParametersRetry == NULL || InterlockedCompareExchange(&Context->WatchStopping, 0, 0)) {
        return;
    }
    relative.QuadPart = (ULONGLONG)(-(LONGLONG)ORCHARD_SETTINGS_RETRY_MS * 10000LL); /* negative: relative time */
    due.dwLowDateTime = relative.LowPart;
    due.dwHighDateTime = relative.HighPart;
    SetThreadpoolTimer(Context->ParametersRetry, &due, 0, 0);
}

/* Opens the Parameters key again: adding a driver package (pnputil) can delete and recreate the service key with
   Parameters under it, and a handle to the old key never sees the values written into the new one. Returns TRUE
   if the key is open now. */
static BOOL ReopenKey(_In_ PDEVICE_CONTEXT Context)
{
    HKEY fresh = NULL;
    HKEY old = Context->ParametersKey;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, ORCHARD_PARAMETERS_KEY, 0, KEY_QUERY_VALUE | KEY_NOTIFY, &fresh) != ERROR_SUCCESS) {
        fresh = NULL; /* gone: the defaults apply, as for a missing value */
    }
    Context->ParametersKey = fresh;
    if (old != NULL) {
        RegCloseKey(old);
    }
    return fresh != NULL;
}

/* Reads the settings (again), applies them to what Windows holds now and watches the key, or retries later. */
static VOID Refresh(_In_ PDEVICE_CONTEXT Context, _In_ BOOL Resend)
{
    BOOL open = ReopenKey(Context);
    ReadMode(Context); /* default LeftCtrl, Delete, Native when the key or a value is missing */
    if (Resend) {
        /* Apply the new mapping to what Windows holds now, not only to the next key press: switching to
           None releases an added Left Ctrl at once (the installer uses this as its emergency stop), and a new
           ModifierLayout moves a held modifier to its new meaning. */
        OrchardResendForMode(Context);
    }
    if (!open || !ArmWatch(Context)) {
        ScheduleRetry(Context);
    }
}

static VOID CALLBACK OnParametersChanged(_Inout_ PTP_CALLBACK_INSTANCE Instance, _Inout_opt_ PVOID Param,
                                         _Inout_ PTP_WAIT Wait, _In_ TP_WAIT_RESULT WaitResult)
{
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)Param;
    UNREFERENCED_PARAMETER(Instance);
    UNREFERENCED_PARAMETER(Wait);
    UNREFERENCED_PARAMETER(WaitResult);
    if (ctx == NULL || InterlockedCompareExchange(&ctx->WatchStopping, 0, 0)) {
        return;
    }
    Refresh(ctx, TRUE);
}

static VOID CALLBACK OnSettingsRetry(_Inout_ PTP_CALLBACK_INSTANCE Instance, _Inout_opt_ PVOID Param,
                                     _Inout_ PTP_TIMER Timer)
{
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)Param;
    UNREFERENCED_PARAMETER(Instance);
    UNREFERENCED_PARAMETER(Timer);
    if (ctx == NULL || InterlockedCompareExchange(&ctx->WatchStopping, 0, 0)) {
        return;
    }
    Refresh(ctx, TRUE);
}

VOID OrchardSettingsStart(_In_ PDEVICE_CONTEXT Context)
{
    InterlockedExchange(&Context->WatchStopping, 0);
    if (Context->ParametersEvent == NULL) {
        Context->ParametersEvent = CreateEventW(NULL, FALSE, FALSE, NULL);
    }
    if (Context->ParametersWait == NULL && Context->ParametersEvent != NULL) {
        Context->ParametersWait = CreateThreadpoolWait(OnParametersChanged, Context, NULL);
    }
    if (Context->ParametersRetry == NULL) {
        Context->ParametersRetry = CreateThreadpoolTimer(OnSettingsRetry, Context, NULL);
    }
    /* No resend: nothing has gone up yet. Only this thread touches the key until the watch or the retry is armed. */
    Refresh(Context, FALSE);
}

VOID OrchardSettingsStop(_In_ PDEVICE_CONTEXT Context)
{
    int round;
    InterlockedExchange(&Context->WatchStopping, 1);
    /* A callback that began before WatchStopping was set may still arm the other one (the wait callback the
       retry timer, the timer callback the wait). Twice round: every callback after the first round sees
       WatchStopping and returns at once, so nothing is armed after the second. */
    for (round = 0; round < 2; round++) {
        if (Context->ParametersWait != NULL) {
            SetThreadpoolWait(Context->ParametersWait, NULL, NULL);
            WaitForThreadpoolWaitCallbacks(Context->ParametersWait, TRUE);
        }
        if (Context->ParametersRetry != NULL) {
            SetThreadpoolTimer(Context->ParametersRetry, NULL, 0, 0);
            WaitForThreadpoolTimerCallbacks(Context->ParametersRetry, TRUE);
        }
    }
    if (Context->ParametersRetry != NULL) {
        CloseThreadpoolTimer(Context->ParametersRetry);
        Context->ParametersRetry = NULL;
    }
    if (Context->ParametersWait != NULL) {
        CloseThreadpoolWait(Context->ParametersWait);
        Context->ParametersWait = NULL;
    }
    if (Context->ParametersKey != NULL) {
        RegCloseKey(Context->ParametersKey); /* also cancels the pending notification */
        Context->ParametersKey = NULL;
    }
    if (Context->ParametersEvent != NULL) {
        CloseHandle(Context->ParametersEvent);
        Context->ParametersEvent = NULL;
    }
}

static VOID InitString(_Out_ PUNICODE_STRING String, _In_z_ PCWSTR Text)
{
    size_t length = wcslen(Text) * sizeof(WCHAR);
    String->Buffer = (PWCH)Text;
    String->Length = (USHORT)length;
    String->MaximumLength = (USHORT)(length + sizeof(WCHAR));
}

VOID OrchardWriteDiagnostics(_In_ PDEVICE_CONTEXT Context)
{
    WDFKEY key;
    NTSTATUS status;
    WCHAR text[256];
    UNICODE_STRING name;
    UNICODE_STRING value;
    const FNREMAP_LAYOUT* l = &Context->Layout;

    status = WdfDeviceOpenRegistryKey(Context->Device, PLUGPLAY_REGKEY_DEVICE | WDF_REGKEY_DEVICE_SUBKEY,
                                      KEY_READ | KEY_SET_VALUE, WDF_NO_OBJECT_ATTRIBUTES, &key);
    if (!NT_SUCCESS(status)) {
        return;
    }

    if (l->Valid) {
        StringCchPrintfW(text, ARRAYSIZE(text),
                         L"report=0x%02X bits=%u fn=%u/%u usage=0x%08X leftctrl=%u f24=%hs array=%u x%u maxinput=%u "
                         L"lock=%hs%u delete=%hs mods=%hs",
                         l->ReportId, l->ReportBits, l->FnBit, l->FnSize, l->FnUsage, l->LeftCtrlBit,
                         l->F24Kind == FnRemapF24Array ? "array" : (l->F24Kind == FnRemapF24Bitmap ? "bitmap" : "none"),
                         l->ArrayBit, l->ArrayCount, l->MaxInputReportBytes,
                         l->HasLock ? "" : "none/", l->LockBit,
                         l->DeleteKind == FnRemapF24Array ? "array" : (l->DeleteKind == FnRemapF24Bitmap ? "bitmap" : "none"),
                         l->HasModifiers ? "yes" : "no");
    } else {
        StringCchPrintfW(text, ARRAYSIZE(text), L"no Fn bit found; reports pass through unchanged (maxinput=%u)",
                         l->MaxInputReportBytes);
    }

    InitString(&name, L"OrchardFnLayout");
    InitString(&value, text);
    WdfRegistryAssignUnicodeString(key, &name, &value);

    InitString(&name, L"OrchardFnLayoutValid");
    WdfRegistryAssignULong(key, &name, l->Valid ? 1 : 0);

    InitString(&name, L"OrchardReportDescriptor");
    WdfRegistryAssignValue(key, &name, REG_BINARY, Context->ReportDescriptorLength, Context->ReportDescriptor);

    /* Which path the driver took (1.5.0.0): usb, or bluetooth with where its descriptor came from. */
    if (Context->Transport == OrchardTransportBluetooth) {
        StringCchPrintfW(text, ARRAYSIZE(text), L"bluetooth descriptor=%hs guardreport=0x%02X open=0x%08lX vid=0x%04X pid=0x%04X",
                         Context->DescriptorSource ? Context->DescriptorSource : "none", Context->GuardReportId,
                         (ULONG)Context->LastOpenStatus, Context->Attributes.VendorID, Context->Attributes.ProductID);
    } else {
        StringCchCopyW(text, ARRAYSIZE(text), Context->Transport == OrchardTransportUsb ? L"usb" : L"unknown (not started)");
    }
    InitString(&name, L"OrchardTransport");
    InitString(&value, text);
    WdfRegistryAssignUnicodeString(key, &name, &value);

    WdfRegistryClose(key);
}

/* Counts of what the key-state guard did (no key data), written only when they change. */
VOID OrchardWriteGuardStats(_In_ PDEVICE_CONTEXT Context)
{
    FNREMAP_GUARD_STATS stats;
    UCHAR trust;
    ULONG dropped;
    WCHAR text[ARRAYSIZE(Context->StatsWritten)];
    WDFKEY key;
    UNICODE_STRING name;
    UNICODE_STRING value;

    WdfSpinLockAcquire(Context->Lock);
    stats = Context->Guard.Stats;
    trust = Context->Guard.Trust;
    dropped = Context->Ring.Dropped;
    WdfSpinLockRelease(Context->Lock);

    StringCchPrintfW(text, ARRAYSIZE(text),
                     L"polls=%u pollfailures=%u stale=%u ignored=%u corrections=%u keysup=%u remaps=%u trust=%hs "
                     L"readerfailures=%ld lastreader=0x%08lX/0x%08lX ringdropped=%u",
                     stats.Polls, stats.PollFailures, stats.PollStale, stats.PollIgnored, stats.Corrections,
                     stats.KeysUpSent, stats.Remaps,
                     trust == FnRemapTrustYes ? "yes" : (trust == FnRemapTrustNo ? "no" : "unknown"),
                     InterlockedCompareExchange(&Context->ReaderFailures, 0, 0),
                     (ULONG)InterlockedCompareExchange(&Context->LastReaderStatus, 0, 0),
                     (ULONG)InterlockedCompareExchange(&Context->LastUsbdStatus, 0, 0), dropped);
    if (wcscmp(text, Context->StatsWritten) == 0) {
        return;
    }
    if (!NT_SUCCESS(WdfDeviceOpenRegistryKey(Context->Device, PLUGPLAY_REGKEY_DEVICE | WDF_REGKEY_DEVICE_SUBKEY,
                                             KEY_READ | KEY_SET_VALUE, WDF_NO_OBJECT_ATTRIBUTES, &key))) {
        return;
    }
    InitString(&name, L"OrchardGuardStats");
    InitString(&value, text);
    if (NT_SUCCESS(WdfRegistryAssignUnicodeString(key, &name, &value))) {
        StringCchCopyW(Context->StatsWritten, ARRAYSIZE(Context->StatsWritten), text);
    }
    WdfRegistryClose(key);
}

/* The opt-in trace (DiagTrace=1) as OrchardTrace: report IDs, lengths and the Fn bit in and out, never
   key codes or other key bits. Written only when there are new events. */
VOID OrchardWriteTrace(_In_ PDEVICE_CONTEXT Context)
{
    FNREMAP_TRACE copy;
    char narrow[2048];
    WCHAR text[2048];
    size_t i;
    size_t n;
    WDFKEY key;
    UNICODE_STRING name;
    UNICODE_STRING value;

    if (!InterlockedCompareExchange(&Context->TraceEnabled, 0, 0)) {
        return;
    }
    WdfSpinLockAcquire(Context->Lock);
    if (Context->Trace.Total == Context->TraceWritten) {
        WdfSpinLockRelease(Context->Lock);
        return;
    }
    copy = Context->Trace;
    WdfSpinLockRelease(Context->Lock);

    n = FnRemapTraceFormat(&copy, narrow, sizeof(narrow));
    for (i = 0; i < n && i < ARRAYSIZE(text) - 1; i++) {
        text[i] = (WCHAR)(unsigned char)narrow[i];
    }
    text[i] = L'\0';
    if (!NT_SUCCESS(WdfDeviceOpenRegistryKey(Context->Device, PLUGPLAY_REGKEY_DEVICE | WDF_REGKEY_DEVICE_SUBKEY,
                                             KEY_READ | KEY_SET_VALUE, WDF_NO_OBJECT_ATTRIBUTES, &key))) {
        return;
    }
    InitString(&name, L"OrchardTrace");
    InitString(&value, text);
    if (NT_SUCCESS(WdfRegistryAssignUnicodeString(key, &name, &value))) {
        Context->TraceWritten = copy.Total;
    }
    WdfRegistryClose(key);
}
