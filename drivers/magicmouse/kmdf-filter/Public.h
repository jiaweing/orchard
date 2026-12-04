/*
 * Public.h - interface between the OrchardMagicMouse filter driver and the Orchard app.
 * Mirrored in magicmouse/protocol-cs/Orchard.MagicMouse.Protocol/FilterProtocol.cs.
 * Change both together and bump ORCHARD_MM_PROTOCOL_VERSION.
 *
 * SPDX-License-Identifier: MIT
 */
#pragma once

#ifndef CTL_CODE
#include <winioctl.h>
#endif

#define ORCHARD_MM_PROTOCOL_VERSION      1u

#define ORCHARD_MM_NT_DEVICE_NAME        L"\\Device\\OrchardMagicMouse"
#define ORCHARD_MM_DOS_DEVICE_NAME       L"\\DosDevices\\OrchardMagicMouse"
#define ORCHARD_MM_WIN32_PATH            L"\\\\.\\OrchardMagicMouse"

#define FILE_DEVICE_ORCHARD_MM           0x8000

/* Output: ULONG protocol version. */
#define IOCTL_ORCHARD_MM_GET_VERSION     CTL_CODE(FILE_DEVICE_ORCHARD_MM, 0x800, METHOD_BUFFERED, FILE_READ_DATA)
/* Output: as many ORCHARD_MM_FRAME records as fit. Pends until at least one frame is queued. */
#define IOCTL_ORCHARD_MM_READ_FRAMES     CTL_CODE(FILE_DEVICE_ORCHARD_MM, 0x801, METHOD_BUFFERED, FILE_READ_DATA)
/* Input: ORCHARD_MM_SET_MULTITOUCH. */
#define IOCTL_ORCHARD_MM_SET_MULTITOUCH  CTL_CODE(FILE_DEVICE_ORCHARD_MM, 0x802, METHOD_BUFFERED, FILE_WRITE_DATA)
/* Output: ULONG count, then count x ORCHARD_MM_DEVICE_INFO. */
#define IOCTL_ORCHARD_MM_GET_DEVICES     CTL_CODE(FILE_DEVICE_ORCHARD_MM, 0x803, METHOD_BUFFERED, FILE_READ_DATA)

#define ORCHARD_MM_FRAME_DATA_CAPACITY   136   /* >= 14 + 8 * 15 = 134, the largest Magic Mouse 2 report */
#define ORCHARD_MM_FRAME_FLAG_DROPPED_BEFORE 0x1u /* the ring overflowed before this frame */
#define ORCHARD_MM_ALL_DEVICES           0xFFFFFFFFu

#define ORCHARD_MM_DEVICE_FLAG_MULTITOUCH_SENT   0x1
#define ORCHARD_MM_DEVICE_FLAG_CONTROL_KNOWN     0x2
#define ORCHARD_MM_DEVICE_FLAG_INTERRUPT_KNOWN   0x4

#pragma pack(push, 8)

/* One raw input report. Data starts at the report ID (the Bluetooth 0xA1 header is stripped). */
typedef struct _ORCHARD_MM_FRAME {
    ULONG     Size;               /* sizeof(ORCHARD_MM_FRAME) = 160 */
    ULONG     DeviceIndex;        /* stable while the mouse stays connected */
    ULONGLONG InterruptTime100ns; /* KeQueryInterruptTime() when the report arrived */
    USHORT    ProductId;          /* 0x0269, 0x0323, ... */
    USHORT    Length;             /* valid bytes in Data */
    ULONG     Flags;              /* ORCHARD_MM_FRAME_FLAG_* */
    UCHAR     Data[ORCHARD_MM_FRAME_DATA_CAPACITY];
} ORCHARD_MM_FRAME, *PORCHARD_MM_FRAME;

typedef struct _ORCHARD_MM_SET_MULTITOUCH {
    ULONG DeviceIndex;            /* or ORCHARD_MM_ALL_DEVICES */
    ULONG Enable;                 /* 1 = send the enable report, 0 = send the (unverified) disable report */
} ORCHARD_MM_SET_MULTITOUCH, *PORCHARD_MM_SET_MULTITOUCH;

typedef struct _ORCHARD_MM_DEVICE_INFO {
    ULONG  DeviceIndex;
    USHORT ProductId;
    USHORT Flags;                 /* ORCHARD_MM_DEVICE_FLAG_* */
} ORCHARD_MM_DEVICE_INFO, *PORCHARD_MM_DEVICE_INFO;

#pragma pack(pop)

C_ASSERT(sizeof(ORCHARD_MM_FRAME) == 160);
C_ASSERT(sizeof(ORCHARD_MM_SET_MULTITOUCH) == 8);
C_ASSERT(sizeof(ORCHARD_MM_DEVICE_INFO) == 8);
