/*
 * Orchard keyboard driver: Bluetooth side (driver 1.5.0.0). See BtHid.h for the stack.
 *
 * The driver sits on the keyboard's HID collection that Windows' HidBth and HIDClass made for the
 * Bluetooth keyboard (...&Col01), in place of kbdhid. It opens that collection through the framework's
 * local target with a file object (WdfIoTargetOpenLocalTargetByFile: HIDClass collection PDOs fail
 * requests without one), reads its input reports one at a time, rewrites the Fn bit exactly like the
 * USB path (FnRemap.c guard), and completes HIDClass's reads with them. Output and feature reports and
 * strings go down to the collection as the public HID IOCTLs. The report descriptor comes from the
 * keyboard's cached SDP record (BtHid.c); there is no USB in this mode.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "Driver.h"

#define ORCHARD_BT_TIMEOUT_SEC 2
#define ORCHARD_BT_SDP_KEY L"SYSTEM\\CurrentControlSet\\Services\\BTHPORT\\Parameters\\Devices\\"
#define ORCHARD_BT_MAX_SDP_RECORD 4096

/* DEVPKEY_Device_Parent */
static const DEVPROPKEY OrchardParentKey = { { 0x4340a6c5, 0x93fa, 0x4706, { 0x97, 0x2c, 0x7b, 0x64, 0x80, 0x08, 0xa5, 0xa7 } }, 8 };

static VOID SetTimeout(_Out_ PWDF_REQUEST_SEND_OPTIONS Options)
{
    WDF_REQUEST_SEND_OPTIONS_INIT(Options, WDF_REQUEST_SEND_OPTION_TIMEOUT);
    WDF_REQUEST_SEND_OPTIONS_SET_TIMEOUT(Options, WDF_REL_TIMEOUT_IN_SEC(ORCHARD_BT_TIMEOUT_SEC));
}

static VOID Narrow(_In_reads_(Count) const WCHAR* Wide, _In_ size_t Count, _Out_writes_(Size) char* Out, _In_ size_t Size)
{
    size_t i;
    for (i = 0; i + 1 < Size && i < Count && Wide[i] != 0; i++) {
        Out[i] = (Wide[i] < 0x80) ? (char)Wide[i] : '?';
    }
    Out[i] = 0;
}

/* First hardware ID of this device: USB (the 1.4.0.0 path) or the Bluetooth keyboard collection. */
ORCHARD_TRANSPORT OrchardDetectTransport(_In_ PDEVICE_CONTEXT Context)
{
    WDFMEMORY memory = NULL;
    size_t size = 0;
    const WCHAR* ids;
    char first[256];
    ORCHARD_TRANSPORT transport;

    if (!NT_SUCCESS(WdfDeviceAllocAndQueryProperty(Context->Device, DevicePropertyHardwareID, PagedPool,
                                                   WDF_NO_OBJECT_ATTRIBUTES, &memory))) {
        return OrchardTransportUnknown;
    }
    ids = (const WCHAR*)WdfMemoryGetBuffer(memory, &size);
    Narrow(ids, size / sizeof(WCHAR), first, sizeof(first));
    WdfObjectDelete(memory);
    transport = BtHidTransportFromHardwareId(first);
    return transport;
}

static NTSTATUS SendIoctl(_In_ PDEVICE_CONTEXT Context, _In_ ULONG Code, _In_opt_ PVOID Input, _In_ ULONG InputLength,
                          _In_opt_ PVOID Output, _In_ ULONG OutputLength, _Out_ PULONG_PTR Returned)
{
    WDF_MEMORY_DESCRIPTOR in;
    WDF_MEMORY_DESCRIPTOR out;
    WDF_REQUEST_SEND_OPTIONS options;

    *Returned = 0;
    if (Input != NULL) {
        WDF_MEMORY_DESCRIPTOR_INIT_BUFFER(&in, Input, InputLength);
    }
    if (Output != NULL) {
        WDF_MEMORY_DESCRIPTOR_INIT_BUFFER(&out, Output, OutputLength);
    }
    SetTimeout(&options);
    return WdfIoTargetSendIoctlSynchronously(Context->HidTarget, WDF_NO_HANDLE, Code, Input != NULL ? &in : NULL,
                                             Output != NULL ? &out : NULL, &options, Returned);
}

