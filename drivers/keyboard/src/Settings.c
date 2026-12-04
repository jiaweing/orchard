/*
 * Orchard keyboard driver: the FnMapping registry value and the diagnostics values.
 *
 * FnMapping lives under HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\
 * Parameters (REG_SZ "LeftCtrl" | "F24" | "None", or REG_DWORD 0 | 1 | 2). The driver watches the key,
 * so a change applies to the next report without restarting the keyboard.
 *
 * Diagnostics (written once per start, under the device's hardware key): the report descriptor and
 * where the Fn bit was found. No key presses are ever written anywhere.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

static VOID ReadMode(_In_ PDEVICE_CONTEXT Context)
{
    FNREMAP_MODE mode = FnRemapLeftCtrl;
    BYTE data[64];
    DWORD type = 0;
    DWORD size = sizeof(data) - sizeof(WCHAR);

    RtlZeroMemory(data, sizeof(data));
    if (Context->ParametersKey != NULL &&
        RegQueryValueExW(Context->ParametersKey, ORCHARD_MAPPING_VALUE, NULL, &type, data, &size) == ERROR_SUCCESS) {
        if (type == REG_DWORD && size == sizeof(DWORD)) {
            mode = FnRemapModeFromNumber(*(DWORD*)data);
        } else if (type == REG_SZ || type == REG_EXPAND_SZ) {
            char text[32];
            const WCHAR* w = (const WCHAR*)data;
            size_t i;
            for (i = 0; i < sizeof(text) - 1 && w[i] != 0; i++) {
                text[i] = (w[i] < 0x80) ? (char)w[i] : '?';
            }
            text[i] = 0;
            mode = (w[i] != 0) ? FnRemapLeftCtrl : FnRemapParseMode(text);
        }
    }
    InterlockedExchange(&Context->Mode, (LONG)mode);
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
    ReadMode(ctx);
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
    ReadMode(Context); /* default LeftCtrl when the key or value is missing */
    if (Context->ParametersKey == NULL) {
        return;        /* nothing to watch; a restart of the device picks up a new key */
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
                         L"report=0x%02X bits=%u fn=%u/%u usage=0x%08X leftctrl=%u f24=%hs array=%u x%u maxinput=%u",
                         l->ReportId, l->ReportBits, l->FnBit, l->FnSize, l->FnUsage, l->LeftCtrlBit,
                         l->F24Kind == FnRemapF24Array ? "array" : (l->F24Kind == FnRemapF24Bitmap ? "bitmap" : "none"),
                         l->ArrayBit, l->ArrayCount, l->MaxInputReportBytes);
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

    WdfRegistryClose(key);
}
