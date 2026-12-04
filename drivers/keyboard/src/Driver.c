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
    WDFQUEUE queue;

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
    ctx->Mode = FnRemapLeftCtrl;
    FnRemapRingInit(&ctx->Ring);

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
    return status;
}

NTSTATUS OrchardEvtPrepareHardware(_In_ WDFDEVICE Device, _In_ WDFCMRESLIST ResourcesRaw,
                                   _In_ WDFCMRESLIST ResourcesTranslated)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    NTSTATUS status;

    UNREFERENCED_PARAMETER(ResourcesRaw);
    UNREFERENCED_PARAMETER(ResourcesTranslated);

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
    UNREFERENCED_PARAMETER(PreviousState);
    if (ctx->InterruptInPipe == NULL) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }
    return WdfIoTargetStart(WdfUsbTargetPipeGetIoTarget(ctx->InterruptInPipe));
}

NTSTATUS OrchardEvtD0Exit(_In_ WDFDEVICE Device, _In_ WDF_POWER_DEVICE_STATE TargetState)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(Device);
    UNREFERENCED_PARAMETER(TargetState);
    if (ctx->InterruptInPipe != NULL) {
        WdfIoTargetStop(WdfUsbTargetPipeGetIoTarget(ctx->InterruptInPipe), WdfIoTargetCancelSentIo);
    }
    /* Reports held for later reads describe keys from before the stop; drop and wipe them. */
    WdfSpinLockAcquire(ctx->Lock);
    FnRemapRingClear(&ctx->Ring);
    WdfSpinLockRelease(ctx->Lock);
    return STATUS_SUCCESS;
}
