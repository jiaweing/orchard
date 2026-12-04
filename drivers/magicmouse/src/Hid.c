/*
 * Orchard Magic Mouse driver: HID minidriver IOCTLs from HIDClass (via mshidumdf).
 *
 * Windows sees the mouse described by MmBuildReportDescriptor: input report 1 (buttons, X, Y, wheel,
 * AC Pan) and feature report 2 (resolution multipliers, which mouhid sets when it starts). The mouse's
 * own reports never go up as they are.
 *
 * UMDF cannot marshal HID_XFER_PACKET's embedded pointer, so mshidumdf rewrites the transfer IOCTLs
 * (Microsoft docs and the vhidmini2 sample): for reads from the device the report ID is the input
 * buffer and the report goes into the output buffer; for writes to the device the report is the input
 * buffer and the report ID is the output buffer *length*.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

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

/* Caller holds Context->Lock. */
VOID OrchardQueueOutputs(_In_ PDEVICE_CONTEXT Context, _In_reads_(Count) const MM_MOUSE_OUT* Outputs, _In_ int Count)
{
    int i;
    for (i = 0; i < Count; i++) {
        MmQueuePush(&Context->Out, &Outputs[i]);
    }
}

/* Completes queued reads with waiting reports, oldest first. */
VOID OrchardDeliverReports(_In_ PDEVICE_CONTEXT Context)
{
    for (;;) {
        WDFREQUEST request;
        NTSTATUS status;
        PVOID buffer;
        size_t size;
        size_t length;
        MM_MOUSE_OUT report;

        WdfSpinLockAcquire(Context->Lock);
        if (Context->Out.Count == 0) {
            WdfSpinLockRelease(Context->Lock);
            return;
        }
        status = WdfIoQueueRetrieveNextRequest(Context->ReadQueue, &request);
        if (!NT_SUCCESS(status)) {
            WdfSpinLockRelease(Context->Lock); /* no read pending: keep the report for the next one */
            return;
        }
        status = WdfRequestRetrieveOutputBuffer(request, MM_HID_INPUT_REPORT_BYTES, &buffer, &size);
        if (!NT_SUCCESS(status)) {
            WdfSpinLockRelease(Context->Lock);
            WdfRequestComplete(request, status);
            continue;
        }
        MmQueuePop(&Context->Out, &report);
        length = MmWriteInputReport(&report, (uint8_t*)buffer, size);
        /* Completing under the lock keeps reports in order when two threads deliver at once. */
        WdfRequestCompleteWithInformation(request, STATUS_SUCCESS, length);
        WdfSpinLockRelease(Context->Lock);
    }
}

/* GET_FEATURE / GET_INPUT_REPORT: report ID in the input buffer, report into the output buffer. */
static NTSTATUS GetReport(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ BOOLEAN Feature)
{
    NTSTATUS status;
    PUCHAR id;
    PUCHAR buffer;
    size_t idSize;
    size_t size;
    size_t length;

    status = WdfRequestRetrieveInputBuffer(Request, sizeof(UCHAR), (PVOID*)&id, &idSize);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    status = WdfRequestRetrieveOutputBuffer(Request, 1, (PVOID*)&buffer, &size);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    if (Feature) {
        if (*id != MM_HID_FEATURE_REPORT_ID) {
            return STATUS_INVALID_PARAMETER;
        }
        WdfSpinLockAcquire(Context->Lock);
        length = MmWriteFeatureReport(Context->Engine.WheelSelector, Context->Engine.PanSelector, buffer, size);
        WdfSpinLockRelease(Context->Lock);
    } else {
        MM_MOUSE_OUT idle;
        if (*id != MM_HID_INPUT_REPORT_ID) {
            return STATUS_INVALID_PARAMETER;
        }
        RtlZeroMemory(&idle, sizeof(idle));
        WdfSpinLockAcquire(Context->Lock);
        idle.Buttons = Context->Engine.EmittedButtons;
        WdfSpinLockRelease(Context->Lock);
        length = MmWriteInputReport(&idle, buffer, size);
    }
    if (length == 0) {
        return STATUS_BUFFER_TOO_SMALL;
    }
    WdfRequestSetInformation(Request, length);
    return STATUS_SUCCESS;
}

/* SET_FEATURE: report in the input buffer, report ID = output buffer length. Only report 2. */
static NTSTATUS SetFeature(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request)
{
    NTSTATUS status;
    WDF_REQUEST_PARAMETERS params;
    PUCHAR buffer;
    size_t size;
    UCHAR wheel = 0, pan = 0;

    WDF_REQUEST_PARAMETERS_INIT(&params);
    WdfRequestGetParameters(Request, &params);
    if ((UCHAR)params.Parameters.DeviceIoControl.OutputBufferLength != MM_HID_FEATURE_REPORT_ID) {
        return STATUS_INVALID_PARAMETER;
    }
    status = WdfRequestRetrieveInputBuffer(Request, MM_HID_FEATURE_REPORT_BYTES, (PVOID*)&buffer, &size);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    if (!MmReadFeatureReport(buffer, size, &wheel, &pan)) {
        return STATUS_INVALID_PARAMETER;
    }
    WdfSpinLockAcquire(Context->Lock);
    MmEngineSetSelectors(&Context->Engine, wheel, pan);
    WdfSpinLockRelease(Context->Lock);
    WdfRequestSetInformation(Request, MM_HID_FEATURE_REPORT_BYTES);
    return STATUS_SUCCESS;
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
        status = CopyToRequest(Request, ctx->ReportDescriptor, ctx->ReportDescriptorLength);
        break;

    case IOCTL_HID_READ_REPORT:
        status = WdfRequestForwardToIoQueue(Request, ctx->ReadQueue);
        if (NT_SUCCESS(status)) {
            OrchardDeliverReports(ctx);
            return;
        }
        break;

    case IOCTL_UMDF_HID_SET_FEATURE:
        status = SetFeature(ctx, Request);
        break;

    case IOCTL_UMDF_HID_GET_FEATURE:
        status = GetReport(ctx, Request, TRUE);
        break;

    case IOCTL_UMDF_HID_GET_INPUT_REPORT:
        status = GetReport(ctx, Request, FALSE);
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

    case IOCTL_HID_WRITE_REPORT:            /* the presented mouse has no output reports */
    case IOCTL_UMDF_HID_SET_OUTPUT_REPORT:
    case IOCTL_HID_SEND_IDLE_NOTIFICATION_REQUEST: /* no selective suspend */
    case IOCTL_UMDF_GET_PHYSICAL_DESCRIPTOR:
    default:
        status = STATUS_NOT_SUPPORTED;
        break;
    }

    WdfRequestComplete(Request, status);
}
