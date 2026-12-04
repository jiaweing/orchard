/*
 * Driver.c - DriverEntry, filter device creation, power/PnP callbacks.
 * SKELETON: never compiled (no WDK on the authoring PC), never run on hardware.
 *
 * SPDX-License-Identifier: MIT
 */
#include <ntddk.h>
#include <initguid.h>   /* defines GUID_BTHDDI_PROFILE_DRIVER_INTERFACE in this translation unit */
#include "Driver.h"

#ifdef ALLOC_PRAGMA
#pragma alloc_text(INIT, DriverEntry)
#pragma alloc_text(PAGE, OrchardEvtDeviceAdd)
#pragma alloc_text(PAGE, OrchardEvtPrepareHardware)
#endif

static USHORT OrchardParseProductId(_In_reads_bytes_(Bytes) const WCHAR* MultiSz, _In_ size_t Bytes);

NTSTATUS
DriverEntry(_In_ PDRIVER_OBJECT DriverObject, _In_ PUNICODE_STRING RegistryPath)
{
    WDF_DRIVER_CONFIG config;

    ExInitializeDriverRuntime(DrvRtPoolNxOptIn);

    WDF_DRIVER_CONFIG_INIT(&config, OrchardEvtDeviceAdd);
    config.DriverPoolTag = ORCHARD_MM_POOL_TAG;

    return WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
}

NTSTATUS
OrchardEvtDeviceAdd(_In_ WDFDRIVER Driver, _Inout_ PWDFDEVICE_INIT DeviceInit)
{
    NTSTATUS status;
    WDFDEVICE device;
    PFILTER_CONTEXT ctx;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_OBJECT_ATTRIBUTES requestAttributes;
    WDF_PNPPOWER_EVENT_CALLBACKS pnpPower;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDF_TIMER_CONFIG timerConfig;
    WDFMEMORY hwIdMemory = NULL;
    USHORT productId = 0;

    PAGED_CODE();

    /* Read the hardware ID before the device exists, to learn which model this is. */
    status = WdfFdoInitAllocAndQueryProperty(DeviceInit, DevicePropertyHardwareID, NonPagedPoolNx,
                                             WDF_NO_OBJECT_ATTRIBUTES, &hwIdMemory);
    if (NT_SUCCESS(status)) {
        size_t bytes = 0;
        const WCHAR* ids = (const WCHAR*)WdfMemoryGetBuffer(hwIdMemory, &bytes);
        productId = OrchardParseProductId(ids, bytes);
        WdfObjectDelete(hwIdMemory);
    }

    if (productId != APPLE_PID_MAGIC_MOUSE_2 && productId != APPLE_PID_MAGIC_MOUSE_USBC) {
        /* Unknown model: do not attach. The INF only lists supported IDs, so this is a guard. */
        return STATUS_SUCCESS;
    }

    WdfFdoInitSetFilter(DeviceInit);

    WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnpPower);
    pnpPower.EvtDevicePrepareHardware = OrchardEvtPrepareHardware;
    pnpPower.EvtDeviceD0Entry = OrchardEvtD0Entry;
    WdfDeviceInitSetPnpPowerEventCallbacks(DeviceInit, &pnpPower);

    /* Every request that reaches our queue gets a REQUEST_CONTEXT for the buffer swap. */
    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&requestAttributes, REQUEST_CONTEXT);
    WdfDeviceInitSetRequestAttributes(DeviceInit, &requestAttributes);

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, FILTER_CONTEXT);
    attributes.EvtCleanupCallback = OrchardEvtFilterCleanup;

    status = WdfDeviceCreate(&DeviceInit, &attributes, &device);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    ctx = FilterGetContext(device);
    RtlZeroMemory(ctx, sizeof(*ctx));
    ctx->Device = device;
    ctx->ProductId = productId;
    ctx->MultitouchWanted = TRUE;

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = device;
    status = WdfSpinLockCreate(&attributes, &ctx->Lock);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    WDF_TIMER_CONFIG_INIT(&timerConfig, OrchardEvtEnableTimer);
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = device;
    status = WdfTimerCreate(&timerConfig, &attributes, &ctx->EnableTimer);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    /*
     * Only internal device controls are intercepted. A filter's queue forwards every other
     * request type down the stack automatically.
     */
    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchParallel);
    queueConfig.EvtIoInternalDeviceControl = OrchardEvtIoInternalDeviceControl;
    status = WdfIoQueueCreate(device, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    /* Registers this filter with the single \\.\OrchardMagicMouse control device (created on first add). */
    return OrchardControlDeviceAddFilter(Driver, device);
}

