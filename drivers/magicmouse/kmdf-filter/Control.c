/*
 * Control.c - the \\.\OrchardMagicMouse control device: a frame ring buffer and the IOCTLs
 * the Orchard app uses to read touch frames and switch multitouch on or off.
 *
 * A control device is used (not a device interface on the filter) because the filter sits
 * under hidclass: a create sent to the BTHENUM stack would reach hidclass first, not us.
 * Pattern: one control device for all filter instances, created on the first AddDevice and
 * deleted when the last filter goes away (as in the WDK "toaster" filter sample).
 *
 * SKELETON: never compiled (no WDK on the authoring PC), never run on hardware.
 *
 * SPDX-License-Identifier: MIT
 */
#include "Driver.h"

/* Admins and SYSTEM full access; interactive users read/write (Orchard runs unelevated). */
DECLARE_CONST_UNICODE_STRING(g_ControlSddl, L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;IU)");

typedef struct _ORCHARD_GLOBALS {
    WDFDEVICE      ControlDevice;
    WDFQUEUE       PendingReads;        /* manual queue of pended IOCTL_ORCHARD_MM_READ_FRAMES */
    WDFWAITLOCK    FiltersLock;
    WDFCOLLECTION  Filters;
    LONG           NextDeviceIndex;
    volatile LONG  Readers;             /* open handles on the control device */

    WDFSPINLOCK    RingLock;
    ULONG          RingHead;            /* index of the oldest frame */
    ULONG          RingCount;
    BOOLEAN        DroppedSinceLastRead;
    ORCHARD_MM_FRAME Ring[ORCHARD_MM_RING_FRAMES];
} ORCHARD_GLOBALS;

static ORCHARD_GLOBALS g_Orchard;

static EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL OrchardEvtControlIoctl;
static EVT_WDF_DEVICE_FILE_CREATE OrchardEvtFileCreate;
static EVT_WDF_FILE_CLOSE OrchardEvtFileClose;
static ULONG OrchardDrainRing(_Out_writes_bytes_(Capacity) PUCHAR Out, _In_ size_t Capacity);
static VOID OrchardCompletePendingReads(VOID);

BOOLEAN
OrchardHasReaders(VOID)
{
    return g_Orchard.Readers > 0;
}

NTSTATUS
OrchardControlDeviceAddFilter(_In_ WDFDRIVER Driver, _In_ WDFDEVICE Filter)
{
    NTSTATUS status;
    PWDFDEVICE_INIT init = NULL;
    WDF_OBJECT_ATTRIBUTES attributes;
    WDF_IO_QUEUE_CONFIG queueConfig;
    WDF_FILEOBJECT_CONFIG fileConfig;
    DECLARE_CONST_UNICODE_STRING(ntName, ORCHARD_MM_NT_DEVICE_NAME);
    DECLARE_CONST_UNICODE_STRING(dosName, ORCHARD_MM_DOS_DEVICE_NAME);

    PAGED_CODE();

    if (g_Orchard.FiltersLock == NULL) {
        WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
        attributes.ParentObject = Driver;
        status = WdfWaitLockCreate(&attributes, &g_Orchard.FiltersLock);
        if (!NT_SUCCESS(status)) return status;
        status = WdfCollectionCreate(&attributes, &g_Orchard.Filters);
        if (!NT_SUCCESS(status)) return status;
        status = WdfSpinLockCreate(&attributes, &g_Orchard.RingLock);
        if (!NT_SUCCESS(status)) return status;
    }

    WdfWaitLockAcquire(g_Orchard.FiltersLock, NULL);

    FilterGetContext(Filter)->DeviceIndex = (ULONG)InterlockedIncrement(&g_Orchard.NextDeviceIndex) - 1;
    status = WdfCollectionAdd(g_Orchard.Filters, Filter);
    if (!NT_SUCCESS(status) || g_Orchard.ControlDevice != NULL) {
        WdfWaitLockRelease(g_Orchard.FiltersLock);
        return status;
    }

    init = WdfControlDeviceInitAllocate(Driver, &g_ControlSddl);
    if (init == NULL) {
        status = STATUS_INSUFFICIENT_RESOURCES;
        goto Exit;
    }

    WdfDeviceInitSetExclusive(init, FALSE);
    status = WdfDeviceInitAssignName(init, &ntName);
    if (!NT_SUCCESS(status)) goto Exit;

    WDF_FILEOBJECT_CONFIG_INIT(&fileConfig, OrchardEvtFileCreate, OrchardEvtFileClose, WDF_NO_EVENT_CALLBACK);
    WdfDeviceInitSetFileObjectConfig(init, &fileConfig, WDF_NO_OBJECT_ATTRIBUTES);

    status = WdfDeviceCreate(&init, WDF_NO_OBJECT_ATTRIBUTES, &g_Orchard.ControlDevice);
    if (!NT_SUCCESS(status)) goto Exit;

    status = WdfDeviceCreateSymbolicLink(g_Orchard.ControlDevice, &dosName);
    if (!NT_SUCCESS(status)) goto Exit;

    WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&queueConfig, WdfIoQueueDispatchSequential);
    queueConfig.EvtIoDeviceControl = OrchardEvtControlIoctl;
    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ExecutionLevel = WdfExecutionLevelPassive;   /* the handler takes the wait lock */
    status = WdfIoQueueCreate(g_Orchard.ControlDevice, &queueConfig, &attributes, WDF_NO_HANDLE);
    if (!NT_SUCCESS(status)) goto Exit;

    WDF_IO_QUEUE_CONFIG_INIT(&queueConfig, WdfIoQueueDispatchManual);
    status = WdfIoQueueCreate(g_Orchard.ControlDevice, &queueConfig, WDF_NO_OBJECT_ATTRIBUTES, &g_Orchard.PendingReads);
    if (!NT_SUCCESS(status)) goto Exit;

    WdfControlFinishInitializing(g_Orchard.ControlDevice);