/* GET_INPUT_REPORT / GET_FEATURE on the keyboard collection: Buffer[0] = report ID in, report out. */
NTSTATUS OrchardBtGetReport(_In_ PDEVICE_CONTEXT Context, _In_ ULONG Code, _In_ UCHAR ReportId,
                            _Out_writes_bytes_(Length) PUCHAR Buffer, _In_ ULONG Length, _Out_ PULONG Transferred)
{
    ULONG_PTR returned = 0;
    NTSTATUS status;
    *Transferred = 0;
    if (Length < 1 || Context->HidTarget == NULL) {
        return STATUS_INVALID_PARAMETER;
    }
    RtlZeroMemory(Buffer, Length);
    Buffer[0] = ReportId;
    status = SendIoctl(Context, Code, NULL, 0, Buffer, Length, &returned);
    if (NT_SUCCESS(status)) {
        *Transferred = (ULONG)min(returned, (ULONG_PTR)Length);
    }
    return status;
}

/* Reads every cached SDP record of this keyboard until one has a HID descriptor. */
static BOOLEAN DescriptorFromSdp(_In_ PDEVICE_CONTEXT Context, _In_z_ const char* Address)
{
    static const WCHAR* subkeys[] = { L"\\CachedServices", L"\\DynamicCachedServices" };
    BOOLEAN found = FALSE;
    size_t k;
    PUCHAR record = (PUCHAR)HeapAlloc(GetProcessHeap(), 0, ORCHARD_BT_MAX_SDP_RECORD);
    if (record == NULL) {
        return FALSE;
    }
    for (k = 0; k < ARRAYSIZE(subkeys) && !found; k++) {
        WCHAR path[256];
        HKEY key;
        DWORD index;
        if (FAILED(StringCchPrintfW(path, ARRAYSIZE(path), L"%s%hs%s", ORCHARD_BT_SDP_KEY, Address, subkeys[k])) ||
            RegOpenKeyExW(HKEY_LOCAL_MACHINE, path, 0, KEY_QUERY_VALUE, &key) != ERROR_SUCCESS) {
            continue;
        }
        for (index = 0; !found; index++) {
            WCHAR name[64];
            DWORD nameLength = ARRAYSIZE(name);
            DWORD type = 0;
            DWORD size = ORCHARD_BT_MAX_SDP_RECORD;
            const uint8_t* descriptor = NULL;
            uint8_t country = 0;
            uint16_t bcd = 0;
            size_t length;
            LONG result = RegEnumValueW(key, index, name, &nameLength, NULL, &type, record, &size);
            if (result == ERROR_NO_MORE_ITEMS) {
                break;
            }
            if (result != ERROR_SUCCESS || type != REG_BINARY) {
                continue;
            }
            length = BtHidSdpFindDescriptor(record, size, &descriptor, &country, &bcd);
            if (length == 0) {
                continue;
            }
            length = BtHidBuildDescriptor(descriptor, length, Context->ReportDescriptor, sizeof(Context->ReportDescriptor));
            if (length != 0) {
                Context->ReportDescriptorLength = (USHORT)length;
                Context->HidDescriptor.bcdHID = bcd;
                Context->HidDescriptor.bCountry = country;
                found = TRUE;
            }
        }
        RegCloseKey(key);
    }
    HeapFree(GetProcessHeap(), 0, record);
    return found;
}

