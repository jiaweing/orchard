/*
 * Orchard keyboard driver: USB side. Selects the interface, reads the HID and report descriptors from
 * the keyboard, and runs a continuous reader on the interrupt IN endpoint. The report handling, the
 * key-state guard's poll timer and the all-keys-up and remap resends are shared with Bluetooth mode.
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

#define USB_DESCRIPTOR_TYPE_INTERFACE_ 0x04
#define HID_REQUEST_GET_REPORT 0x01
#define HID_REPORT_TYPE_INPUT 0x01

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
    UNREFERENCED_PARAMETER(Pipe);
    OrchardProcessInputReport((PDEVICE_CONTEXT)Context, (const UCHAR*)WdfMemoryGetBuffer(Buffer, NULL),
                              NumBytesTransferred);
}

/* Every input report, from the USB interrupt pipe or (Bluetooth mode) the keyboard collection below. */
VOID OrchardProcessInputReport(_In_ PDEVICE_CONTEXT Context, _In_reads_bytes_(Length) const UCHAR* Data,
                               _In_ size_t Length)
{
    PDEVICE_CONTEXT ctx = Context;
    UCHAR report[FNREMAP_RING_SLOT_BYTES];
    size_t length = Length;
    uint32_t pollMs;
    FNREMAP_MODE mode;
    int fnIn;

    if (length == 0) {
        return;
    }
    if (length > sizeof(report)) {
        length = sizeof(report);
    }
    RtlCopyMemory(report, Data, length);

    /* Rewrite, remember and queue under one lock, so a poll result can tell whether it is older than
       this report (see FnRemap.h, key-state guard). */
    WdfSpinLockAcquire(ctx->Lock);
    mode = (FNREMAP_MODE)InterlockedCompareExchange(&ctx->Mode, 0, 0);
    fnIn = FnRemapTraceFn(&ctx->Layout, report, length);
    pollMs = FnRemapGuardOnReport(&ctx->Guard, &ctx->Layout, mode, report, length);
    OrchardTraceLocked(ctx, FnRemapTraceInterrupt, FnRemapTraceReportId(&ctx->Layout, report, length), length, fnIn,
                       FnRemapTraceFn(&ctx->Layout, report, length), mode);
    FnRemapRingPush(&ctx->Ring, report, length);
    WdfSpinLockRelease(ctx->Lock);
    SecureZeroMemory(report, sizeof(report));

    OrchardDeliverReports(ctx);
    if (pollMs != 0 && InterlockedCompareExchange(&ctx->Running, 0, 0)) {
        WdfTimerStart(ctx->PollTimer, WDF_REL_TIMEOUT_IN_MS(pollMs));
    }
}

BOOLEAN OrchardEvtInterruptReadersFailed(_In_ WDFUSBPIPE Pipe, _In_ NTSTATUS Status, _In_ USBD_STATUS UsbdStatus)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(WdfIoTargetGetDevice(WdfUsbTargetPipeGetIoTarget(Pipe)));
    InterlockedIncrement(&ctx->ReaderFailures);
    InterlockedExchange(&ctx->LastReaderStatus, (LONG)Status);
    InterlockedExchange(&ctx->LastUsbdStatus, (LONG)UsbdStatus);
    /* Reports may have been lost while the reader was down, a key release among them. Release whatever
       Windows was last told is held; the keyboard's next report presses again what really is. */
    OrchardSendKeysUp(ctx, FALSE);
    /* Let the framework reset the pipe and restart the reader (as hidusb would). */
    return TRUE;
}

/* All-keys-up report to Windows (stop, removal, reader failure). */
VOID OrchardSendKeysUp(_In_ PDEVICE_CONTEXT Context, _In_ BOOLEAN Force)
{
    UCHAR report[FNREMAP_GUARD_REPORT_BYTES];
    size_t length;

    WdfSpinLockAcquire(Context->Lock);
    length = FnRemapGuardKeysUp(&Context->Guard, &Context->Layout, Force ? 1 : 0, report, sizeof(report));
    if (length != 0) {
        OrchardTraceLocked(Context, FnRemapTraceKeysUp, FnRemapTraceReportId(&Context->Layout, report, length), length,
                           FNREMAP_TRACE_NONE, FnRemapTraceFn(&Context->Layout, report, length),
                           (FNREMAP_MODE)InterlockedCompareExchange(&Context->Mode, 0, 0));
        FnRemapRingPush(&Context->Ring, report, length);
    }
    WdfSpinLockRelease(Context->Lock);
    if (length != 0) {
        OrchardDeliverReports(Context);
    }
}

