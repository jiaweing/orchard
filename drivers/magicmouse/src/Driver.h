/*
 * Orchard Magic Mouse driver (UMDF 2 HID minidriver for the Apple Magic Mouse over USB).
 *
 * Stack on the mouse's USB interface (USB\VID_05AC&PID_0269&MI_xx or PID_0323), top to bottom:
 *   mouhid / mouclass -> HIDClass + mshidumdf (Microsoft) -> WUDFRd + OrchardMagicMouse.dll (this driver)
 *   -> usbccgp (Microsoft). The driver replaces hidusb on that one interface: it switches the mouse to
 *   multitouch reports (SET_REPORT feature F1 02 01), reads the interrupt endpoint, turns touches into
 *   scrolling, middle click and Back/Forward with MagicMouseCore.c, and presents Windows a standard
 *   5-button mouse with a high-resolution wheel and AC Pan.
 *
 * Bluetooth is not covered: a UMDF driver cannot sit where the mode switch and the touch reports flow
 * over Bluetooth (below HidBth). See docs/magic-mouse-driver.md.
 *
 * Copyright (c) Orchard contributors. MIT licence (see LICENSE at the repository root).
 * Structure follows Microsoft's MIT-licensed Windows-driver-samples (hid/vhidmini2, usb/umdf2_fx2)
 * and Orchard's keyboard driver (drivers/keyboard).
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

#include "MagicMouseCore.h"

/* Registry: HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\OrchardMagicMouse\Parameters */
#define ORCHARD_PARAMETERS_KEY L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\WUDF\\Services\\OrchardMagicMouse\\Parameters"

#define ORCHARD_MAX_DEVICE_DESCRIPTOR 1024
#define ORCHARD_USB_TIMEOUT_SEC 2
#define ORCHARD_LENGTH_BUCKETS (MM_MAX_REPORT_BYTES + 2) /* index = length; the last one = longer */
#define ORCHARD_SWITCH_FIRST_MS 200   /* first mode switch after the reader starts */
#define ORCHARD_SWITCH_RETRY_MS 500   /* Linux retries after 500 ms (shorter delays did not work there) */
#define ORCHARD_SWITCH_ATTEMPTS 4
#define ORCHARD_DIAG_TICKS 15         /* diagnostics refresh every 2 s for the first 30 s */
#define ORCHARD_DIAG_MS 2000

typedef struct _DEVICE_CONTEXT {
    WDFDEVICE       Device;
    WDFUSBDEVICE    UsbDevice;
    WDFUSBINTERFACE UsbInterface;
    WDFUSBPIPE      InterruptInPipe;
    UCHAR           InterfaceNumber;
    UCHAR           StringIndex[3];   /* iManufacturer, iProduct, iSerialNumber */
    USHORT          ProductId;
    ULONG           PacketSize;
    ULONG           TransferSize;

    WDFQUEUE        ReadQueue;        /* manual queue of IOCTL_HID_READ_REPORT */
    WDFSPINLOCK     Lock;             /* protects Engine, Out, Stats and the ReadQueue hand-off */

    HID_DEVICE_ATTRIBUTES Attributes;
    HID_DESCRIPTOR  HidDescriptor;
    UCHAR           ReportDescriptor[256]; /* what Windows sees: MmBuildReportDescriptor */
    USHORT          ReportDescriptorLength;
    UCHAR           Resolution;            /* wheel multiplier in that descriptor */
    UCHAR           DeviceDescriptor[ORCHARD_MAX_DEVICE_DESCRIPTOR]; /* the mouse's own, for diagnostics */
    USHORT          DeviceDescriptorLength;

    MM_ENGINE       Engine;
    MM_OUT_QUEUE    Out;
    LARGE_INTEGER   QpcFrequency;

    WDFTIMER        CoastTimer;
    volatile LONG   CoastArmed;
    WDFTIMER        SwitchTimer;
    volatile LONG   Stopping;
    LONG            SwitchAttempts;
    NTSTATUS        SwitchStatus;
    LONG            DiagTicks;
    volatile LONG   ReswitchRequested; /* plain reports came back after touch reports: switch again */
    UINT64          LastReswitchUs;

    /* Report statistics for the diagnostics value: counts and lengths only, never contents. */
    ULONG           Reports;
    ULONG           MultitouchReports;
    ULONG           Rejected;
    ULONG           LengthCounts[ORCHARD_LENGTH_BUCKETS];

    HKEY            ParametersKey;
    HANDLE          ParametersEvent;
    PTP_WAIT        ParametersWait;
    volatile LONG   WatchStopping;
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
EVT_WDF_TIMER OrchardEvtCoastTimer;
EVT_WDF_TIMER OrchardEvtSwitchTimer;

/* Driver.c */
UINT64 OrchardNowUs(_In_ PDEVICE_CONTEXT Context);
VOID OrchardArmCoastTimer(_In_ PDEVICE_CONTEXT Context, _In_ ULONG DelayUs);

/* Usb.c */
NTSTATUS OrchardUsbStart(_In_ PDEVICE_CONTEXT Context);
NTSTATUS OrchardUsbControlIn(_In_ PDEVICE_CONTEXT Context, _In_ BOOLEAN ClassRequest, _In_ UCHAR Request,
                             _In_ USHORT Value, _Out_writes_bytes_(Length) PVOID Buffer, _In_ ULONG Length,
                             _Out_ PULONG Transferred);
NTSTATUS OrchardUsbControlOut(_In_ PDEVICE_CONTEXT Context, _In_ UCHAR Request, _In_ USHORT Value,
                              _In_reads_bytes_(Length) PVOID Buffer, _In_ ULONG Length);
NTSTATUS OrchardSendModeSwitch(_In_ PDEVICE_CONTEXT Context);

/* Hid.c */
VOID OrchardDeliverReports(_In_ PDEVICE_CONTEXT Context);
VOID OrchardQueueOutputs(_In_ PDEVICE_CONTEXT Context, _In_reads_(Count) const MM_MOUSE_OUT* Outputs, _In_ int Count);

/* Settings.c */
VOID OrchardSettingsStart(_In_ PDEVICE_CONTEXT Context);
VOID OrchardSettingsStop(_In_ PDEVICE_CONTEXT Context);
UCHAR OrchardReadResolution(VOID);
VOID OrchardWriteDiagnostics(_In_ PDEVICE_CONTEXT Context);
