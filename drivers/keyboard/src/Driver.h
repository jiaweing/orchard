/*
 * Orchard keyboard driver (UMDF 2 HID minidriver for Apple Magic Keyboards over USB).
 *
 * Stack on USB\VID_05AC&PID_0320&MI_01 (also PID 0321 and 0322, the Touch ID models), top to bottom:
 *   kbdhid / HID clients -> HIDClass + mshidumdf (Microsoft) -> WUDFRd + OrchardKeyboard.dll (this driver)
 *   -> usbccgp (Microsoft). The driver replaces hidusb: it reads the keyboard's interrupt endpoint,
 *   rewrites the Fn/globe bit with FnRemap.c and hands every report to HIDClass. The report
 *   descriptor is the keyboard's own, unchanged. FnRemap.c's key-state guard makes sure a lost report
 *   can never leave the added Left Ctrl held: GET_REPORT polls while globe is held, an all-keys-up
 *   report on stop, removal and reader failure, and a resend when FnMapping changes.
 *
 * Driver 1.5.0.0 adds a Bluetooth mode on the keyboard's own HID collection (see BtHid.h and
 * Bluetooth.c). The hardware ID picks the mode at start; the USB path above is unchanged.
 *
 * Driver 1.6.0.0: on both paths the lock key (Consumer 0x019E, in the same report as Fn) becomes forward
 * Delete (keyboard usage 0x4C) unless LockMapping=None; its consumer bit never reaches kbdhid.
 *
 * Driver 1.7.0.0: on both paths ModifierLayout (SwapCommandOption | SwapCommandControl) swaps the modifier
 * bits of the same report, so Windows gets real presses of the swapped keys (see FnRemap.h).
 *
 * Copyright (c) Orchard contributors. MIT licence (see LICENSE at the repository root).
 * Structure follows Microsoft's MIT-licensed Windows-driver-samples (hid/vhidmini2 UMDF 2 IOCTL
 * handling, usb/umdf2_fx2 continuous reader).
 */
#pragma once

#define WIN32_NO_STATUS
#include <windows.h>
#undef WIN32_NO_STATUS
#include <ntstatus.h>
#include <winioctl.h>
#include <strsafe.h>

#include <wudfwdm.h>
#include <usbdi.h>
#include <wdf.h>
#include <wdfusb.h>
#include <hidport.h>
#include <devpropdef.h>

#include "FnRemap.h"
#include "BtHid.h"

/* Registry: HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardKeyboard\Parameters */
#define ORCHARD_PARAMETERS_KEY L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\WUDF\\Services\\OrchardKeyboard\\Parameters"
#define ORCHARD_MAPPING_VALUE L"FnMapping"
#define ORCHARD_LOCK_VALUE L"LockMapping" /* 1.6.0.0: REG_SZ "Delete" (default) | "None", or DWORD 0 | 1 */
/* 1.7.0.0: REG_SZ "Native" (default) | "SwapCommandOption" | "SwapCommandControl", or DWORD 0 | 2 | 1 */
#define ORCHARD_MODIFIER_VALUE L"ModifierLayout"
/* 1.7.0.0: while the Parameters key is missing or cannot be watched, look for it again this often. */
#define ORCHARD_SETTINGS_RETRY_MS 2000
#define ORCHARD_TRACE_VALUE L"DiagTrace"   /* DWORD 1: keep the opt-in report trace (see FnRemap.h) */

#define ORCHARD_MAX_REPORT_DESCRIPTOR 4096
#define ORCHARD_USB_TIMEOUT_SEC 2

/* Kinds of report sent down in Bluetooth mode (OrchardBtSendReportRequest). */
#define ORCHARD_BT_SET_FEATURE 1
#define ORCHARD_BT_SET_OUTPUT 2
#define ORCHARD_BT_WRITE 3

