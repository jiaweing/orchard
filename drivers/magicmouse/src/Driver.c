/*
 * Orchard Magic Mouse driver: driver and device objects, PnP and power callbacks, timers.
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

NTSTATUS DriverEntry(_In_ PDRIVER_OBJECT DriverObject, _In_ PUNICODE_STRING RegistryPath)
{
    WDF_DRIVER_CONFIG config;
    WDF_DRIVER_CONFIG_INIT(&config, OrchardEvtDeviceAdd);
    return WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
}

UINT64 OrchardNowUs(_In_ PDEVICE_CONTEXT Context)
{
    LARGE_INTEGER now;
    UINT64 freq = (UINT64)Context->QpcFrequency.QuadPart;
    QueryPerformanceCounter(&now);
    if (freq == 0) {
        return GetTickCount64() * 1000;
    }
    /* Split to avoid overflowing 64 bits on long uptimes. */
    return ((UINT64)now.QuadPart / freq) * 1000000 + (((UINT64)now.QuadPart % freq) * 1000000) / freq;
}

static NTSTATUS CreateTimer(_In_ WDFDEVICE Device, _In_ PFN_WDF_TIMER Callback, _Out_ WDFTIMER* Timer)
{
    WDF_TIMER_CONFIG config;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_TIMER_CONFIG_INIT(&config, Callback);
    config.AutomaticSerialization = FALSE;
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = Device;
    return WdfTimerCreate(&config, &attributes, Timer);
}

NTSTATUS OrchardEvtDeviceAdd(_In_ WDFDRIVER Driver, _Inout_ PWDFDEVICE_INIT DeviceInit)
{
    NTSTATUS status;
    WDFDEVICE device;
    PDEVICE_CONTEXT ctx;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_PNPPOWER_EVENT_CALLBACKS pnp;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDFQUEUE queue;
    MM_SETTINGS defaults;

    UNREFERENCED_PARAMETER(Driver);

    /* mshidumdf is the function driver (the HID minidriver HIDClass talks to); this UMDF driver sits
       under it as a filter and does the USB work, so it does not own power policy. */
    WdfFdoInitSetFilter(DeviceInit);

    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnp);
    pnp.EvtDevicePrepareHardware = OrchardEvtPrepareHardware;
    pnp.EvtDeviceReleaseHardware = OrchardEvtReleaseHardware;
    pnp.EvtDeviceD0Entry = OrchardEvtD0Entry;
    pnp.EvtDeviceD0Exit = OrchardEvtD0Exit;
    WdfDeviceInitSetPnpPowerEventCallbacks(DeviceInit, &pnp);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, DEVICE_CONTEXT);
    status = WdfDeviceCreate(&DeviceInit, &attributes, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    ctx = GetDeviceContext(device);
    ctx->Device = device;
    QueryPerformanceFrequency(&ctx->QpcFrequency);
    MmSettingsDefaults(&defaults);
    MmEngineInit(&ctx->Engine, &defaults);
    MmQueueInit(&ctx->Out);
    ctx->Resolution = MM_WHEEL_RESOLUTION_DEFAULT;

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = device;
    status = WdfSpinLockCreate(&attributes, &ctx->Lock);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    status = CreateTimer(device, OrchardEvtCoastTimer, &ctx->CoastTimer);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    status = CreateTimer(device, OrchardEvtSwitchTimer, &ctx->SwitchTimer);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    /* HIDClass sends HID IOCTLs as internal IOCTLs; mshidumdf turns them into device-control
       requests for UMDF. */
    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchParallel);
    queueConfig.EvtIoDeviceControl = OrchardEvtIoDeviceControl;
    queueConfig.PowerManaged = WdfFalse;
    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, &queue);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_IO_QUEUE_CONFIG_INIT(&queueConfig, WdfIoQueueDispatchManual);
    queueConfig.PowerManaged = WdfFalse;
    return WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, &ctx->ReadQueue);
}

NTSTATUS OrchardEvtPrepareHardware(_In_ WDFDEVICE Device, _In_ WDFCMRESLIST ResourcesRaw,
                                   _In_ WDFCMRESLIST ResourcesTranslated)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    NTSTATUS status;

    UNREFERENCED_PARAMETER(ResourcesRaw);
    UNREFERENCED_PARAMETER(ResourcesTranslated);

    /* The descriptor Windows sees is fixed for the life of the device, so the wheel resolution it
       offers is read once here; the other settings apply live (Settings.c). */
    ctx->Resolution = OrchardReadResolution();
    ctx->ReportDescriptorLength =
        (USHORT)MmBuildReportDescriptor(ctx->Resolution, ctx->ReportDescriptor, sizeof(ctx->ReportDescriptor));
    if (ctx->ReportDescriptorLength == 0) {
        return STATUS_INTERNAL_ERROR;
    }
    ctx->HidDescriptor.bLength = sizeof(HID_DESCRIPTOR);
    ctx->HidDescriptor.bDescriptorType = HID_HID_DESCRIPTOR_TYPE;
    ctx->HidDescriptor.bcdHID = 0x0111;
    ctx->HidDescriptor.bCountry = 0;
    ctx->HidDescriptor.bNumDescriptors = 1;
    ctx->HidDescriptor.DescriptorList[0].bReportType = HID_REPORT_DESCRIPTOR_TYPE;
    ctx->HidDescriptor.DescriptorList[0].wReportLength = ctx->ReportDescriptorLength;

    status = OrchardUsbStart(ctx);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    OrchardSettingsStart(ctx);
    OrchardWriteDiagnostics(ctx);
    return STATUS_SUCCESS;
}

