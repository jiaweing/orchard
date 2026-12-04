/*
 * Orchard Magic Mouse driver: settings and diagnostics in the registry.
 *
 * Settings: DWORD values under HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\
 * OrchardMagicMouse\Parameters (names and ranges: MmSettingsApply in MagicMouseCore.c; C# mirror:
 * Orchard.MagicMouse.Protocol.MagicMouseDriverSettings). The driver watches the key, so changes apply
 * to the next touch without reconnecting, except WheelResolution, which is part of the HID descriptor
 * and applies when the mouse next starts.
 *
 * Diagnostics (under the device's hardware key, refreshed for the first 30 s after each start): report
 * counts and lengths, the mode-switch result and the mouse's own report descriptor. Never the contents
 * of a report.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

static const char* const kSettingNames[] = {
    "ScrollSpeed", "NaturalScrolling", "HorizontalScroll", "Inertia", "MiddleClick", "SwipeNavigation",
    "HighResolution", "WheelResolution",
};

static VOID ReadSettings(_In_opt_ HKEY Key, _Out_ MM_SETTINGS* Settings)
{
    size_t i;
    MmSettingsDefaults(Settings);
    if (Key == NULL) {
        return;
    }
    for (i = 0; i < ARRAYSIZE(kSettingNames); i++) {
        WCHAR name[40];
        DWORD value = 0;
        DWORD type = 0;
        DWORD size = sizeof(value);
        size_t c;
        for (c = 0; kSettingNames[i][c] != 0 && c < ARRAYSIZE(name) - 1; c++) {
            name[c] = (WCHAR)kSettingNames[i][c];
        }
        name[c] = 0;
        if (RegQueryValueExW(Key, name, NULL, &type, (LPBYTE)&value, &size) == ERROR_SUCCESS && type == REG_DWORD &&
            size == sizeof(DWORD)) {
            MmSettingsApply(Settings, kSettingNames[i], value);
        }
    }
}

UCHAR OrchardReadResolution(VOID)
{
    HKEY key = NULL;
    MM_SETTINGS s;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, ORCHARD_PARAMETERS_KEY, 0, KEY_QUERY_VALUE, &key) != ERROR_SUCCESS) {
        key = NULL;
    }
    ReadSettings(key, &s);
    if (key != NULL) {
        RegCloseKey(key);
    }
    /* HighResolution off: offer no multiplier at all, so Windows gets whole detents only. */
    return s.HighResolution ? s.WheelResolution : (UCHAR)1;
}

static VOID ApplySettings(_In_ PDEVICE_CONTEXT Context)
{
    MM_SETTINGS s;
    ReadSettings(Context->ParametersKey, &s);
    s.WheelResolution = Context->Resolution; /* must match the descriptor Windows already has */
    if (Context->Resolution == 1) {
        s.HighResolution = 0;
    }
    WdfSpinLockAcquire(Context->Lock);
    MmEngineSetSettings(&Context->Engine, &s);
    WdfSpinLockRelease(Context->Lock);
}

#ifndef REG_NOTIFY_THREAD_AGNOSTIC
#define REG_NOTIFY_THREAD_AGNOSTIC 0x10000000L
#endif

static BOOL ArmWatch(_In_ PDEVICE_CONTEXT Context)
{
    /* Thread-agnostic: the registration must outlive the thread-pool thread that made it. */
    if (RegNotifyChangeKeyValue(Context->ParametersKey, FALSE, REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                                Context->ParametersEvent, TRUE) != ERROR_SUCCESS) {
        return FALSE;
    }
    SetThreadpoolWait(Context->ParametersWait, Context->ParametersEvent, NULL);
    return TRUE;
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
    ApplySettings(ctx);
    ArmWatch(ctx);
}