static NTSTATUS ReadDescriptor(_In_ PDEVICE_CONTEXT Context)
{
    WCHAR parent[512];
    char narrow[512];
    char address[13];
    ULONG required = 0;
    DEVPROPTYPE type = 0;
    WDF_DEVICE_PROPERTY_DATA data;
    size_t length;

    Context->HidDescriptor.bcdHID = 0x0111;
    Context->HidDescriptor.bCountry = 0;
    Context->DescriptorSource = "none";

    WDF_DEVICE_PROPERTY_DATA_INIT(&data, &OrchardParentKey);
    RtlZeroMemory(parent, sizeof(parent));
    if (NT_SUCCESS(WdfDeviceQueryPropertyEx(Context->Device, &data, sizeof(parent) - sizeof(WCHAR), parent, &required,
                                            &type)) && type == DEVPROP_TYPE_STRING) {
        Narrow(parent, ARRAYSIZE(parent), narrow, sizeof(narrow));
        if (BtHidAddressFromInstanceId(narrow, address) && DescriptorFromSdp(Context, address)) {
            Context->DescriptorSource = "sdp";
        }
    }
    if (Context->ReportDescriptorLength == 0 && Context->Attributes.ProductID == 0x0320) {
        /* The record could not be read: the A3203's own keyboard collection, known from its record. */
        length = BtHidBuildDescriptor(BtHidBuiltinA3203, BtHidBuiltinA3203Length, Context->ReportDescriptor,
                                      sizeof(Context->ReportDescriptor));
        if (length != 0) {
            Context->ReportDescriptorLength = (USHORT)length;
            Context->HidDescriptor.bCountry = 0x21;
            Context->DescriptorSource = "builtin";
        }
    }
    if (Context->ReportDescriptorLength == 0) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }
    Context->HidDescriptor.bLength = sizeof(HID_DESCRIPTOR);
    Context->HidDescriptor.bDescriptorType = HID_HID_DESCRIPTOR_TYPE;
    Context->HidDescriptor.bNumDescriptors = 1;
    Context->HidDescriptor.DescriptorList[0].bReportType = HID_REPORT_DESCRIPTOR_TYPE;
    Context->HidDescriptor.DescriptorList[0].wReportLength = Context->ReportDescriptorLength;
    Context->GuardReportId = BtHidGuardReportId(Context->ReportDescriptor, Context->ReportDescriptorLength);
    FnRemapParseDescriptor(Context->ReportDescriptor, Context->ReportDescriptorLength, &Context->Layout);
    return STATUS_SUCCESS;
}

