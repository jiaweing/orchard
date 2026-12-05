/*
 * Orchard keyboard driver: HID minidriver IOCTLs from HIDClass (via mshidumdf).
 *
 * UMDF cannot marshal HID_XFER_PACKET's embedded pointer, so mshidumdf rewrites the transfer IOCTLs
 * (Microsoft docs and the vhidmini2 sample): for reads from the device the report ID is the input
 * buffer and the report goes into the output buffer; for writes to the device the report is the input
 * buffer and the report ID is the output buffer *length*.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

#define HID_REQUEST_GET_REPORT 0x01
#define HID_REQUEST_SET_REPORT 0x09
#define HID_REPORT_TYPE_INPUT 0x01
#define HID_REPORT_TYPE_OUTPUT 0x02
#define HID_REPORT_TYPE_FEATURE 0x03

static NTSTATUS CopyToRequest(_In_ WDFREQUEST Request, _In_reads_bytes_(Length) const VOID* Source, _In_ size_t Length)
{
    NTSTATUS status;
    PVOID buffer;
    size_t size;
    status = WdfRequestRetrieveOutputBuffer(Request, Length, &buffer, &size);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    RtlCopyMemory(buffer, Source, Length);
    WdfRequestSetInformation(Request, Length);
    return STATUS_SUCCESS;
}

/* Completes queued reads with stored reports, oldest first. */
VOID OrchardDeliverReports(_In_ PDEVICE_CONTEXT Context)
{
    for (;;) {
        WDFREQUEST request;
        NTSTATUS status;
        PVOID buffer;
        size_t size;
        size_t length;

        WdfSpinLockAcquire(Context->Lock);
        if (Context->Ring.Count == 0) {
            WdfSpinLockRelease(Context->Lock);
            return;
        }
        status = WdfIoQueueRetrieveNextRequest(Context->ReadQueue, &request);
        if (!NT_SUCCESS(status)) {
            WdfSpinLockRelease(Context->Lock); /* no read pending: keep the report for the next one */
            return;
        }
        status = WdfRequestRetrieveOutputBuffer(request, 1, &buffer, &size);
        if (!NT_SUCCESS(status)) {
            WdfSpinLockRelease(Context->Lock);
            WdfRequestComplete(request, status);
            continue;
        }
        length = FnRemapRingPop(&Context->Ring, (uint8_t*)buffer, size);
        /* Completing under the lock keeps reports in order when two threads deliver at once. */
        WdfRequestCompleteWithInformation(request, STATUS_SUCCESS, length);
        WdfSpinLockRelease(Context->Lock);
    }
}

/* Report ID from the input buffer, report buffer = output buffer (GET_FEATURE, GET_INPUT_REPORT). */
static NTSTATUS GetReportFromDevice(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ UCHAR ReportType)
{
    NTSTATUS status;
    PUCHAR id;
    PUCHAR buffer;
    size_t idSize;
    size_t size;
    ULONG got = 0;

    if (Context->Transport == OrchardTransportBluetooth) {
        return OrchardBtGetReportRequest(Context, Request, ReportType == HID_REPORT_TYPE_FEATURE);
    }
    status = WdfRequestRetrieveInputBuffer(Request, sizeof(UCHAR), (PVOID*)&id, &idSize);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    status = WdfRequestRetrieveOutputBuffer(Request, 1, (PVOID*)&buffer, &size);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    if (size > 0xFFFF) {
        size = 0xFFFF;
    }
    if (*id == 0) {
        /* No report IDs: HIDClass still expects byte 0 to be the (zero) ID. */
        if (size < 2) {
            return STATUS_BUFFER_TOO_SMALL;
        }
        buffer[0] = 0;
        status = OrchardUsbControlIn(Context, TRUE, HID_REQUEST_GET_REPORT, (USHORT)(ReportType << 8), buffer + 1,
                                     (ULONG)size - 1, &got);
        if (NT_SUCCESS(status)) {
            got += 1;
        }
    } else {
        status = OrchardUsbControlIn(Context, TRUE, HID_REQUEST_GET_REPORT, (USHORT)((ReportType << 8) | *id), buffer,
                                     (ULONG)size, &got);
    }
    if (NT_SUCCESS(status)) {
        WdfRequestSetInformation(Request, got);
    }
    return status;
}