VOID OrchardSettingsStart(_In_ PDEVICE_CONTEXT Context)
{
    InterlockedExchange(&Context->WatchStopping, 0);
    if (Context->ParametersKey == NULL &&
        RegOpenKeyExW(HKEY_LOCAL_MACHINE, ORCHARD_PARAMETERS_KEY, 0, KEY_QUERY_VALUE | KEY_NOTIFY,
                      &Context->ParametersKey) != ERROR_SUCCESS) {
        Context->ParametersKey = NULL;
    }
    ApplySettings(Context); /* defaults when the key or a value is missing */
    if (Context->ParametersKey == NULL) {
        return;             /* nothing to watch; the next start of the device picks up a new key */
    }
    if (Context->ParametersEvent == NULL) {
        Context->ParametersEvent = CreateEventW(NULL, FALSE, FALSE, NULL);
    }
    if (Context->ParametersWait == NULL && Context->ParametersEvent != NULL) {
        Context->ParametersWait = CreateThreadpoolWait(OnParametersChanged, Context, NULL);
    }
    if (Context->ParametersWait != NULL) {
        ArmWatch(Context);
    }
}

VOID OrchardSettingsStop(_In_ PDEVICE_CONTEXT Context)
{
    InterlockedExchange(&Context->WatchStopping, 1);
    if (Context->ParametersWait != NULL) {
        SetThreadpoolWait(Context->ParametersWait, NULL, NULL);
        WaitForThreadpoolWaitCallbacks(Context->ParametersWait, TRUE);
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
    WCHAR text[768];
    WCHAR lengths[512];
    UNICODE_STRING name;
    UNICODE_STRING value;
    ULONG counts[ORCHARD_LENGTH_BUCKETS];
    ULONG reports, multitouch, rejected, merged;
    UCHAR wheel, pan;
    size_t i;

    WdfSpinLockAcquire(Context->Lock);
    RtlCopyMemory(counts, Context->LengthCounts, sizeof(counts));
    reports = Context->Reports;
    multitouch = Context->MultitouchReports;
    rejected = Context->Rejected;
    merged = Context->Out.Merged;
    wheel = Context->Engine.WheelSelector;
    pan = Context->Engine.PanSelector;
    WdfSpinLockRelease(Context->Lock);

    lengths[0] = 0;
    for (i = 0; i < ORCHARD_LENGTH_BUCKETS; i++) {
        if (counts[i] != 0) {
            WCHAR item[32];
            StringCchPrintfW(item, ARRAYSIZE(item), L"%s%u%s:%u", lengths[0] ? L" " : L"", (unsigned)i,
                             i == ORCHARD_LENGTH_BUCKETS - 1 ? L"+" : L"", counts[i]);
            StringCchCatW(lengths, ARRAYSIZE(lengths), item);
        }
    }
    StringCchPrintfW(text, ARRAYSIZE(text),
                     L"pid=0x%04X interface=%u packet=%u transfer=%u resolution=%u multipliers=%u/%u "
                     L"switch=%ld attempt(s), last status 0x%08X; reports=%u multitouch=%u rejected=%u merged=%u "
                     L"lengths={%s}",
                     Context->ProductId, Context->InterfaceNumber, Context->PacketSize, Context->TransferSize,
                     Context->Resolution, wheel, pan, Context->SwitchAttempts, (unsigned)Context->SwitchStatus,
                     reports, multitouch, rejected, merged, lengths);

    status = WdfDeviceOpenRegistryKey(Context->Device, PLUGPLAY_REGKEY_DEVICE | WDF_REGKEY_DEVICE_SUBKEY,
                                      KEY_READ | KEY_SET_VALUE, WDF_NO_OBJECT_ATTRIBUTES, &key);
    if (!NT_SUCCESS(status)) {
        return;
    }
    InitString(&name, L"OrchardMouseInfo");
    InitString(&value, text);
    WdfRegistryAssignUnicodeString(key, &name, &value);

    InitString(&name, L"OrchardMultitouchReports");
    WdfRegistryAssignULong(key, &name, multitouch);

    if (Context->DeviceDescriptorLength > 0) {
        InitString(&name, L"OrchardDeviceReportDescriptor");
        WdfRegistryAssignValue(key, &name, REG_BINARY, Context->DeviceDescriptorLength, Context->DeviceDescriptor);
    }
    WdfRegistryClose(key);
}