NTSTATUS
OrchardEvtPrepareHardware(_In_ WDFDEVICE Device, _In_ WDFCMRESLIST Raw, _In_ WDFCMRESLIST Translated)
{
    PFILTER_CONTEXT ctx = FilterGetContext(Device);
    NTSTATUS status;

    UNREFERENCED_PARAMETER(Raw);
    UNREFERENCED_PARAMETER(Translated);
    PAGED_CODE();

    if (ctx->BthIfValid) {
        return STATUS_SUCCESS;
    }

    /* The profile-driver interface gives BthAllocateBrb/BthFreeBrb for the BRB we send ourselves. */
    status = WdfFdoQueryForInterface(Device,
                                     &GUID_BTHDDI_PROFILE_DRIVER_INTERFACE,
                                     (PINTERFACE)&ctx->BthIf,
                                     sizeof(ctx->BthIf),
                                     BTHDDI_PROFILE_DRIVER_INTERFACE_VERSION_FOR_QI,
                                     NULL);
    ctx->BthIfValid = NT_SUCCESS(status);

    /* Failing here would break the mouse; stay a pure pass-through instead. */
    return STATUS_SUCCESS;
}

NTSTATUS
OrchardEvtD0Entry(_In_ WDFDEVICE Device, _In_ WDF_POWER_DEVICE_STATE PreviousState)
{
    UNREFERENCED_PARAMETER(PreviousState);

    /*
     * The mouse drops out of multitouch mode after sleep/resume and after a reconnect
     * (Linux re-sends the switch on reset_resume). Forget the channels and re-learn them;
     * the switch is re-sent once both channels are seen again.
     */
    OrchardResetChannels(FilterGetContext(Device));
    return STATUS_SUCCESS;
}

VOID
OrchardEvtFilterCleanup(_In_ WDFOBJECT Object)
{
    OrchardControlDeviceRemoveFilter((WDFDEVICE)Object);
}

/* Finds "PID&xxxx" in a REG_MULTI_SZ list of hardware IDs, such as
   BTHENUM\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0269 */
static USHORT
OrchardParseProductId(_In_reads_bytes_(Bytes) const WCHAR* MultiSz, _In_ size_t Bytes)
{
    size_t count = Bytes / sizeof(WCHAR);
    size_t i;

    for (i = 0; i + 8 <= count; i++) {
        if ((MultiSz[i] == L'P' || MultiSz[i] == L'p') &&
            (MultiSz[i + 1] == L'I' || MultiSz[i + 1] == L'i') &&
            (MultiSz[i + 2] == L'D' || MultiSz[i + 2] == L'd') &&
            MultiSz[i + 3] == L'&') {
            USHORT value = 0;
            size_t k;
            for (k = 0; k < 4; k++) {
                WCHAR c = MultiSz[i + 4 + k];
                USHORT nibble;
                if (c >= L'0' && c <= L'9')      nibble = (USHORT)(c - L'0');
                else if (c >= L'a' && c <= L'f') nibble = (USHORT)(c - L'a' + 10);
                else if (c >= L'A' && c <= L'F') nibble = (USHORT)(c - L'A' + 10);
                else return 0;
                value = (USHORT)((value << 4) | nibble);
            }
            return value;
        }
    }
    return 0;
}
