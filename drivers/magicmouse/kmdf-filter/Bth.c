/*
 * Bth.c - BRB interception, channel learning, read-buffer swap and the multitouch switch.
 * SKELETON: never compiled (no WDK on the authoring PC), never run on hardware.
 * Lines marked HW-CHECK need confirming with a real mouse and a kernel debugger.
 *
 * SPDX-License-Identifier: MIT
 */
#include "Driver.h"

static EVT_WDF_REQUEST_COMPLETION_ROUTINE OrchardChannelOpenComplete;
static EVT_WDF_REQUEST_COMPLETION_ROUTINE OrchardAclReadComplete;
static EVT_WDF_REQUEST_COMPLETION_ROUTINE OrchardSwitchComplete;

static VOID OrchardForward(_In_ WDFREQUEST Request, _In_ WDFIOTARGET Target);
static VOID OrchardLearnChannel(_In_ PFILTER_CONTEXT Ctx, _In_ L2CAP_CHANNEL_HANDLE Channel, _In_ UCHAR FirstByte, _In_ BOOLEAN Outgoing);
static VOID OrchardMaybeScheduleEnable(_In_ PFILTER_CONTEXT Ctx);

VOID
OrchardEvtIoInternalDeviceControl(_In_ WDFQUEUE Queue, _In_ WDFREQUEST Request,
                                  _In_ size_t OutputBufferLength, _In_ size_t InputBufferLength,
                                  _In_ ULONG IoControlCode)
{
    WDFDEVICE device = WdfIoQueueGetDevice(Queue);
    PFILTER_CONTEXT ctx = FilterGetContext(device);
    WDFIOTARGET target = WdfDeviceGetIoTarget(device);
    WDF_REQUEST_PARAMETERS params;
    PBRB_HEADER brb;

    UNREFERENCED_PARAMETER(OutputBufferLength);
    UNREFERENCED_PARAMETER(InputBufferLength);

    if (IoControlCode != IOCTL_INTERNAL_BTH_SUBMIT_BRB) {
        OrchardForward(Request, target);
        return;
    }

    WDF_REQUEST_PARAMETERS_INIT(&params);
    WdfRequestGetParameters(Request, &params);
    brb = (PBRB_HEADER)params.Parameters.Others.Arg1;
    if (brb == NULL) {
        OrchardForward(Request, target);
        return;
    }

    switch (brb->Type) {

    case BRB_L2CA_OPEN_CHANNEL:
    case BRB_L2CA_OPEN_CHANNEL_RESPONSE:
        /* A (re)connection. Old handles are no longer valid. */
        OrchardResetChannels(ctx);
        WdfRequestFormatRequestUsingCurrentType(Request);
        WdfRequestSetCompletionRoutine(Request, OrchardChannelOpenComplete, ctx);
        if (!WdfRequestSend(Request, target, WDF_NO_SEND_OPTIONS)) {
            WdfRequestComplete(Request, WdfRequestGetStatus(Request));
        }
        return;

    case BRB_L2CA_CLOSE_CHANNEL:
        OrchardResetChannels(ctx);
        break;

    case BRB_L2CA_ACL_TRANSFER: {
        struct _BRB_L2CA_ACL_TRANSFER* acl = (struct _BRB_L2CA_ACL_TRANSFER*)brb;

        if ((acl->TransferFlags & ACL_TRANSFER_DIRECTION_IN) == 0) {
            /* Outgoing: learn the control channel from hidbth's own GET/SET_REPORT traffic. */
            if (acl->Buffer != NULL && acl->BufferSize > 0) {
                OrchardLearnChannel(ctx, acl->ChannelHandle, *(PUCHAR)acl->Buffer, TRUE);
            }
            break;
        }

        /*
         * Incoming read. If it is small (HidBth sizes it for the 8-byte report), swap in a
         * buffer that can hold a full multitouch report. Reads on the control channel are
         * left alone once that channel is known.
         */
        if (acl->BufferSize < ORCHARD_MM_READ_BUFFER_SIZE && acl->ChannelHandle != ctx->ControlChannel) {
            PREQUEST_CONTEXT rc = RequestGetContext(Request);
            PUCHAR big = (PUCHAR)ExAllocatePool2(POOL_FLAG_NON_PAGED, ORCHARD_MM_READ_BUFFER_SIZE, ORCHARD_MM_POOL_TAG);
            if (big != NULL) {
                rc->Swapped = TRUE;
                rc->OriginalBuffer = acl->Buffer;
                rc->OriginalMdl = acl->BufferMDL;
                rc->OriginalSize = acl->BufferSize;
                rc->BigBuffer = big;

                acl->Buffer = big;
                acl->BufferMDL = NULL;
                acl->BufferSize = ORCHARD_MM_READ_BUFFER_SIZE;
                acl->TransferFlags |= ACL_SHORT_TRANSFER_OK;
            }
        }

        WdfRequestFormatRequestUsingCurrentType(Request);
        WdfRequestSetCompletionRoutine(Request, OrchardAclReadComplete, ctx);
        if (!WdfRequestSend(Request, target, WDF_NO_SEND_OPTIONS)) {
            /* Undo the swap before failing the request back to hidbth. */
            PREQUEST_CONTEXT rc = RequestGetContext(Request);
            if (rc->Swapped) {
                acl->Buffer = rc->OriginalBuffer;
                acl->BufferMDL = rc->OriginalMdl;
                acl->BufferSize = rc->OriginalSize;
                ExFreePoolWithTag(rc->BigBuffer, ORCHARD_MM_POOL_TAG);
                rc->Swapped = FALSE;
            }
            WdfRequestComplete(Request, WdfRequestGetStatus(Request));
        }
        return;
    }

    default:
        break;
    }

    OrchardForward(Request, target);
}