/* FnMapping changed: send the last keyboard report again, rewritten for the new mapping. */
VOID OrchardResendForMode(_In_ PDEVICE_CONTEXT Context)
{
    UCHAR report[FNREMAP_GUARD_REPORT_BYTES];
    size_t length;
    FNREMAP_MODE mode = (FNREMAP_MODE)InterlockedCompareExchange(&Context->Mode, 0, 0);

    WdfSpinLockAcquire(Context->Lock);
    length = FnRemapGuardRemap(&Context->Guard, &Context->Layout, mode, report, sizeof(report));
    if (length != 0) {
        OrchardTraceLocked(Context, FnRemapTraceRemap, FnRemapTraceReportId(&Context->Layout, report, length), length,
                           FNREMAP_TRACE_NONE, FnRemapTraceFn(&Context->Layout, report, length), mode);
        FnRemapRingPush(&Context->Ring, report, length);
    }
    WdfSpinLockRelease(Context->Lock);
    SecureZeroMemory(report, sizeof(report));
    if (length != 0) {
        OrchardDeliverReports(Context);
    }
}

/* While globe is held: ask the keyboard for its current keys (GET_REPORT, Input) and send them up if
   Windows was told something else, e.g. because the "globe released" report got lost. */
VOID OrchardEvtPollTimer(_In_ WDFTIMER Timer)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(WdfTimerGetParentObject(Timer));
    FNREMAP_MODE mode = (FNREMAP_MODE)InterlockedCompareExchange(&ctx->Mode, 0, 0);
    UCHAR polled[FNREMAP_GUARD_REPORT_BYTES];
    UCHAR out[FNREMAP_GUARD_REPORT_BYTES];
    size_t bytes = FnRemapKeyboardReportBytes(&ctx->Layout);
    ULONG got = 0;
    NTSTATUS status;
    size_t length;
    uint32_t next = 0;
    BOOLEAN poll;

    if (bytes == 0 || !InterlockedCompareExchange(&ctx->Running, 0, 0)) {
        return;
    }
    WdfSpinLockAcquire(ctx->Lock);
    poll = FnRemapGuardWantsPoll(&ctx->Guard, mode) && !ctx->Guard.Polling;
    if (poll) {
        FnRemapGuardBeginPoll(&ctx->Guard);
    }
    WdfSpinLockRelease(ctx->Lock);
    if (!poll) {
        return;
    }

    RtlZeroMemory(polled, sizeof(polled));
    if (ctx->Transport == OrchardTransportBluetooth) {
        /* GET_REPORT (Input) through the keyboard collection below; byte 0 is the report ID either way. */
        status = OrchardBtGetReport(ctx, IOCTL_HID_GET_INPUT_REPORT, ctx->Layout.UsesReportIds ? ctx->Layout.ReportId : 0,
                                    polled, (ULONG)bytes, &got);
    } else if (ctx->Layout.UsesReportIds) {
        status = OrchardUsbControlIn(ctx, TRUE, HID_REQUEST_GET_REPORT,
                                     (USHORT)((HID_REPORT_TYPE_INPUT << 8) | ctx->Layout.ReportId), polled, (ULONG)bytes,
                                     &got);
    } else {
        status = OrchardUsbControlIn(ctx, TRUE, HID_REQUEST_GET_REPORT, (USHORT)(HID_REPORT_TYPE_INPUT << 8), polled,
                                     (ULONG)bytes, &got);
    }

    WdfSpinLockAcquire(ctx->Lock);
    length = FnRemapGuardOnPoll(&ctx->Guard, &ctx->Layout, mode, NT_SUCCESS(status) ? 1 : 0, polled, got, out,
                                sizeof(out), &next);
    OrchardTraceLocked(ctx, NT_SUCCESS(status) ? FnRemapTracePoll : FnRemapTracePollFailed,
                       FnRemapTraceReportId(&ctx->Layout, polled, got), got,
                       NT_SUCCESS(status) ? FnRemapTraceFn(&ctx->Layout, polled, got) : FNREMAP_TRACE_NONE,
                       length != 0 ? FnRemapTraceFn(&ctx->Layout, out, length) : FNREMAP_TRACE_NONE, mode);
    if (length != 0) {
        FnRemapRingPush(&ctx->Ring, out, length);
    }
    WdfSpinLockRelease(ctx->Lock);
    SecureZeroMemory(polled, sizeof(polled));
    SecureZeroMemory(out, sizeof(out));

    if (length != 0) {
        OrchardDeliverReports(ctx);
    }
    if (next != 0 && InterlockedCompareExchange(&ctx->Running, 0, 0)) {
        WdfTimerStart(ctx->PollTimer, WDF_REL_TIMEOUT_IN_MS(next));
    }
}

VOID OrchardTraceLocked(_In_ PDEVICE_CONTEXT Context, _In_ FNREMAP_TRACE_SOURCE Source, _In_ uint8_t ReportId,
                        _In_ size_t Length, _In_ int FnIn, _In_ int FnOut, _In_ FNREMAP_MODE Mode)
{
    if (!InterlockedCompareExchange(&Context->TraceEnabled, 0, 0)) {
        return;
    }
    FnRemapTraceAdd(&Context->Trace, (uint32_t)(GetTickCount64() - Context->StartTick), Source, ReportId, Length, FnIn,
                    FnOut, Mode);
}

/* Statistics and the opt-in trace, once a second (both transports). */
VOID OrchardEvtStatsTimer(_In_ WDFTIMER Timer)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(WdfTimerGetParentObject(Timer));
    OrchardWriteGuardStats(ctx);
    OrchardWriteTrace(ctx);
}