NTSTATUS OrchardEvtReleaseHardware(_In_ WDFDEVICE Device, _In_ WDFCMRESLIST ResourcesTranslated)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    UNREFERENCED_PARAMETER(ResourcesTranslated);
    OrchardSettingsStop(ctx);
    return STATUS_SUCCESS;
}

NTSTATUS OrchardEvtD0Entry(_In_ WDFDEVICE Device, _In_ WDF_POWER_DEVICE_STATE PreviousState)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    NTSTATUS status;
    UNREFERENCED_PARAMETER(PreviousState);
    if (ctx->InterruptInPipe == NULL) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }

    WdfSpinLockAcquire(ctx->Lock);
    MmEngineReset(&ctx->Engine);
    MmQueueInit(&ctx->Out);
    ctx->Reports = 0;
    ctx->MultitouchReports = 0;
    ctx->Rejected = 0;
    RtlZeroMemory(ctx->LengthCounts, sizeof(ctx->LengthCounts));
    WdfSpinLockRelease(ctx->Lock);
    ctx->SwitchAttempts = 0;
    ctx->SwitchStatus = STATUS_PENDING;
    ctx->DiagTicks = 0;
    InterlockedExchange(&ctx->ReswitchRequested, 0);
    InterlockedExchange(&ctx->Stopping, 0);

    status = WdfIoTargetStart(WdfUsbTargetPipeGetIoTarget(ctx->InterruptInPipe));
    if (!NT_SUCCESS(status)) {
        return status;
    }
    /* The mode switch goes out shortly after the reader runs, and again after every power-up (the
       mouse forgets it), as Linux does after resume. */
    WdfTimerStart(ctx->SwitchTimer, WDF_REL_TIMEOUT_IN_MS(ORCHARD_SWITCH_FIRST_MS));
    return STATUS_SUCCESS;
}

NTSTATUS OrchardEvtD0Exit(_In_ WDFDEVICE Device, _In_ WDF_POWER_DEVICE_STATE TargetState)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    UNREFERENCED_PARAMETER(TargetState);
    InterlockedExchange(&ctx->Stopping, 1);
    WdfTimerStop(ctx->SwitchTimer, TRUE);
    WdfTimerStop(ctx->CoastTimer, TRUE);
    InterlockedExchange(&ctx->CoastArmed, 0);
    if (ctx->InterruptInPipe != NULL) {
        WdfIoTargetStop(WdfUsbTargetPipeGetIoTarget(ctx->InterruptInPipe), WdfIoTargetCancelSentIo);
    }
    /* Reports waiting for a read describe movement from before the stop; drop them. */
    WdfSpinLockAcquire(ctx->Lock);
    MmEngineReset(&ctx->Engine);
    MmQueueInit(&ctx->Out);
    WdfSpinLockRelease(ctx->Lock);
    return STATUS_SUCCESS;
}

VOID OrchardArmCoastTimer(_In_ PDEVICE_CONTEXT Context, _In_ ULONG DelayUs)
{
    if (InterlockedCompareExchange(&Context->Stopping, 0, 0) != 0) {
        return;
    }
    if (InterlockedCompareExchange(&Context->CoastArmed, 1, 0) == 0) {
        WdfTimerStart(Context->CoastTimer, WDF_REL_TIMEOUT_IN_US(DelayUs));
    }
}

/* Inertia: keeps scrolling after a flick until the engine says the coasting has died down. */
VOID OrchardEvtCoastTimer(_In_ WDFTIMER Timer)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(WdfTimerGetParentObject(Timer));
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    UINT32 next = 0;
    int n;

    InterlockedExchange(&ctx->CoastArmed, 0);
    if (InterlockedCompareExchange(&ctx->Stopping, 0, 0) != 0) {
        return;
    }
    WdfSpinLockAcquire(ctx->Lock);
    n = MmEngineTick(&ctx->Engine, OrchardNowUs(ctx), out, MM_MAX_OUTPUTS, &next);
    OrchardQueueOutputs(ctx, out, n);
    WdfSpinLockRelease(ctx->Lock);
    OrchardDeliverReports(ctx);
    if (next != 0) {
        OrchardArmCoastTimer(ctx, next);
    }
}

/* Sends the multitouch mode switch until touch reports arrive (a few attempts, 500 ms apart), then
   refreshes the diagnostics values for a while. */
VOID OrchardEvtSwitchTimer(_In_ WDFTIMER Timer)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(WdfTimerGetParentObject(Timer));
    ULONG multitouch;
    BOOLEAN again = FALSE;
    LONG delay = ORCHARD_DIAG_MS;

    if (InterlockedCompareExchange(&ctx->Stopping, 0, 0) != 0) {
        return;
    }
    WdfSpinLockAcquire(ctx->Lock);
    multitouch = ctx->MultitouchReports;
    WdfSpinLockRelease(ctx->Lock);

    if (InterlockedExchange(&ctx->ReswitchRequested, 0) != 0 ||
        (multitouch == 0 && ctx->SwitchAttempts < ORCHARD_SWITCH_ATTEMPTS)) {
        ctx->SwitchStatus = OrchardSendModeSwitch(ctx);
        ctx->SwitchAttempts++;
        if (multitouch == 0 && ctx->SwitchAttempts < ORCHARD_SWITCH_ATTEMPTS) {
            again = TRUE;
            delay = ORCHARD_SWITCH_RETRY_MS;
        }
    }
    if (!again && ctx->DiagTicks < ORCHARD_DIAG_TICKS) {
        ctx->DiagTicks++;
        again = TRUE;
    }
    OrchardWriteDiagnostics(ctx);
    if (again && InterlockedCompareExchange(&ctx->Stopping, 0, 0) == 0) {
        WdfTimerStart(ctx->SwitchTimer, WDF_REL_TIMEOUT_IN_MS(delay));
    }
}
