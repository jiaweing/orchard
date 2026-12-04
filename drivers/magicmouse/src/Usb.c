/*
 * Orchard Magic Mouse driver: USB side. Selects the interface, reads the mouse's own report descriptor
 * (diagnostics only), sends the multitouch mode switch and runs a continuous reader on the interrupt
 * IN endpoint, feeding every report through MagicMouseCore.
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

#define USB_DESCRIPTOR_TYPE_INTERFACE_ 0x04
#define HID_REQUEST_SET_REPORT 0x09
#define HID_REPORT_TYPE_FEATURE 0x03
#define ORCHARD_RESWITCH_GAP_US 5000000ull

static VOID SetTimeout(_Out_ PWDF_REQUEST_SEND_OPTIONS Options)
{
    WDF_REQUEST_SEND_OPTIONS_INIT(Options, WDF_REQUEST_SEND_OPTION_TIMEOUT);
    WDF_REQUEST_SEND_OPTIONS_SET_TIMEOUT(Options, WDF_REL_TIMEOUT_IN_SEC(ORCHARD_USB_TIMEOUT_SEC));
}

NTSTATUS OrchardUsbControlIn(_In_ PDEVICE_CONTEXT Context, _In_ BOOLEAN ClassRequest, _In_ UCHAR Request,
                             _In_ USHORT Value, _Out_writes_bytes_(Length) PVOID Buffer, _In_ ULONG Length,
                             _Out_ PULONG Transferred)
{
    WDF_USB_CONTROL_SETUP_PACKET packet;
    WDF_MEMORY_DESCRIPTOR memory;
    WDF_REQUEST_SEND_OPTIONS options;

    *Transferred = 0;
    if (ClassRequest) {
        WDF_USB_CONTROL_SETUP_PACKET_INIT_CLASS(&packet, BmRequestDeviceToHost, BmRequestToInterface, Request,
                                                Value, Context->InterfaceNumber);
    } else {
        WDF_USB_CONTROL_SETUP_PACKET_INIT(&packet, BmRequestDeviceToHost, BmRequestToInterface, Request, Value,
                                          Context->InterfaceNumber);
    }
    WDF_MEMORY_DESCRIPTOR_INIT_BUFFER(&memory, Buffer, Length);
    SetTimeout(&options);
    return WdfUsbTargetDeviceSendControlTransferSynchronously(Context->UsbDevice, WDF_NO_HANDLE, &options,
                                                              &packet, &memory, Transferred);
}

NTSTATUS OrchardUsbControlOut(_In_ PDEVICE_CONTEXT Context, _In_ UCHAR Request, _In_ USHORT Value,
                              _In_reads_bytes_(Length) PVOID Buffer, _In_ ULONG Length)
{
    WDF_USB_CONTROL_SETUP_PACKET packet;
    WDF_MEMORY_DESCRIPTOR memory;
    WDF_REQUEST_SEND_OPTIONS options;
    ULONG transferred = 0;

    WDF_USB_CONTROL_SETUP_PACKET_INIT_CLASS(&packet, BmRequestHostToDevice, BmRequestToInterface, Request, Value,
                                            Context->InterfaceNumber);
    WDF_MEMORY_DESCRIPTOR_INIT_BUFFER(&memory, Buffer, Length);
    SetTimeout(&options);
    return WdfUsbTargetDeviceSendControlTransferSynchronously(Context->UsbDevice, WDF_NO_HANDLE, &options,
                                                              &packet, Length ? &memory : NULL, &transferred);
}

/* HID SET_REPORT(Feature) with the switch report (report ID first, as the HID spec puts it on the wire).
   Linux sends the same bytes through its transport-independent raw request and ignores an "invalid
   report ID" error, because some mice answer that even though the switch worked. */
NTSTATUS OrchardSendModeSwitch(_In_ PDEVICE_CONTEXT Context)
{
    UCHAR report[4];
    size_t length = MmEnableMultitouchReport(Context->ProductId, report, sizeof(report));
    if (length == 0) {
        return STATUS_NOT_SUPPORTED;
    }
    return OrchardUsbControlOut(Context, HID_REQUEST_SET_REPORT, (USHORT)((HID_REPORT_TYPE_FEATURE << 8) | report[0]),
                                report, (ULONG)length);
}