NTSTATUS OrchardBtStart(_In_ PDEVICE_CONTEXT Context)
{
    NTSTATUS status;
    WDF_IO_TARGET_OPEN_PARAMS open;
    WDF_OBJECT_ATTRIBUTES attributes;
    HID_COLLECTION_INFORMATION info;
    ULONG_PTR returned = 0;

    if (Context->HidTarget == NULL) {
        WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
        attributes.ParentObject = Context->Device;
        status = WdfIoTargetCreate(Context->Device, &attributes, &Context->HidTarget);
        if (!NT_SUCCESS(status)) {
            return status;
        }
    }
    /* The collection below, with a file object of its own (HIDClass needs one for every request). */
    WDF_IO_TARGET_OPEN_PARAMS_INIT_OPEN_BY_FILE(&open, NULL);
    open.DesiredAccess = GENERIC_READ | GENERIC_WRITE;
    open.ShareAccess = FILE_SHARE_READ | FILE_SHARE_WRITE;
    status = WdfIoTargetOpen(Context->HidTarget, &open);
    if (!NT_SUCCESS(status)) {
        WDF_IO_TARGET_OPEN_PARAMS_INIT_OPEN_BY_FILE(&open, NULL);
        status = WdfIoTargetOpen(Context->HidTarget, &open);
    }
    Context->LastOpenStatus = status;
    if (!NT_SUCCESS(status)) {
        return status;
    }

    RtlZeroMemory(&info, sizeof(info));
    status = SendIoctl(Context, IOCTL_HID_GET_COLLECTION_INFORMATION, NULL, 0, &info, sizeof(info), &returned);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    RtlZeroMemory(&Context->Attributes, sizeof(Context->Attributes));
    Context->Attributes.Size = sizeof(HID_DEVICE_ATTRIBUTES);
    Context->Attributes.VendorID = info.VendorID;
    Context->Attributes.ProductID = info.ProductID;
    Context->Attributes.VersionNumber = info.VersionNumber;

    Context->ReportDescriptorLength = 0;
    status = ReadDescriptor(Context);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    /* One keyboard report per read (HIDClass fills a longer buffer with several), one read at a time so
       a release can never overtake its press. */
    Context->ReadLength = Context->Layout.MaxInputReportBytes;
    if (Context->ReadLength < 2 || Context->ReadLength > FNREMAP_RING_SLOT_BYTES) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }
    if (Context->ReadRequest == NULL) {
        WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
        attributes.ParentObject = Context->HidTarget;
        status = WdfRequestCreate(&attributes, Context->HidTarget, &Context->ReadRequest);
        if (!NT_SUCCESS(status)) {
            return status;
        }
    }
    if (Context->ReadMemory != NULL) {
        WdfObjectDelete(Context->ReadMemory);
        Context->ReadMemory = NULL;
    }
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = Context->ReadRequest;
    return WdfMemoryCreate(&attributes, PagedPool, 'dkrO', Context->ReadLength, &Context->ReadMemory, NULL);
}

VOID OrchardBtClose(_In_ PDEVICE_CONTEXT Context)
{
    if (Context->HidTarget != NULL) {
        WdfIoTargetClose(Context->HidTarget);
    }
}

static VOID OrchardBtReadComplete(_In_ WDFREQUEST Request, _In_ WDFIOTARGET Target,
                                  _In_ PWDF_REQUEST_COMPLETION_PARAMS Params, _In_ WDFCONTEXT Context);

static VOID ScheduleRetry(_In_ PDEVICE_CONTEXT Context)
{
    LONG failures = InterlockedIncrement(&Context->ConsecutiveReadFailures);
    LONG delay = failures < 5 ? 50 : (failures < 20 ? 250 : 1000);
    InterlockedExchange(&Context->ReadPending, 0);
    if (InterlockedCompareExchange(&Context->Running, 0, 0)) {
        WdfTimerStart(Context->RetryTimer, WDF_REL_TIMEOUT_IN_MS(delay));
    }
}

static VOID SendRead(_In_ PDEVICE_CONTEXT Context)
{
    WDF_REQUEST_REUSE_PARAMS reuse;
    NTSTATUS status;

    if (!InterlockedCompareExchange(&Context->Running, 0, 0)) {
        InterlockedExchange(&Context->ReadPending, 0);
        return;
    }
    WDF_REQUEST_REUSE_PARAMS_INIT(&reuse, WDF_REQUEST_REUSE_NO_FLAGS, STATUS_SUCCESS);
    status = WdfRequestReuse(Context->ReadRequest, &reuse);
    if (NT_SUCCESS(status)) {
        status = WdfIoTargetFormatRequestForRead(Context->HidTarget, Context->ReadRequest, Context->ReadMemory, NULL, NULL);
    }
    if (!NT_SUCCESS(status)) {
        InterlockedExchange(&Context->LastReaderStatus, (LONG)status);
        ScheduleRetry(Context);
        return;
    }
    WdfRequestSetCompletionRoutine(Context->ReadRequest, OrchardBtReadComplete, Context);
    InterlockedExchange(&Context->ReadPending, 1);
    if (!WdfRequestSend(Context->ReadRequest, Context->HidTarget, WDF_NO_SEND_OPTIONS)) {
        InterlockedExchange(&Context->LastReaderStatus, (LONG)WdfRequestGetStatus(Context->ReadRequest));
        InterlockedIncrement(&Context->ReaderFailures);
        ScheduleRetry(Context);
    }
}

