/*
 * Orchard keyboard driver: USB side. Selects the interface, reads the HID and report descriptors from
 * the keyboard, and runs a continuous reader on the interrupt IN endpoint.
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

#define USB_DESCRIPTOR_TYPE_INTERFACE_ 0x04
#define HID_REQUEST_GET_REPORT 0x01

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

/* Finds this interface's HID class descriptor (type 0x21) in the configuration descriptor. */
static VOID ReadHidDescriptor(_In_ PDEVICE_CONTEXT Context, _Out_ PUSHORT ReportLength)
{
    NTSTATUS status;
    USHORT size = 0;
    PUCHAR config = NULL;
    ULONG pos;
    BOOLEAN inInterface = FALSE;

    *ReportLength = 0;
    Context->HidDescriptor.bcdHID = 0x0111;
    Context->HidDescriptor.bCountry = 0;

    status = WdfUsbTargetDeviceRetrieveConfigDescriptor(Context->UsbDevice, NULL, &size);
    if (status != STATUS_BUFFER_TOO_SMALL || size == 0) {
        return;
    }
    config = (PUCHAR)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, size);
    if (config == NULL) {
        return;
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
                Context->HidDescriptor.bcdHID = (USHORT)(config[pos + 2] | (config[pos + 3] << 8));
                Context->HidDescriptor.bCountry = config[pos + 4];
                for (i = 0; i < count && 6 + 3 * (ULONG)i + 3 <= length; i++) {
                    ULONG entry = pos + 6 + 3 * (ULONG)i;
                    if (config[entry] == HID_REPORT_DESCRIPTOR_TYPE) {
                        *ReportLength = (USHORT)(config[entry + 1] | (config[entry + 2] << 8));
                        break;
                    }
                }
                break;
            }
            pos += length;
        }
    }
    HeapFree(GetProcessHeap(), 0, config);
}

static NTSTATUS ReadReportDescriptor(_In_ PDEVICE_CONTEXT Context)
{
    NTSTATUS status = STATUS_UNSUCCESSFUL;
    USHORT declared = 0;
    ULONG want;
    ULONG got = 0;
    int attempt;

    ReadHidDescriptor(Context, &declared);
    want = declared != 0 ? declared : ORCHARD_MAX_REPORT_DESCRIPTOR;
    if (want > ORCHARD_MAX_REPORT_DESCRIPTOR) {
        return STATUS_BUFFER_OVERFLOW;
    }

    for (attempt = 0; attempt < 3; attempt++) {
        status = OrchardUsbControlIn(Context, FALSE, USB_REQUEST_GET_DESCRIPTOR,
                                     (USHORT)(HID_REPORT_DESCRIPTOR_TYPE << 8), Context->ReportDescriptor, want,
                                     &got);
        if (NT_SUCCESS(status) && got > 0) {
            break;
        }
        Sleep(50);
    }
    if (!NT_SUCCESS(status)) {
        return status;
    }
    if (got == 0) {
        return STATUS_DEVICE_DATA_ERROR;
    }
    Context->ReportDescriptorLength = (USHORT)got;

    Context->HidDescriptor.bLength = sizeof(HID_DESCRIPTOR);
    Context->HidDescriptor.bDescriptorType = HID_HID_DESCRIPTOR_TYPE;
    Context->HidDescriptor.bNumDescriptors = 1;
    Context->HidDescriptor.DescriptorList[0].bReportType = HID_REPORT_DESCRIPTOR_TYPE;
    Context->HidDescriptor.DescriptorList[0].wReportLength = Context->ReportDescriptorLength;

    /* Find the Fn bit. If it is not there (unknown firmware), Layout.Valid stays 0 and every report
       passes through unchanged, exactly as with Windows' own driver. */
    FnRemapParseDescriptor(Context->ReportDescriptor, Context->ReportDescriptorLength, &Context->Layout);
    return STATUS_SUCCESS;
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
    ULONG packet = 0;
    ULONG transfer;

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
    Context->InterruptOutPipe = NULL;
    pipes = WdfUsbInterfaceGetNumConfiguredPipes(Context->UsbInterface);
    for (i = 0; i < pipes; i++) {
        WDFUSBPIPE pipe;
        WDF_USB_PIPE_INFORMATION_INIT(&info);
        pipe = WdfUsbInterfaceGetConfiguredPipe(Context->UsbInterface, i, &info);
        if (info.PipeType != WdfUsbPipeTypeInterrupt) {
            continue;
        }
        if (WdfUsbTargetPipeIsInEndpoint(pipe) && Context->InterruptInPipe == NULL) {
            Context->InterruptInPipe = pipe;
            packet = info.MaximumPacketSize;
        } else if (WdfUsbTargetPipeIsOutEndpoint(pipe) && Context->InterruptOutPipe == NULL) {
            Context->InterruptOutPipe = pipe;
        }
    }
    if (Context->InterruptInPipe == NULL || packet == 0) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }
    status = ReadReportDescriptor(Context);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    /* Read length: the longest input report, rounded up to whole packets (a shorter read could
       overrun on a long report), within one ring slot. */
    transfer = Context->Layout.MaxInputReportBytes;
    if (transfer < packet) {
        transfer = packet;
    }
    transfer = ((transfer + packet - 1) / packet) * packet;
    if (transfer > FNREMAP_RING_SLOT_BYTES) {
        transfer = (FNREMAP_RING_SLOT_BYTES / packet) * packet;
        if (transfer == 0) {
            return STATUS_DEVICE_CONFIGURATION_ERROR;
        }
    }

    WDF_USB_CONTINUOUS_READER_CONFIG_INIT(&reader, OrchardEvtInterruptReadComplete, Context, transfer);
    reader.EvtUsbTargetPipeReadersFailed = OrchardEvtInterruptReadersFailed;
    /* One read at a time, so a key release can never overtake its press. */
    reader.NumPendingReads = 1;
    return WdfUsbTargetPipeConfigContinuousReader(Context->InterruptInPipe, &reader);
}

VOID OrchardEvtInterruptReadComplete(_In_ WDFUSBPIPE Pipe, _In_ WDFMEMORY Buffer, _In_ size_t NumBytesTransferred,
                                     _In_ WDFCONTEXT Context)
{
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)Context;
    UCHAR report[FNREMAP_RING_SLOT_BYTES];
    size_t length = NumBytesTransferred;
    PVOID data;

    UNREFERENCED_PARAMETER(Pipe);
    if (length == 0) {
        return;
    }
    if (length > sizeof(report)) {
        length = sizeof(report);
    }
    data = WdfMemoryGetBuffer(Buffer, NULL);
    RtlCopyMemory(report, data, length);

    FnRemapApply(&ctx->Layout, (FNREMAP_MODE)InterlockedCompareExchange(&ctx->Mode, 0, 0), report, length);

    WdfSpinLockAcquire(ctx->Lock);
    FnRemapRingPush(&ctx->Ring, report, length);
    WdfSpinLockRelease(ctx->Lock);
    SecureZeroMemory(report, sizeof(report));

    OrchardDeliverReports(ctx);
}

BOOLEAN OrchardEvtInterruptReadersFailed(_In_ WDFUSBPIPE Pipe, _In_ NTSTATUS Status, _In_ USBD_STATUS UsbdStatus)
{
    UNREFERENCED_PARAMETER(Pipe);
    UNREFERENCED_PARAMETER(Status);
    UNREFERENCED_PARAMETER(UsbdStatus);
    /* Let the framework reset the pipe and restart the reader (as hidusb would). */
    return TRUE;
}