static VOID
OrchardForward(_In_ WDFREQUEST Request, _In_ WDFIOTARGET Target)
{
    WDF_REQUEST_SEND_OPTIONS options;

    WDF_REQUEST_SEND_OPTIONS_INIT(&options, WDF_REQUEST_SEND_OPTION_SEND_AND_FORGET);
    if (!WdfRequestSend(Request, Target, &options)) {
        WdfRequestComplete(Request, WdfRequestGetStatus(Request));
    }
}

static VOID
OrchardChannelOpenComplete(_In_ WDFREQUEST Request, _In_ WDFIOTARGET Target,
                           _In_ PWDF_REQUEST_COMPLETION_PARAMS Params, _In_ WDFCONTEXT Context)
{
    PFILTER_CONTEXT ctx = (PFILTER_CONTEXT)Context;
    WDF_REQUEST_PARAMETERS rp;
    struct _BRB_L2CA_OPEN_CHANNEL* open;

    UNREFERENCED_PARAMETER(Target);

    WDF_REQUEST_PARAMETERS_INIT(&rp);
    WdfRequestGetParameters(Request, &rp);
    open = (struct _BRB_L2CA_OPEN_CHANNEL*)rp.Parameters.Others.Arg1;

    if (NT_SUCCESS(Params->IoStatus.Status) && open != NULL &&
        open->Hdr.Type == BRB_L2CA_OPEN_CHANNEL) {
        /*
         * Host-initiated open: the PSM is known. For a device-initiated reconnect
         * (BRB_L2CA_OPEN_CHANNEL_RESPONSE) the PSM shares a union with Response, so it is
         * not available here; those channels are classified from traffic instead.
         */
        WdfSpinLockAcquire(ctx->Lock);
        if (open->Psm == 0x11) ctx->ControlChannel = open->ChannelHandle;
        if (open->Psm == 0x13) ctx->InterruptChannel = open->ChannelHandle;
        WdfSpinLockRelease(ctx->Lock);
        OrchardMaybeScheduleEnable(ctx);
    }

    WdfRequestComplete(Request, Params->IoStatus.Status);
}