/* Finds this interface's HID class descriptor (type 0x21) and the report descriptor length in it. */
static USHORT ReadReportDescriptorLength(_In_ PDEVICE_CONTEXT Context)
{
    NTSTATUS status;
    USHORT size = 0;
    PUCHAR config = NULL;
    ULONG pos;
    BOOLEAN inInterface = FALSE;
    USHORT result = 0;

    status = WdfUsbTargetDeviceRetrieveConfigDescriptor(Context->UsbDevice, NULL, &size);
    if (status != STATUS_BUFFER_TOO_SMALL || size == 0) {
        return 0;
    }
    config = (PUCHAR)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, size);
    if (config == NULL) {
        return 0;
    }
    status = WdfUsbTargetDeviceRetrieveConfigDescriptor(Context->UsbDevice, config, &size);
    if (NT_SUCCESS(status)) {
        for (pos = 0; pos + 2 <= size;) {
            UCHAR length = config[pos];
            UCHAR type = config[pos + 1];
            if (length < 2 || pos + length > size) {
                break;
            }
            if (type == USB_DESCRIPTOR_TYPE_INTERFACE_ && length >= 9) {
                inInterface = (config[pos + 2] == Context->InterfaceNumber) && (config[pos + 3] == 0);
            } else if (inInterface && type == HID_HID_DESCRIPTOR_TYPE && length >= 9) {
                UCHAR count = config[pos + 5];
                UCHAR i;
                for (i = 0; i < count && 6 + 3 * (ULONG)i + 3 <= length; i++) {
                    ULONG entry = pos + 6 + 3 * (ULONG)i;
                    if (config[entry] == HID_REPORT_DESCRIPTOR_TYPE) {
                        result = (USHORT)(config[entry + 1] | (config[entry + 2] << 8));
                        break;
                    }
                }
                break;
            }
            pos += length;
        }
    }
    HeapFree(GetProcessHeap(), 0, config);
    return result;
}

/* The mouse's own report descriptor, kept only for the diagnostics value (it tells which reports this
   interface declares, which is still unknown for the USB Magic Mouse). Failure is not fatal. */
static VOID ReadDeviceDescriptor(_In_ PDEVICE_CONTEXT Context)
{
    USHORT declared = ReadReportDescriptorLength(Context);
    ULONG want = declared != 0 ? declared : ORCHARD_MAX_DEVICE_DESCRIPTOR;
    ULONG got = 0;
    if (want > ORCHARD_MAX_DEVICE_DESCRIPTOR) {
        want = ORCHARD_MAX_DEVICE_DESCRIPTOR;
    }
    Context->DeviceDescriptorLength = 0;
    if (NT_SUCCESS(OrchardUsbControlIn(Context, FALSE, USB_REQUEST_GET_DESCRIPTOR,
                                       (USHORT)(HID_REPORT_DESCRIPTOR_TYPE << 8), Context->DeviceDescriptor, want,
                                       &got))) {
        Context->DeviceDescriptorLength = (USHORT)got;
    }
}

NTSTATUS OrchardUsbStart(_In_ PDEVICE_CONTEXT Context)
{
    NTSTATUS status;
    USB_DEVICE_DESCRIPTOR device;
    WDF_USB_DEVICE_SELECT_CONFIG_PARAMS select;
    WDF_USB_PIPE_INFORMATION info;
    WDF_USB_CONTINUOUS_READER_CONFIG reader;
    UCHAR pipes;
    UCHAR i;

    if (Context->UsbDevice == NULL) {
        status = WdfUsbTargetDeviceCreate(Context->Device, WDF_NO_OBJECT_ATTRIBUTES, &Context->UsbDevice);
        if (!NT_SUCCESS(status)) {
            return status;
        }
    }

    WdfUsbTargetDeviceGetDeviceDescriptor(Context->UsbDevice, &device);
    RtlZeroMemory(&Context->Attributes, sizeof(Context->Attributes));
    Context->Attributes.Size = sizeof(HID_DEVICE_ATTRIBUTES);
    Context->Attributes.VendorID = device.idVendor;
    Context->Attributes.ProductID = device.idProduct;
    Context->Attributes.VersionNumber = device.bcdDevice;
    Context->ProductId = device.idProduct;
    Context->StringIndex[0] = device.iManufacturer;
    Context->StringIndex[1] = device.iProduct;
    Context->StringIndex[2] = device.iSerialNumber;

    WDF_USB_DEVICE_SELECT_CONFIG_PARAMS_INIT_SINGLE_INTERFACE(&select);
    status = WdfUsbTargetDeviceSelectConfig(Context->UsbDevice, WDF_NO_OBJECT_ATTRIBUTES, &select);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    Context->UsbInterface = select.Types.SingleInterface.ConfiguredUsbInterface;
    Context->InterfaceNumber = WdfUsbInterfaceGetInterfaceNumber(Context->UsbInterface);

    Context->InterruptInPipe = NULL;
    Context->PacketSize = 0;
    pipes = WdfUsbInterfaceGetNumConfiguredPipes(Context->UsbInterface);
    for (i = 0; i < pipes; i++) {
        WDFUSBPIPE pipe;
        WDF_USB_PIPE_INFORMATION_INIT(&info);
        pipe = WdfUsbInterfaceGetConfiguredPipe(Context->UsbInterface, i, &info);
        if (info.PipeType == WdfUsbPipeTypeInterrupt && WdfUsbTargetPipeIsInEndpoint(pipe)) {
            Context->InterruptInPipe = pipe;
            Context->PacketSize = info.MaximumPacketSize;
            break;
        }
    }
    if (Context->InterruptInPipe == NULL || Context->PacketSize == 0) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }
    ReadDeviceDescriptor(Context);

    /* Room for the longest multitouch report (134 bytes) in whole packets: an interrupt read ends at
       the first short packet, and a buffer that is not a multiple of the packet size could overrun. */
    Context->TransferSize = ((MM_MAX_REPORT_BYTES + 8 + Context->PacketSize - 1) / Context->PacketSize) * Context->PacketSize;

    WDF_USB_CONTINUOUS_READER_CONFIG_INIT(&reader, OrchardEvtInterruptReadComplete, Context, Context->TransferSize);
    reader.EvtUsbTargetPipeReadersFailed = OrchardEvtInterruptReadersFailed;
    /* One read at a time keeps reports (and so button presses and releases) in order. */
    reader.NumPendingReads = 1;
    return WdfUsbTargetPipeConfigContinuousReader(Context->InterruptInPipe, &reader);
}