Exit:
    if (init != NULL) {
        WdfDeviceInitFree(init);
    }
    if (!NT_SUCCESS(status) && g_Orchard.ControlDevice != NULL) {
        WdfObjectDelete(g_Orchard.ControlDevice);
        g_Orchard.ControlDevice = NULL;
    }
    WdfWaitLockRelease(g_Orchard.FiltersLock);

    /* The mouse must keep working even if the control device could not be made. */
    return STATUS_SUCCESS;
}

VOID
OrchardControlDeviceRemoveFilter(_In_ WDFDEVICE Filter)
{
    ULONG i, count;

    if (g_Orchard.FiltersLock == NULL) {
        return;
    }

    WdfWaitLockAcquire(g_Orchard.FiltersLock, NULL);
    count = WdfCollectionGetCount(g_Orchard.Filters);
    for (i = 0; i < count; i++) {
        if (WdfCollectionGetItem(g_Orchard.Filters, i) == Filter) {
            WdfCollectionRemoveItem(g_Orchard.Filters, i);
            break;
        }
    }
    if (WdfCollectionGetCount(g_Orchard.Filters) == 0 && g_Orchard.ControlDevice != NULL) {
        WdfObjectDelete(g_Orchard.ControlDevice);
        g_Orchard.ControlDevice = NULL;
        g_Orchard.PendingReads = NULL;
    }
    WdfWaitLockRelease(g_Orchard.FiltersLock);
}

