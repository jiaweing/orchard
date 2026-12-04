/*
 * Driver.h - OrchardMagicMouse KMDF lower filter (skeleton).
 *
 * Where it sits (one instance per paired Magic Mouse 2 / USB-C Magic Mouse):
 *
 *      mouhid / mouclass              (in-box, uses the 8-byte mouse report as before)
 *      hidclass + HidBth  FDO         (in-box Bluetooth HID miniport)
 *            |  IOCTL_INTERNAL_BTH_SUBMIT_BRB (L2CAP traffic as BRBs)
 *      OrchardMagicMouse  filter DO   <-- this driver (LowerFilters on the BTHENUM devnode)
 *      BTHENUM PDO                    (in-box Bluetooth bus enumerator)
 *
 * Why it has to sit here and not above hidclass (see FINDINGS.md, question 2):
 *   1. The multitouch switch is feature report 0xF1, which is not in the mouse's HID
 *      descriptor, so hidclass rejects it. It has to go out as a raw HID SET_REPORT on the
 *      L2CAP control channel.
 *   2. HidBth sizes its interrupt-channel reads for the 8-byte mouse report. Multitouch
 *      reports are 14 + 8*N bytes, so the filter swaps in a bigger buffer, copies the full
 *      frame out for Orchard, and passes only the first 8 bytes up so the pointer keeps working.
 *
 * Status: SKELETON. Written from public documentation (WDK bthddi.h, KMDF docs) and the
 * report formats in Linux hid-magicmouse.c. It has never been compiled: the WDK is not
 * installed on the PC where it was written. It has not been run on hardware.
 *
 * SPDX-License-Identifier: MIT
 */
#pragma once

#include <ntddk.h>
#include <wdf.h>
#include <wdmsec.h>
#include <bthdef.h>
#include <bthguid.h>
#include <bthioctl.h>
#include <bthddi.h>

#include "Public.h"

#define ORCHARD_MM_POOL_TAG            'MMrO'
#define ORCHARD_MM_READ_BUFFER_SIZE    256    /* >= 1 (0xA1 header) + 134 (largest report) */
#define ORCHARD_MM_RING_FRAMES         256
#define ORCHARD_MM_ENABLE_DELAY_MS     500    /* Linux waits 500 ms before re-sending the switch */

/* Bluetooth HID Profile transaction bytes (first byte of every L2CAP HID payload). */
#define BTHID_HANDSHAKE                0x00   /* high nibble 0x0 */
#define BTHID_HID_CONTROL              0x10
#define BTHID_GET_REPORT               0x40
#define BTHID_SET_REPORT               0x50
#define BTHID_GET_PROTOCOL             0x60
#define BTHID_SET_PROTOCOL             0x70
#define BTHID_DATA                     0xA0
#define BTHID_REPORT_INPUT             0x01
#define BTHID_REPORT_OUTPUT            0x02
#define BTHID_REPORT_FEATURE           0x03
#define BTHID_DATA_INPUT               (BTHID_DATA | BTHID_REPORT_INPUT)       /* 0xA1 */
#define BTHID_DATA_OUTPUT              (BTHID_DATA | BTHID_REPORT_OUTPUT)      /* 0xA2 */
#define BTHID_SET_REPORT_FEATURE       (BTHID_SET_REPORT | BTHID_REPORT_FEATURE) /* 0x53 */

/* Magic Mouse report facts (Linux hid-magicmouse.c). */
#define MM2_REPORT_ID                  0x12
#define MM2_PLAIN_REPORT_SIZE          8      /* ID, buttons, X int16, Y int16, 2 padding */
#define MM2_TOUCH_HEADER_SIZE          14
#define MM_TOUCH_BLOCK_SIZE            8
#define MM1_REPORT_ID                  0x29   /* 2009 model: not handled by this skeleton yet */

#define APPLE_PID_MAGIC_MOUSE_1        0x030D
#define APPLE_PID_MAGIC_MOUSE_2        0x0269
#define APPLE_PID_MAGIC_MOUSE_USBC     0x0323

typedef struct _FILTER_CONTEXT {
    WDFDEVICE                    Device;
    ULONG                        DeviceIndex;
    USHORT                       ProductId;

    BTH_PROFILE_DRIVER_INTERFACE BthIf;          /* for BthAllocateBrb / BthFreeBrb */
    BOOLEAN                      BthIfValid;

    WDFSPINLOCK                  Lock;           /* guards the fields below */
    L2CAP_CHANNEL_HANDLE         ControlChannel; /* PSM 0x11, learned from traffic */
    L2CAP_CHANNEL_HANDLE         InterruptChannel; /* PSM 0x13, learned from traffic */
    BOOLEAN                      MultitouchWanted;
    BOOLEAN                      MultitouchSent;
    BOOLEAN                      EnableScheduled;

    WDFTIMER                     EnableTimer;
} FILTER_CONTEXT, *PFILTER_CONTEXT;
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(FILTER_CONTEXT, FilterGetContext)

/* Context on every request that reaches the filter's queue (hidbth's BRB requests). */
typedef struct _REQUEST_CONTEXT {
    BOOLEAN Swapped;
    PVOID   OriginalBuffer;
    PMDL    OriginalMdl;
    ULONG   OriginalSize;
    PUCHAR  BigBuffer;
} REQUEST_CONTEXT, *PREQUEST_CONTEXT;
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(REQUEST_CONTEXT, RequestGetContext)

/* Context on the requests the filter creates itself to send the mode switch. */
typedef struct _SEND_CONTEXT {
    struct _BRB_L2CA_ACL_TRANSFER* Brb;
    UCHAR                          Payload[8];
} SEND_CONTEXT, *PSEND_CONTEXT;
WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(SEND_CONTEXT, SendGetContext)

/* Driver.c */
DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD OrchardEvtDeviceAdd;
EVT_WDF_DEVICE_PREPARE_HARDWARE OrchardEvtPrepareHardware;
EVT_WDF_DEVICE_D0_ENTRY OrchardEvtD0Entry;
EVT_WDF_OBJECT_CONTEXT_CLEANUP OrchardEvtFilterCleanup;

/* Bth.c */
EVT_WDF_IO_QUEUE_IO_INTERNAL_DEVICE_CONTROL OrchardEvtIoInternalDeviceControl;
EVT_WDF_TIMER OrchardEvtEnableTimer;
NTSTATUS OrchardSendMultitouchSwitch(_In_ PFILTER_CONTEXT Ctx, _In_ BOOLEAN Enable);
VOID OrchardResetChannels(_In_ PFILTER_CONTEXT Ctx);

/* Control.c */
NTSTATUS OrchardControlDeviceAddFilter(_In_ WDFDRIVER Driver, _In_ WDFDEVICE Filter);
VOID OrchardControlDeviceRemoveFilter(_In_ WDFDEVICE Filter);
VOID OrchardPushFrame(_In_ PFILTER_CONTEXT Ctx, _In_reads_bytes_(Length) const UCHAR* Report, _In_ ULONG Length);
BOOLEAN OrchardHasReaders(VOID);