static VOID
OrchardAclReadComplete(_In_ WDFREQUEST Request, _In_ WDFIOTARGET Target,
                       _In_ PWDF_REQUEST_COMPLETION_PARAMS Params, _In_ WDFCONTEXT Context)
{
    PFILTER_CONTEXT ctx = (PFILTER_CONTEXT)Context;
    PREQUEST_CONTEXT rc = RequestGetContext(Request);
    NTSTATUS status = Params->IoStatus.Status;
    WDF_REQUEST_PARAMETERS rp;
    struct _BRB_L2CA_ACL_TRANSFER* acl;
    ULONG received;
    PUCHAR data;

    UNREFERENCED_PARAMETER(Target);

    WDF_REQUEST_PARAMETERS_INIT(&rp);
    WdfRequestGetParameters(Request, &rp);
    acl = (struct _BRB_L2CA_ACL_TRANSFER*)rp.Parameters.Others.Arg1;

    if (!rc->Swapped) {
        /* Not swapped (control channel or already large): just learn from it. */
        if (NT_SUCCESS(status) && acl->Buffer != NULL && acl->BufferSize > acl->RemainingBufferSize) {
            OrchardLearnChannel(ctx, acl->ChannelHandle, *(PUCHAR)acl->Buffer, FALSE);
        }
        WdfRequestComplete(Request, status);
        return;
    }

    data = rc->BigBuffer;
    received = NT_SUCCESS(status) ? (acl->BufferSize - acl->RemainingBufferSize) : 0;   /* HW-CHECK */

    if (received > 0) {
        OrchardLearnChannel(ctx, acl->ChannelHandle, data[0], FALSE);
    }

    {
        ULONG copy = received;
        PUCHAR dest;

        /*
         * A multitouch report: A1 12 <13 header bytes> <8*N touch bytes>.
         * Hand the whole report (without A1) to Orchard, and pass only the plain
         * 8-byte mouse report up so hidbth/mouhid keep moving the pointer.
         */
        if (received > 1 + MM2_PLAIN_REPORT_SIZE &&
            data[0] == BTHID_DATA_INPUT && data[1] == MM2_REPORT_ID) {
            if (OrchardHasReaders()) {
                OrchardPushFrame(ctx, data + 1, received - 1);
            }
            copy = 1 + MM2_PLAIN_REPORT_SIZE;
        }

        if (copy > rc->OriginalSize) {
            copy = rc->OriginalSize;      /* same truncation hidbth would have seen */
        }

        /* Restore hidbth's buffer description before completing upwards. */
        acl->Buffer = rc->OriginalBuffer;
        acl->BufferMDL = rc->OriginalMdl;
        acl->BufferSize = rc->OriginalSize;

        dest = (PUCHAR)rc->OriginalBuffer;
        if (dest == NULL && rc->OriginalMdl != NULL) {
            dest = (PUCHAR)MmGetSystemAddressForMdlSafe(rc->OriginalMdl, NormalPagePriority | MdlMappingNoExecute);
        }

        if (dest != NULL && copy > 0) {
            RtlCopyMemory(dest, data, copy);
            acl->RemainingBufferSize = rc->OriginalSize - copy;
        } else {
            acl->RemainingBufferSize = rc->OriginalSize;
            if (dest == NULL && NT_SUCCESS(status)) {
                status = STATUS_INSUFFICIENT_RESOURCES;
            }
        }
    }

    ExFreePoolWithTag(rc->BigBuffer, ORCHARD_MM_POOL_TAG);
    rc->BigBuffer = NULL;
    rc->Swapped = FALSE;

    WdfRequestComplete(Request, status);
}

/*
 * Classifies a channel from the first byte of an L2CAP HID payload.
 *   Outgoing GET/SET_REPORT, GET/SET_PROTOCOL, HID_CONTROL -> control channel (PSM 0x11)
 *   Outgoing DATA|Output (0xA2)                             -> interrupt channel (PSM 0x13)
 *   Incoming DATA|Input (0xA1)                              -> interrupt channel
 *   Incoming HANDSHAKE (0x0X) or DATA|Feature (0xA3)        -> control channel
 */