typedef struct _DEVICE_CONTEXT {
    WDFDEVICE       Device;
    ORCHARD_TRANSPORT Transport;      /* from the hardware ID at PrepareHardware */
    WDFUSBDEVICE    UsbDevice;
    WDFUSBINTERFACE UsbInterface;
    WDFUSBPIPE      InterruptInPipe;
    WDFUSBPIPE      InterruptOutPipe; /* optional; output reports go by SET_REPORT when absent */
    UCHAR           InterfaceNumber;
    UCHAR           StringIndex[3];   /* iManufacturer, iProduct, iSerialNumber */

    WDFQUEUE        ReadQueue;        /* manual queue of IOCTL_HID_READ_REPORT */
    WDFSPINLOCK     Lock;             /* protects Ring and the ReadQueue hand-off */

    HID_DEVICE_ATTRIBUTES Attributes;
    HID_DESCRIPTOR  HidDescriptor;
    UCHAR           ReportDescriptor[ORCHARD_MAX_REPORT_DESCRIPTOR];
    USHORT          ReportDescriptorLength;

    FNREMAP_LAYOUT  Layout;
    volatile LONG   Mode;             /* FNREMAP_MODE, updated when the registry value changes */
    FNREMAP_RING    Ring;             /* reports waiting for a read; wiped on stop */
    FNREMAP_GUARD   Guard;            /* last keyboard report, polls, keys-up (under Lock) */

    WDFTIMER        PollTimer;        /* GET_REPORT while globe is held (see FnRemap.h, key-state guard) */
    WDFTIMER        StatsTimer;       /* writes OrchardGuardStats when the counters change */
    volatile LONG   Running;          /* 1 between D0Entry and D0Exit: polls allowed */
    volatile LONG   ReaderFailures;   /* times the interrupt reader failed and was restarted */
    volatile LONG   LastReaderStatus; /* NTSTATUS of the last failure */
    volatile LONG   LastUsbdStatus;   /* USBD_STATUS of the last failure */
    WCHAR           StatsWritten[256];

    volatile LONG   TraceEnabled;     /* DiagTrace=1: record report IDs, lengths and the Fn bit only */
    FNREMAP_TRACE   Trace;            /* under Lock */
    uint32_t        TraceWritten;     /* Trace.Total when OrchardTrace was last written */
    ULONGLONG       StartTick;

    HKEY            ParametersKey;
    HANDLE          ParametersEvent;
    PTP_WAIT        ParametersWait;
    PTP_TIMER       ParametersRetry;  /* 1.7.0.0: looks for the key again while it is missing or not watched */
    volatile LONG   WatchStopping;

    /* Bluetooth mode only */
    WDFIOTARGET     HidTarget;        /* the keyboard collection below, opened with a file object */
    WDFREQUEST      ReadRequest;      /* the one read kept pending on it */
    WDFMEMORY       ReadMemory;
    ULONG           ReadLength;       /* one keyboard report */
    WDFTIMER        RetryTimer;       /* re-sends the read after a failure */
    volatile LONG   ReadPending;
    volatile LONG   ConsecutiveReadFailures;
    NTSTATUS        LastOpenStatus;
    UCHAR           GuardReportId;    /* feature report of the driver's own vendor collection */
    const char*     DescriptorSource; /* "sdp", "builtin" */
} DEVICE_CONTEXT, *PDEVICE_CONTEXT;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DEVICE_CONTEXT, GetDeviceContext);

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD OrchardEvtDeviceAdd;
EVT_WDF_DEVICE_PREPARE_HARDWARE OrchardEvtPrepareHardware;
EVT_WDF_DEVICE_RELEASE_HARDWARE OrchardEvtReleaseHardware;
EVT_WDF_DEVICE_D0_ENTRY OrchardEvtD0Entry;
EVT_WDF_DEVICE_D0_EXIT OrchardEvtD0Exit;
EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL OrchardEvtIoDeviceControl;
EVT_WDF_USB_READER_COMPLETION_ROUTINE OrchardEvtInterruptReadComplete;
EVT_WDF_USB_READERS_FAILED OrchardEvtInterruptReadersFailed;
EVT_WDF_DEVICE_QUERY_REMOVE OrchardEvtQueryRemove;
EVT_WDF_DEVICE_QUERY_STOP OrchardEvtQueryStop;
EVT_WDF_DEVICE_SURPRISE_REMOVAL OrchardEvtSurpriseRemoval;
EVT_WDF_TIMER OrchardEvtPollTimer;
EVT_WDF_TIMER OrchardEvtStatsTimer;
EVT_WDF_TIMER OrchardEvtRetryTimer;