/* Called from the read completion routine at IRQL <= DISPATCH_LEVEL. */
VOID
OrchardPushFrame(_In_ PFILTER_CONTEXT Ctx, _In_reads_bytes_(Length) const UCHAR* Report, _In_ ULONG Length)
{
    PORCHARD_MM_FRAME frame;
    ULONG slot;

    if (Length > ORCHARD_MM_FRAME_DATA_CAPACITY) {
        Length = ORCHARD_MM_FRAME_DATA_CAPACITY;
    }

    WdfSpinLockAcquire(g_Orchard.RingLock);
    if (g_Orchard.RingCount == ORCHARD_MM_RING_FRAMES) {
        /* Full: drop the oldest frame; Orchard sees the flag on the next frame it reads. */
        g_Orchard.RingHead = (g_Orchard.RingHead + 1) % ORCHARD_MM_RING_FRAMES;
        g_Orchard.RingCount--;
        g_Orchard.DroppedSinceLastRead = TRUE;
    }
    slot = (g_Orchard.RingHead + g_Orchard.RingCount) % ORCHARD_MM_RING_FRAMES;
    frame = &g_Orchard.Ring[slot];
    RtlZeroMemory(frame, sizeof(*frame));
    frame->Size = sizeof(ORCHARD_MM_FRAME);
    frame->DeviceIndex = Ctx->DeviceIndex;
    frame->InterruptTime100ns = KeQueryInterruptTime();
    frame->ProductId = Ctx->ProductId;
    frame->Length = (USHORT)Length;
    frame->Flags = g_Orchard.DroppedSinceLastRead ? ORCHARD_MM_FRAME_FLAG_DROPPED_BEFORE : 0;
    g_Orchard.DroppedSinceLastRead = FALSE;
    RtlCopyMemory(frame->Data, Report, Length);
    g_Orchard.RingCount++;
    WdfSpinLockRelease(g_Orchard.RingLock);

    OrchardCompletePendingReads();
}

static ULONG
OrchardDrainRing(_Out_writes_bytes_(Capacity) PUCHAR Out, _In_ size_t Capacity)
{
    ULONG copied = 0;

    WdfSpinLockAcquire(g_Orchard.RingLock);
    while (g_Orchard.RingCount > 0 && (copied + 1) * sizeof(ORCHARD_MM_FRAME) <= Capacity) {
        RtlCopyMemory(Out + copied * sizeof(ORCHARD_MM_FRAME), &g_Orchard.Ring[g_Orchard.RingHead], sizeof(ORCHARD_MM_FRAME));
        g_Orchard.RingHead = (g_Orchard.RingHead + 1) % ORCHARD_MM_RING_FRAMES;
        g_Orchard.RingCount--;
        copied++;
    }
    WdfSpinLockRelease(g_Orchard.RingLock);
    return copied;
}

static VOID
OrchardCompletePendingReads(VOID)
{
    WDFQUEUE queue = g_Orchard.PendingReads;
    WDFREQUEST request;

    if (queue == NULL) {
        return;
    }

    while (g_Orchard.RingCount > 0 && NT_SUCCESS(WdfIoQueueRetrieveNextRequest(queue, &request))) {
        PUCHAR out;
        size_t capacity;
        NTSTATUS status = WdfRequestRetrieveOutputBuffer(request, sizeof(ORCHARD_MM_FRAME), (PVOID*)&out, &capacity);
        ULONG frames = NT_SUCCESS(status) ? OrchardDrainRing(out, capacity) : 0;
        WdfRequestCompleteWithInformation(request, status, frames * sizeof(ORCHARD_MM_FRAME));
    }
}