static VOID
OrchardLearnChannel(_In_ PFILTER_CONTEXT Ctx, _In_ L2CAP_CHANNEL_HANDLE Channel, _In_ UCHAR FirstByte, _In_ BOOLEAN Outgoing)
{
    UCHAR type = FirstByte & 0xF0;
    BOOLEAN changed = FALSE;

    WdfSpinLockAcquire(Ctx->Lock);
    if (Outgoing) {
        if (type == BTHID_GET_REPORT || type == BTHID_SET_REPORT || type == BTHID_GET_PROTOCOL ||
            type == BTHID_SET_PROTOCOL || type == BTHID_HID_CONTROL) {
            changed = (Ctx->ControlChannel != Channel);
            Ctx->ControlChannel = Channel;
        } else if (FirstByte == BTHID_DATA_OUTPUT) {
            changed = (Ctx->InterruptChannel != Channel);
            Ctx->InterruptChannel = Channel;
        }
    } else {
        if (FirstByte == BTHID_DATA_INPUT) {
            changed = (Ctx->InterruptChannel != Channel);
            Ctx->InterruptChannel = Channel;
        } else if (type == BTHID_HANDSHAKE || FirstByte == (BTHID_DATA | BTHID_REPORT_FEATURE)) {
            changed = (Ctx->ControlChannel != Channel);
            Ctx->ControlChannel = Channel;
        }
    }
    WdfSpinLockRelease(Ctx->Lock);

    if (changed) {
        OrchardMaybeScheduleEnable(Ctx);
    }
}

static VOID
OrchardMaybeScheduleEnable(_In_ PFILTER_CONTEXT Ctx)
{
    BOOLEAN schedule = FALSE;

    WdfSpinLockAcquire(Ctx->Lock);
    if (Ctx->MultitouchWanted && !Ctx->MultitouchSent && !Ctx->EnableScheduled &&
        Ctx->ControlChannel != NULL && Ctx->InterruptChannel != NULL) {
        Ctx->EnableScheduled = TRUE;
        schedule = TRUE;
    }
    WdfSpinLockRelease(Ctx->Lock);

    /*
     * HW-CHECK: one third-party project reports that on the USB-C mouse hidbth's control
     * channel never carries traffic on its own, so the control handle is never learned.
     * Remedy to test: have Orchard open the mouse collection with zero access and call
     * HidD_GetFeature for report 0x55 (declared in the descriptor) to make hidbth send a
     * GET_REPORT, which OrchardLearnChannel then sees.
     */
    if (schedule) {
        WdfTimerStart(Ctx->EnableTimer, WDF_REL_TIMEOUT_IN_MS(ORCHARD_MM_ENABLE_DELAY_MS));
    }
}

VOID
OrchardEvtEnableTimer(_In_ WDFTIMER Timer)
{
    PFILTER_CONTEXT ctx = FilterGetContext((WDFDEVICE)WdfTimerGetParentObject(Timer));
    BOOLEAN wanted;

    WdfSpinLockAcquire(ctx->Lock);
    ctx->EnableScheduled = FALSE;
    wanted = ctx->MultitouchWanted;
    WdfSpinLockRelease(ctx->Lock);

    if (wanted) {
        (VOID)OrchardSendMultitouchSwitch(ctx, TRUE);
    }
}

VOID
OrchardResetChannels(_In_ PFILTER_CONTEXT Ctx)
{
    WdfSpinLockAcquire(Ctx->Lock);
    Ctx->ControlChannel = NULL;
    Ctx->InterruptChannel = NULL;
    Ctx->MultitouchSent = FALSE;
    WdfSpinLockRelease(Ctx->Lock);
}

/*
 * Sends SET_REPORT(Feature) F1 02 01 (enable) or F1 02 00 (disable, unverified) on the HID
 * control channel. Bytes from Linux hid-magicmouse.c magicmouse_enable_multitouch().
 * Callable at IRQL <= DISPATCH_LEVEL.
 */