static VOID OrchardBtReadComplete(_In_ WDFREQUEST Request, _In_ WDFIOTARGET Target,
                                  _In_ PWDF_REQUEST_COMPLETION_PARAMS Params, _In_ WDFCONTEXT Context)
{
    PDEVICE_CONTEXT ctx = (PDEVICE_CONTEXT)Context;
    NTSTATUS status = Params->IoStatus.Status;
    size_t bytes = (size_t)Params->IoStatus.Information;

    UNREFERENCED_PARAMETER(Request);
    UNREFERENCED_PARAMETER(Target);

    if (!InterlockedCompareExchange(&ctx->Running, 0, 0) || status == STATUS_CANCELLED) {
        InterlockedExchange(&ctx->ReadPending, 0);
        return;
    }
    if (!NT_SUCCESS(status)) {
        InterlockedIncrement(&ctx->ReaderFailures);
        InterlockedExchange(&ctx->LastReaderStatus, (LONG)status);
        /* Reports may have been lost: release whatever Windows was last told is held (as on USB). */
        OrchardSendKeysUp(ctx, FALSE);
        ScheduleRetry(ctx);
        return;
    }
    InterlockedExchange(&ctx->ConsecutiveReadFailures, 0);
    {
        /* The buffer holds exactly one keyboard report, so HIDClass returns one report per read. */
        PUCHAR data = (PUCHAR)WdfMemoryGetBuffer(ctx->ReadMemory, NULL);
        if (bytes > ctx->ReadLength) {
            bytes = ctx->ReadLength;
        }
        if (bytes != 0) {
            OrchardProcessInputReport(ctx, data, bytes);
        }
        SecureZeroMemory(data, ctx->ReadLength);
    }
    SendRead(ctx);
}

VOID OrchardEvtRetryTimer(_In_ WDFTIMER Timer)
{
    PDEVICE_CONTEXT ctx = GetDeviceContext(WdfTimerGetParentObject(Timer));
    if (InterlockedCompareExchange(&ctx->Running, 0, 0) && !InterlockedCompareExchange(&ctx->ReadPending, 0, 0)) {
        SendRead(ctx);
    }
}

NTSTATUS OrchardBtStartReader(_In_ PDEVICE_CONTEXT Context)
{
    NTSTATUS status;
    if (Context->HidTarget == NULL || Context->ReadRequest == NULL || Context->ReadMemory == NULL) {
        return STATUS_DEVICE_CONFIGURATION_ERROR;
    }
    status = WdfIoTargetStart(Context->HidTarget);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    InterlockedExchange(&Context->ConsecutiveReadFailures, 0);
    SendRead(Context);
    return STATUS_SUCCESS;
}

VOID OrchardBtStopReader(_In_ PDEVICE_CONTEXT Context)
{
    WdfTimerStop(Context->RetryTimer, TRUE);
    if (Context->HidTarget != NULL) {
        /* Cancels the pending read and waits for it; Running is already 0, so it is not sent again. */
        WdfIoTargetStop(Context->HidTarget, WdfIoTargetCancelSentIo);
    }
    InterlockedExchange(&Context->ReadPending, 0);
}

/* ---- HID minidriver requests in Bluetooth mode (called from Hid.c) ---- */

/* GET_FEATURE / GET_INPUT_REPORT: report ID in the input buffer, report into the output buffer. */
NTSTATUS OrchardBtGetReportRequest(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ BOOLEAN Feature)
{
    NTSTATUS status;
    PUCHAR id;
    PUCHAR buffer;
    size_t idSize;
    size_t size;
    ULONG got = 0;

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
    if (Feature && Context->GuardReportId != 0 && *id == Context->GuardReportId) {
        /* The driver's own vendor collection: answered here, never sent to the keyboard. */
        if (size < 2) {
            return STATUS_BUFFER_TOO_SMALL;
        }
        buffer[0] = *id;
        buffer[1] = 0;
        WdfRequestSetInformation(Request, 2);
        return STATUS_SUCCESS;
    }
    status = OrchardBtGetReport(Context, Feature ? IOCTL_HID_GET_FEATURE : IOCTL_HID_GET_INPUT_REPORT, *id, buffer,
                                (ULONG)size, &got);
    if (NT_SUCCESS(status)) {
        WdfRequestSetInformation(Request, got);
    }
    return status;
}