static VOID
OrchardEvtControlIoctl(_In_ WDFQUEUE Queue, _In_ WDFREQUEST Request, _In_ size_t OutputBufferLength,
                       _In_ size_t InputBufferLength, _In_ ULONG IoControlCode)
{
    NTSTATUS status = STATUS_INVALID_DEVICE_REQUEST;
    ULONG_PTR info = 0;

    UNREFERENCED_PARAMETER(Queue);
    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    switch (IoControlCode) {

    case IOCTL_ORCHARD_MM_GET_VERSION: {
        PULONG out;
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(ULONG), (PVOID*)&out, NULL);
        if (NT_SUCCESS(status)) {
            *out = ORCHARD_MM_PROTOCOL_VERSION;
            info = sizeof(ULONG);
        }
        break;
    }

    case IOCTL_ORCHARD_MM_READ_FRAMES: {
        PUCHAR out;
        size_t capacity;
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(ORCHARD_MM_FRAME), (PVOID*)&out, &capacity);
        if (NT_SUCCESS(status)) {
            ULONG frames = OrchardDrainRing(out, capacity);
            if (frames == 0) {
                /* Inverted call: park the request until a frame arrives. */
                status = WdfRequestForwardToIoQueue(Request, g_Orchard.PendingReads);
                if (NT_SUCCESS(status)) {
                    OrchardCompletePendingReads();   /* a frame may have raced in */
                    return;
                }
            } else {
                info = frames * sizeof(ORCHARD_MM_FRAME);
            }
        }
        break;
    }

    case IOCTL_ORCHARD_MM_SET_MULTITOUCH: {
        PORCHARD_MM_SET_MULTITOUCH in;
        status = WdfRequestRetrieveInputBuffer(Request, sizeof(*in), (PVOID*)&in, NULL);
        if (NT_SUCCESS(status)) {
            ULONG i, count;
            status = STATUS_NOT_FOUND;
            WdfWaitLockAcquire(g_Orchard.FiltersLock, NULL);
            count = WdfCollectionGetCount(g_Orchard.Filters);
            for (i = 0; i < count; i++) {
                PFILTER_CONTEXT ctx = FilterGetContext((WDFDEVICE)WdfCollectionGetItem(g_Orchard.Filters, i));
                if (in->DeviceIndex == ORCHARD_MM_ALL_DEVICES || in->DeviceIndex == ctx->DeviceIndex) {
                    WdfSpinLockAcquire(ctx->Lock);
                    ctx->MultitouchWanted = in->Enable ? TRUE : FALSE;
                    WdfSpinLockRelease(ctx->Lock);
                    status = OrchardSendMultitouchSwitch(ctx, in->Enable ? TRUE : FALSE);
                    if (status == STATUS_PENDING) status = STATUS_SUCCESS;
                }
            }
            WdfWaitLockRelease(g_Orchard.FiltersLock);
        }
        break;
    }

    case IOCTL_ORCHARD_MM_GET_DEVICES: {
        PUCHAR out;
        size_t capacity;
        status = WdfRequestRetrieveOutputBuffer(Request, sizeof(ULONG), (PVOID*)&out, &capacity);
        if (NT_SUCCESS(status)) {
            ULONG i, count, written = 0;
            PORCHARD_MM_DEVICE_INFO entries = (PORCHARD_MM_DEVICE_INFO)(out + sizeof(ULONG));
            WdfWaitLockAcquire(g_Orchard.FiltersLock, NULL);
            count = WdfCollectionGetCount(g_Orchard.Filters);
            for (i = 0; i < count && sizeof(ULONG) + (written + 1) * sizeof(ORCHARD_MM_DEVICE_INFO) <= capacity; i++) {
                PFILTER_CONTEXT ctx = FilterGetContext((WDFDEVICE)WdfCollectionGetItem(g_Orchard.Filters, i));
                USHORT flags = 0;
                WdfSpinLockAcquire(ctx->Lock);
                if (ctx->MultitouchSent)            flags |= ORCHARD_MM_DEVICE_FLAG_MULTITOUCH_SENT;
                if (ctx->ControlChannel != NULL)    flags |= ORCHARD_MM_DEVICE_FLAG_CONTROL_KNOWN;
                if (ctx->InterruptChannel != NULL)  flags |= ORCHARD_MM_DEVICE_FLAG_INTERRUPT_KNOWN;
                WdfSpinLockRelease(ctx->Lock);
                entries[written].DeviceIndex = ctx->DeviceIndex;
                entries[written].ProductId = ctx->ProductId;
                entries[written].Flags = flags;
                written++;
            }
            WdfWaitLockRelease(g_Orchard.FiltersLock);
            *(PULONG)out = written;
            info = sizeof(ULONG) + written * sizeof(ORCHARD_MM_DEVICE_INFO);
        }
        break;
    }

    default:
        break;
    }

    WdfRequestCompleteWithInformation(Request, status, info);
}

static VOID
OrchardEvtFileCreate(_In_ WDFDEVICE Device, _In_ WDFREQUEST Request, _In_ WDFFILEOBJECT FileObject)
{
    UNREFERENCED_PARAMETER(Device);
    UNREFERENCED_PARAMETER(FileObject);
    InterlockedIncrement(&g_Orchard.Readers);
    WdfRequestComplete(Request, STATUS_SUCCESS);
}

static VOID
OrchardEvtFileClose(_In_ WDFFILEOBJECT FileObject)
{
    UNREFERENCED_PARAMETER(FileObject);
    InterlockedDecrement(&g_Orchard.Readers);
    /* TODO: cancel this handle's pended reads (WdfIoQueueRetrieveRequestByFileObject). */
}