VOID OrchardEvtInterruptReadComplete(_In_ WDFUSBPIPE Pipe, _In_ WDFMEMORY Buffer, _In_ size_t NumBytesTransferred,
                                     _In_ WDFCONTEXT Context)
{
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)Context;
    MM_REPORT report;
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    const UCHAR* data;
    size_t length = NumBytesTransferred;
    UINT64 now;
    int n = 0;
    BOOLEAN coast;
    BOOLEAN reswitch = FALSE;

    UNREFERENCED_PARAMETER(Pipe);
    if (length == 0) {
        return;
    }
    data = (const UCHAR*)WdfMemoryGetBuffer(Buffer, NULL);
    now = OrchardNowUs(ctx);

    WdfSpinLockAcquire(ctx->Lock);
    ctx->Reports++;
    ctx->LengthCounts[length < ORCHARD_LENGTH_BUCKETS ? length : ORCHARD_LENGTH_BUCKETS - 1]++;
    if (MmParseReport(data, length, &report)) {
        if (report.Multitouch) {
            ctx->MultitouchReports++;
        } else if (ctx->MultitouchReports > 0 && now - ctx->LastReswitchUs > ORCHARD_RESWITCH_GAP_US) {
            /* Plain reports again after touch reports: the mouse dropped out of multitouch mode. */
            ctx->LastReswitchUs = now;
            reswitch = TRUE;
        }
        n = MmEngineReport(&ctx->Engine, &report, now, out, MM_MAX_OUTPUTS);
        OrchardQueueOutputs(ctx, out, n);
    } else {
        ctx->Rejected++;
    }
    coast = MmEngineNeedsTick(&ctx->Engine) ? TRUE : FALSE;
    WdfSpinLockRelease(ctx->Lock);
    SecureZeroMemory(&report, sizeof(report));

    OrchardDeliverReports(ctx);
    if (coast) {
        OrchardArmCoastTimer(ctx, MM_INERTIA_TICK_US);
    }
    if (reswitch && InterlockedCompareExchange(&ctx->Stopping, 0, 0) == 0) {
        InterlockedExchange(&ctx->ReswitchRequested, 1);
        WdfTimerStart(ctx->SwitchTimer, WDF_REL_TIMEOUT_IN_MS(ORCHARD_SWITCH_RETRY_MS));
    }
}

BOOLEAN OrchardEvtInterruptReadersFailed(_In_ WDFUSBPIPE Pipe, _In_ NTSTATUS Status, _In_ USBD_STATUS UsbdStatus)
{
    UNREFERENCED_PARAMETER(Pipe);
    UNREFERENCED_PARAMETER(Status);
    UNREFERENCED_PARAMETER(UsbdStatus);
    /* Let the framework reset the pipe and restart the reader (as hidusb would). */
    return TRUE;
}