/* SET_FEATURE / SET_OUTPUT_REPORT / WRITE_REPORT: report (ID byte first) = input buffer. */
NTSTATUS OrchardBtSendReportRequest(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ ULONG Kind)
{
    NTSTATUS status;
    WDF_REQUEST_PARAMETERS params;
    PUCHAR buffer;
    size_t size;
    UCHAR id;
    ULONG_PTR returned = 0;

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
    if (Kind == ORCHARD_BT_SET_FEATURE && Context->GuardReportId != 0 && id == Context->GuardReportId) {
        WdfRequestSetInformation(Request, size);
        return STATUS_SUCCESS;
    }
    if (Kind == ORCHARD_BT_WRITE) {
        WDF_MEMORY_DESCRIPTOR memory;
        WDF_REQUEST_SEND_OPTIONS options;
        WDF_MEMORY_DESCRIPTOR_INIT_BUFFER(&memory, buffer, (ULONG)size);
        SetTimeout(&options);
        status = WdfIoTargetSendWriteSynchronously(Context->HidTarget, WDF_NO_HANDLE, &memory, NULL, &options, &returned);
    } else {
        status = SendIoctl(Context, Kind == ORCHARD_BT_SET_FEATURE ? IOCTL_HID_SET_FEATURE : IOCTL_HID_SET_OUTPUT_REPORT,
                           buffer, (ULONG)size, NULL, 0, &returned);
    }
    if (NT_SUCCESS(status)) {
        WdfRequestSetInformation(Request, size);
    }
    return status;
}

/* IOCTL_HID_GET_STRING / IOCTL_HID_GET_INDEXED_STRING: input = string id | (language << 16). */
NTSTATUS OrchardBtGetStringRequest(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ BOOLEAN Indexed)
{
    NTSTATUS status;
    PULONG input;
    size_t inputSize;
    PWCHAR output;
    size_t outputSize;
    ULONG code;
    ULONG index = 0;
    ULONG_PTR returned = 0;

    status = WdfRequestRetrieveInputBuffer(Request, sizeof(ULONG), (PVOID*)&input, &inputSize);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    if (Indexed) {
        code = IOCTL_HID_GET_INDEXED_STRING;
        index = *input & 0xFF;
    } else {
        switch (*input & 0xFFFF) {
        case HID_STRING_ID_IMANUFACTURER: code = IOCTL_HID_GET_MANUFACTURER_STRING; break;
        case HID_STRING_ID_IPRODUCT: code = IOCTL_HID_GET_PRODUCT_STRING; break;
        case HID_STRING_ID_ISERIALNUMBER: code = IOCTL_HID_GET_SERIALNUMBER_STRING; break;
        default: return STATUS_INVALID_PARAMETER;
        }
    }
    status = WdfRequestRetrieveOutputBuffer(Request, sizeof(WCHAR), (PVOID*)&output, &outputSize);
    if (!NT_SUCCESS(status)) {
        return status;
    }
    if (outputSize > 0xFFFF) {
        outputSize = 0xFFFF;
    }
    status = SendIoctl(Context, code, Indexed ? &index : NULL, Indexed ? sizeof(index) : 0, output, (ULONG)outputSize,
                       &returned);
    if (NT_SUCCESS(status)) {
        WdfRequestSetInformation(Request, min(returned, (ULONG_PTR)outputSize));
    }
    return status;
}