/* Usb.c */
NTSTATUS OrchardUsbStart(_In_ PDEVICE_CONTEXT Context);
/* One input report from the keyboard (either transport): rewrite, remember, queue, deliver, poll. */
VOID OrchardProcessInputReport(_In_ PDEVICE_CONTEXT Context, _In_reads_bytes_(Length) const UCHAR* Data,
                               _In_ size_t Length);
VOID OrchardSendKeysUp(_In_ PDEVICE_CONTEXT Context, _In_ BOOLEAN Force);
VOID OrchardResendForMode(_In_ PDEVICE_CONTEXT Context);
/* Records one trace event when DiagTrace is on. Call under Lock. */
VOID OrchardTraceLocked(_In_ PDEVICE_CONTEXT Context, _In_ FNREMAP_TRACE_SOURCE Source, _In_ uint8_t ReportId,
                        _In_ size_t Length, _In_ int FnIn, _In_ int FnOut, _In_ FNREMAP_MODE Mode);
NTSTATUS OrchardUsbControlIn(_In_ PDEVICE_CONTEXT Context, _In_ BOOLEAN ClassRequest, _In_ UCHAR Request,
                             _In_ USHORT Value, _Out_writes_bytes_(Length) PVOID Buffer, _In_ ULONG Length,
                             _Out_ PULONG Transferred);
NTSTATUS OrchardUsbControlOut(_In_ PDEVICE_CONTEXT Context, _In_ UCHAR Request, _In_ USHORT Value,
                              _In_reads_bytes_(Length) PVOID Buffer, _In_ ULONG Length);

/* Bluetooth.c */
ORCHARD_TRANSPORT OrchardDetectTransport(_In_ PDEVICE_CONTEXT Context);
NTSTATUS OrchardBtStart(_In_ PDEVICE_CONTEXT Context);
VOID OrchardBtClose(_In_ PDEVICE_CONTEXT Context);
NTSTATUS OrchardBtStartReader(_In_ PDEVICE_CONTEXT Context);
VOID OrchardBtStopReader(_In_ PDEVICE_CONTEXT Context);
NTSTATUS OrchardBtGetReport(_In_ PDEVICE_CONTEXT Context, _In_ ULONG Code, _In_ UCHAR ReportId,
                            _Out_writes_bytes_(Length) PUCHAR Buffer, _In_ ULONG Length, _Out_ PULONG Transferred);
NTSTATUS OrchardBtGetReportRequest(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ BOOLEAN Feature);
NTSTATUS OrchardBtSendReportRequest(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ ULONG Kind);
NTSTATUS OrchardBtGetStringRequest(_In_ PDEVICE_CONTEXT Context, _In_ WDFREQUEST Request, _In_ BOOLEAN Indexed);

/* Hid.c */
VOID OrchardDeliverReports(_In_ PDEVICE_CONTEXT Context);

/* Settings.c */
VOID OrchardSettingsStart(_In_ PDEVICE_CONTEXT Context);
VOID OrchardSettingsStop(_In_ PDEVICE_CONTEXT Context);
VOID OrchardWriteDiagnostics(_In_ PDEVICE_CONTEXT Context);
VOID OrchardWriteGuardStats(_In_ PDEVICE_CONTEXT Context);
VOID OrchardWriteTrace(_In_ PDEVICE_CONTEXT Context);