/* Report = input buffer, report ID = output buffer length (SET_FEATURE, SET_OUTPUT_REPORT, WRITE_REPORT). */
static NTSTATUS SendReportToDevice(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ UCHAR ReportType,
                                   _In_ BOOLEAN AllowInterruptOut)
{
    NTSTATUS status;
    WDF_REQUEST_PARAMETERS params;
    PUCHAR buffer;
    size_t size;
    UCHAR id;

    if (Context->Transport == OrchardTransportBluetooth) {
        return OrchardBtSendReportRequest(Context, Request,
                                          ReportType == HID_REPORT_TYPE_FEATURE ? ORCHARD_BT_SET_FEATURE
                                          : (AllowInterruptOut ? ORCHARD_BT_WRITE : ORCHARD_BT_SET_OUTPUT));
    }
    WDF_REQUEST_PARAMETERS_INIT(&params);
    WdfRequestGetParameters(Request, &params);
    id = (UCHAR)params.Parameters.DeviceIoControl.OutputBufferLength;

    status = WdfRequestRetrieveInputBuffer(Request, 1, (PVOID*)&buffer, &size);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    if (size > 0xFFFF) {
        return STATUS_INVALID_BUFFER_SIZE;
    }
    if (id == 0) {
        /* Byte 0 is a placeholder ID; the device gets the report without it. */
        buffer++;
        size--;
    }

    if (AllowInterruptOut && Context->InterruptOutPipe != NULL) {
        WDF_MEMORY_DESCRIPTOR memory;
        WDF_REQUEST_SEND_OPTIONS options;
        ULONG written = 0;
        WDF_MEMORY_DESCRIPTOR_INIT_BUFFER(&memory, buffer, (ULONG)size);
        WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_TIMEOUT);
        WDF_REQUEST_SEND_OPTIONS_SET_TIMEOUT(&options, WDF_REL_TIMEOUT_IN_SEC(ORCHARD_USB_TIMEOUT_SEC));
        status = WdfUsbTargetPipeWriteSynchronously(Context->InterruptOutPipe, WDF_NO_HANDLE, &options, &memory,
                                                    &written);
    } else {
        status = OrchardUsbControlOut(Context, HID_REQUEST_SET_REPORT, (USHORT)((ReportType << 8) | id), buffer,
                                      (ULONG)size);
    }
    if (NT_SUCCESS(status)) {
        WdfRequestSetInformation(Request, size + (id == 0 ? 1 : 0));
    }
    return status;
}

/* IOCTL_HID_GET_STRING / IOCTL_HID_GET_INDEXED_STRING: the input buffer holds string id | (language << 16). */
static NTSTATUS GetString(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ BOOLEAN Indexed)
{
    NTSTATUS status;
    PULONG input;
    size_t inputSize;
    PWCHAR output;
    size_t outputSize;
    USHORT chars;
    UCHAR index;
    USHORT lang;
    ULONG value;

    if (Context->Transport == OrchardTransportBluetooth) {
        return OrchardBtGetStringRequest(Context, Request, Indexed);
    }
    status = WdfRequestRetrieveInputBuffer(Request, sizeof(ULONG), (PVOID*)&input, &inputSize);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    value = *input;
    lang = (USHORT)(value >> 16);
    if (lang == 0) {
        lang = 0x0409;
    }
    if (Indexed) {
        index = (UCHAR)(value & 0xFF);
    } else {
        switch (value & 0xFFFF) {
        case HID_STRING_ID_IMANUFACTURER: index = Context->StringIndex[0]; break;
        case HID_STRING_ID_IPRODUCT: index = Context->StringIndex[1]; break;
        case HID_STRING_ID_ISERIALNUMBER: index = Context->StringIndex[2]; break;
        default: return STATUS_INVALID_PARAMETER;
        }
    }
    if (index == 0) {
        return STATUS_NOT_SUPPORTED;
    }

    status = WdfRequestRetrieveOutputBuffer(Request, sizeof(WCHAR), (PVOID*)&output, &outputSize);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    chars = (USHORT)min(outputSize / sizeof(WCHAR), 0x7FFF);
    if (chars < 1) {
        return STATUS_BUFFER_TOO_SMALL;
    }
    chars -= 1; /* room for the terminating zero */
    status = WdfUsbTargetDeviceQueryString(Context->UsbDevice, WDF_NO_HANDLE, NULL, output, &chars, index, lang);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    output[chars] = L'\0';
    WdfRequestSetInformation(Request, ((size_t)chars + 1) * sizeof(WCHAR));
    return STATUS_SUCCESS;
}

