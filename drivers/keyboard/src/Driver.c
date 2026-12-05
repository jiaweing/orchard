/*
 * Orchard keyboard driver: driver and device objects, PnP and power callbacks.
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

NTSTATUS DriverEntry(_In_ PDRIVER_OBJECT DriverObject, _In_ PUNICODE_STRING RegistryPath)
{
    WDF_DRIVER_CONFIG config;
    WDF_DRIVER_CONFIG_INIT(&config, OrchardEvtDeviceAdd);
    return WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
}

NTSTATUS OrchardEvtDeviceAdd(_In_ WDFDRIVER Driver, _Inout_ PWDFDEVICE_INIT DeviceInit)
{
    NTSTATUS status;
    WDFDEVICE device;
    PDEVICE_CONTEXT ctx;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_PNPPOWER_EVENT_CALLBACKS pnp;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDF_TIMER_CONFIG timerConfig;
    WDFQUEUE queue;

    UNREFERENCED_PARAMETER(Driver);

    /* mshidumdf is the function driver (the HID minidriver HIDClass talks to); this UMDF driver sits
       under it as a filter and does the USB work (or, in Bluetooth mode, reads the keyboard collection
       below), so it does not own power policy. */
    WdfFdoInitSetFilter(DeviceInit);

    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnp);
    pnp.EvtDevicePrepareHardware = OrchardEvtPrepareHardware;
    pnp.EvtDeviceReleaseHardware = OrchardEvtReleaseHardware;
    pnp.EvtDeviceD0Entry = OrchardEvtD0Entry;
    pnp.EvtDeviceD0Exit = OrchardEvtD0Exit;
    /* Before the driver lets go of the keyboard, Windows gets an all-keys-up report (see FnRemap.h). */
    pnp.EvtDeviceQueryRemove = OrchardEvtQueryRemove;
    pnp.EvtDeviceQueryStop = OrchardEvtQueryStop;
    pnp.EvtDeviceSurpriseRemoval = OrchardEvtSurpriseRemoval;
    WdfDeviceInitSetPnpPowerEventCallbacks(DeviceInit, &pnp);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, DEVICE_CONTEXT);
    status = WdfDeviceCreate(&DeviceInit, &attributes, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    ctx = GetDeviceContext(device);
    ctx->Device = device;
    ctx->Mode = FnRemapLeftCtrl;
    FnRemapRingInit(&ctx->Ring);
    FnRemapGuardInit(&ctx->Guard);
    ctx->StartTick = GetTickCount64();

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = device;
    status = WdfSpinLockCreate(&attributes, &ctx->Lock);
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
    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, &ctx->ReadQueue);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_TIMER_CONFIG_INIT(&timerConfig, OrchardEvtPollTimer);
    timerConfig.AutomaticSerialization = FALSE;
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = device;
    status = WdfTimerCreate(&timerConfig, &attributes, &ctx->PollTimer);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_TIMER_CONFIG_INIT(&timerConfig, OrchardEvtRetryTimer);
    timerConfig.AutomaticSerialization = FALSE;
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = device;
    status = WdfTimerCreate(&timerConfig, &attributes, &ctx->RetryTimer);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_TIMER_CONFIG_INIT_PERIODIC(&timerConfig, OrchardEvtStatsTimer, 1000);
    timerConfig.AutomaticSerialization = FALSE;
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = device;
    return WdfTimerCreate(&timerConfig, &attributes, &ctx->StatsTimer);
}