NTSTATUS
OrchardSendMultitouchSwitch(_In_ PFILTER_CONTEXT Ctx, _In_ BOOLEAN Enable)
{
    NTSTATUS status;
    WDFIOTARGET target = WdfDeviceGetIoTarget(Ctx->Device);
    WDF_OBJECT_ATTRIBUTES attributes;
    WDFREQUEST request = NULL;
    WDFMEMORY brbMemory = NULL;
    PSEND_CONTEXT sc;
    L2CAP_CHANNEL_HANDLE control;

    if (!Ctx->BthIfValid) {
        return STATUS_DEVICE_NOT_READY;
    }

    WdfSpinLockAcquire(Ctx->Lock);
    control = Ctx->ControlChannel;
    WdfSpinLockRelease(Ctx->Lock);
    if (control == NULL) {
        return STATUS_DEVICE_NOT_READY;
    }

    WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attributes, SEND_CONTEXT);
    attributes.ParentObject = Ctx->Device;
    status = WdfRequestCreate(&attributes, target, &request);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    sc = SendGetContext(request);
    sc->Brb = (struct _BRB_L2CA_ACL_TRANSFER*)Ctx->BthIf.BthAllocateBrb(BRB_L2CA_ACL_TRANSFER, ORCHARD_MM_POOL_TAG);
    if (sc->Brb == NULL) {
        WdfObjectDelete(request);
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    /* MM2 / USB-C. (The 2009 mouse would use D7 01; not wired up in this skeleton.) */
    sc->Payload[0] = BTHID_SET_REPORT_FEATURE;   /* 0x53 */
    sc->Payload[1] = 0xF1;
    sc->Payload[2] = 0x02;
    sc->Payload[3] = Enable ? 0x01 : 0x00;

    sc->Brb->ChannelHandle = control;
    sc->Brb->TransferFlags = 0;                  /* ACL_TRANSFER_DIRECTION_OUT */
    sc->Brb->Buffer = sc->Payload;
    sc->Brb->BufferMDL = NULL;
    sc->Brb->BufferSize = 4;

    WDF_OBJECT_ATTRIBUTES_INIT(&attributes);
    attributes.ParentObject = request;
    status = WdfMemoryCreatePreallocated(&attributes, sc->Brb, sizeof(*sc->Brb), &brbMemory);
    if (NT_SUCCESS(status)) {
        status = WdfIoTargetFormatRequestForInternalIoctlOthers(target, request, IOCTL_INTERNAL_BTH_SUBMIT_BRB,
                                                                brbMemory, NULL, NULL, NULL, NULL, NULL);
    }
    if (!NT_SUCCESS(status)) {
        Ctx->BthIf.BthFreeBrb((PBRB)sc->Brb);
        WdfObjectDelete(request);
        return status;
    }

    WdfRequestSetCompletionRoutine(request, OrchardSwitchComplete, Ctx);
    if (!WdfRequestSend(request, target, WDF_NO_SEND_OPTIONS)) {
        status = WdfRequestGetStatus(request);
        Ctx->BthIf.BthFreeBrb((PBRB)sc->Brb);
        WdfObjectDelete(request);
        return status;
    }

    WdfSpinLockAcquire(Ctx->Lock);
    Ctx->MultitouchSent = Enable;
    WdfSpinLockRelease(Ctx->Lock);
    return STATUS_PENDING;
}

static VOID
OrchardSwitchComplete(_In_ WDFREQUEST Request, _In_ WDFIOTARGET Target,
                      _In_ PWDF_REQUEST_COMPLETION_PARAMS Params, _In_ WDFCONTEXT Context)
{
    PFILTER_CONTEXT ctx = (PFILTER_CONTEXT)Context;
    PSEND_CONTEXT sc = SendGetContext(Request);

    UNREFERENCED_PARAMETER(Target);

    /*
     * HW-CHECK: the mouse answers with a HANDSHAKE on the control channel. That reply lands
     * in whatever read hidbth has pending there. Linux notes some mice answer "invalid report
     * ID" even though the switch worked, so a failure handshake is not treated as fatal.
     * If hidbth misbehaves on the unexpected handshake, swallow it in OrchardAclReadComplete
     * (re-issue the read) while a switch is in flight.
     */
    if (!NT_SUCCESS(Params->IoStatus.Status)) {
        WdfSpinLockAcquire(ctx->Lock);
        ctx->MultitouchSent = FALSE;
        WdfSpinLockRelease(ctx->Lock);
    }

    ctx->BthIf.BthFreeBrb((PBRB)sc->Brb);
    WdfObjectDelete(Request);
}