VOID OrchardEvtIoDeviceControl(_In_ WDFQUEUE Queue, _In_ WDFREQUEST Request, _In_ size_t OutputBufferLength,
                               _In_ size_t InputBufferLength, _In_ ULONG IoControlCode)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(WdfIoQueueGetDevice(Queue));
    NTSTATUS status;

    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    switch (IoControlCode) {
    case IOCTL_HID_GET_DEVICE_DESCRIPTOR:
        status = CopyToRequest(Request, &ctx->HidDescriptor, sizeof(HID_DESCRIPTOR));
        break;

    case IOCTL_HID_GET_DEVICE_ATTRIBUTES:
        status = CopyToRequest(Request, &ctx->Attributes, sizeof(HID_DEVICE_ATTRIBUTES));
        break;

    case IOCTL_HID_GET_REPORT_DESCRIPTOR:
        /* The keyboard's own descriptor, unchanged: consumer and vendor collections stay as they are. */
        status = CopyToRequest(Request, ctx->ReportDescriptor, ctx->ReportDescriptorLength);
        break;

    case IOCTL_HID_READ_REPORT:
        status = WdfRequestForwardToIoQueue(Request, ctx->ReadQueue);
        if (NT_SUCCESS(status)) {
            OrchardDeliverReports(ctx);
            return;
        }
        break;

    case IOCTL_HID_WRITE_REPORT:
        status = SendReportToDevice(ctx, Request, HID_REPORT_TYPE_OUTPUT, TRUE);
        break;

    case IOCTL_UMDF_HID_SET_OUTPUT_REPORT:
        status = SendReportToDevice(ctx, Request, HID_REPORT_TYPE_OUTPUT, FALSE);
        break;

    case IOCTL_UMDF_HID_SET_FEATURE:
        status = SendReportToDevice(ctx, Request, HID_REPORT_TYPE_FEATURE, FALSE);
        break;

    case IOCTL_UMDF_HID_GET_FEATURE:
        status = GetReportFromDevice(ctx, Request, HID_REPORT_TYPE_FEATURE);
        break;

    case IOCTL_UMDF_HID_GET_INPUT_REPORT:
        status = GetReportFromDevice(ctx, Request, HID_REPORT_TYPE_INPUT);
        break;

    case IOCTL_HID_GET_STRING:
        status = GetString(ctx, Request, FALSE);
        break;

    case IOCTL_HID_GET_INDEXED_STRING:
        status = GetString(ctx, Request, TRUE);
        break;

    case IOCTL_HID_ACTIVATE_DEVICE:
    case IOCTL_HID_DEACTIVATE_DEVICE:
        status = STATUS_SUCCESS;
        break;

    case IOCTL_HID_SEND_IDLE_NOTIFICATION_REQUEST: /* no selective suspend */
    case IOCTL_UMDF_GET_PHYSICAL_DESCRIPTOR:
    default:
        status = STATUS_NOT_SUPPORTED;
        break;
    }

    WdfRequestComplete(Request, status);
}