NTSTATUS OrchardEvtPrepareHardware(_In_ WDFDEVICE Device, _In_ WDFCMRESLIST ResourcesRaw,
                                   _In_ WDFCMRESLIST ResourcesTranslated)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    NTSTATUS status;

    UNREFERENCED_PARAMETER(ResourcesRaw);
    UNREFERENCED_PARAMETER(ResourcesTranslated);

    /* HID\{00001124-...}&Col01: Bluetooth mode. Everything else takes the USB path exactly as 1.4.0.0
       did (OrchardUsbStart fails on anything that is not the USB keyboard interface, for example this
       driver's own child collection, which the INF never matches anyway). */
    ctx->Transport = OrchardDetectTransport(ctx);
    if (ctx->Transport == OrchardTransportBluetooth) {
        status = OrchardBtStart(ctx);
    } else {
        ctx->Transport = OrchardTransportUsb;
        status = OrchardUsbStart(ctx);
    }
    if (!NT_SUCCESS(status)) {
        if (ctx->Transport == OrchardTransportBluetooth) {
            OrchardWriteDiagnostics(ctx); /* records why (descriptor source, open status), no key data */
        }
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
    if (ctx->Transport == OrchardTransportBluetooth) {
        OrchardBtClose(ctx);
    }
    return STATUS_SUCCESS;
}

NTSTATUS OrchardEvtD0Entry(_In_ WDFDEVICE Device, _In_ WDF_POWER_DEVICE_STATE PreviousState)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    NTSTATUS status;
    UNREFERENCED_PARAMETER(PreviousState);
    if (ctx->Transport == OrchardTransportBluetooth) {
        InterlockedExchange(&ctx->Running, 1);
        status = OrchardBtStartReader(ctx);
        if (!NT_SUCCESS(status)) {
            InterlockedExchange(&ctx->Running, 0);
            return status;
        }
        WdfTimerStart(ctx->StatsTimer, WDF_REL_TIMEOUT_IN_MS(1000));
        return STATUS_SUCCESS;
    }
    if (ctx->InterruptInPipe == NULL) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }
    InterlockedExchange(&ctx->Running, 1);
    status = WdfIoTargetStart(WdfUsbTargetPipeGetIoTarget(ctx->InterruptInPipe));
    if (!NT_SUCCESS(status)) {
        InterlockedExchange(&ctx->Running, 0);
        return status;
    }
    WdfTimerStart(ctx->StatsTimer, WDF_REL_TIMEOUT_IN_MS(1000));
    return STATUS_SUCCESS;
}

NTSTATUS OrchardEvtD0Exit(_In_ WDFDEVICE Device, _In_ WDF_POWER_DEVICE_STATE TargetState)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    UNREFERENCED_PARAMETER(TargetState);
    InterlockedExchange(&ctx->Running, 0);
    WdfTimerStop(ctx->PollTimer, TRUE);
    WdfTimerStop(ctx->StatsTimer, TRUE);
    if (ctx->Transport == OrchardTransportBluetooth) {
        OrchardBtStopReader(ctx);
    } else if (ctx->InterruptInPipe != NULL) {
        WdfIoTargetStop(WdfUsbTargetPipeGetIoTarget(ctx->InterruptInPipe), WdfIoTargetCancelSentIo);
    }
    /* Reports held for later reads describe keys from before the stop; drop and wipe them. Then tell
       Windows every key is up, so nothing stays held after the driver lets go. */
    WdfSpinLockAcquire(ctx->Lock);
    FnRemapRingClear(&ctx->Ring);
    WdfSpinLockRelease(ctx->Lock);
    OrchardSendKeysUp(ctx, TRUE);
    OrchardWriteGuardStats(ctx);
    OrchardWriteTrace(ctx);
    return STATUS_SUCCESS;
}

/* Windows asks whether the keyboard may be removed or stopped (driver update, uninstall, revert):
   release every key now, while Windows still reads from the driver. */
NTSTATUS OrchardEvtQueryRemove(_In_ WDFDEVICE Device)
{
    OrchardSendKeysUp(GetDeviceContext(Device), TRUE);
    return STATUS_SUCCESS;
}

NTSTATUS OrchardEvtQueryStop(_In_ WDFDEVICE Device)
{
    OrchardSendKeysUp(GetDeviceContext(Device), TRUE);
    return STATUS_SUCCESS;
}

VOID OrchardEvtSurpriseRemoval(_In_ WDFDEVICE Device)
{
    OrchardSendKeysUp(GetDeviceContext(Device), TRUE);
}
