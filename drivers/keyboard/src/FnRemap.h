/*
 * FnRemap: the hardware-independent part of the Orchard keyboard driver.
 *
 * It reads a HID report descriptor, finds the Apple Fn/globe bit and the keyboard fields of the same
 * input report, and rewrites that report so Windows sees Fn as another key (Left Ctrl or F24).
 * Plain C99 with no Windows headers, so tests/FnRemapTests.c builds and runs it without hardware.
 *
 * Nothing here stores or logs report contents: every function works on the caller's buffer and keeps
 * no state about keys.
 *
 * Copyright (c) Orchard contributors. MIT licence (see LICENSE at the repository root).
 * Written from the USB HID 1.11 specification and the field facts listed in docs/keyboard-driver.md.
 */
#ifndef ORCHARD_FNREMAP_H
#define ORCHARD_FNREMAP_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* What the Fn/globe key turns into. The registry value FnMapping selects it (see FnRemapParseMode). */
typedef enum FNREMAP_MODE {
    FnRemapLeftCtrl = 0, /* default: Fn sets the Left Ctrl modifier bit */
    FnRemapF24 = 1,      /* Fn reports keyboard usage 0x73 (F24), for Orchard's "treat F24 as Fn" layer */
    FnRemapNone = 2      /* leave every report unchanged */
} FNREMAP_MODE;

/* Where F24 can be written in the keyboard report. */
typedef enum FNREMAP_F24_KIND {
    FnRemapF24Unavailable = 0,
    FnRemapF24Bitmap = 1, /* the report has a variable (one bit per key) field covering usage 0x73 */
    FnRemapF24Array = 2   /* the report has a key array whose usage range covers 0x73 */
} FNREMAP_F24_KIND;

/* Layout facts found in the report descriptor. Bit offsets count data bits after the report ID byte. */
typedef struct FNREMAP_LAYOUT {
    uint8_t  Valid;            /* 1 when Fn and Left Ctrl were found in the same input report */
    uint8_t  UsesReportIds;    /* the descriptor declares report IDs, so every report starts with one */
    uint8_t  ReportId;         /* input report that carries Fn (0 when the device uses no IDs) */
    uint8_t  FnSize;           /* size of the Fn field in bits (1 on every known keyboard) */
    uint32_t FnUsage;          /* full usage of the Fn field, e.g. 0x00FF0003 */
    uint32_t ReportBits;       /* data bits in that input report */
    uint32_t FnBit;
    uint32_t LeftCtrlBit;

    uint8_t  F24Kind;          /* FNREMAP_F24_KIND */
    uint8_t  ArrayElementBits; /* size of one key-array element */
    uint8_t  ArrayCount;       /* number of key-array elements */
    uint32_t F24Bit;           /* bitmap: bit of usage 0x73 */
    uint32_t ArrayBit;         /* array: first bit of the key array */
    uint32_t ArrayF24Value;    /* array: value that means F24 */
    uint32_t ArrayEmptyValue;  /* array: value that means "no key" (usage 0x00) */
    uint32_t ArrayRolloverValue; /* array: value that means ErrorRollOver (usage 0x01) */
    uint8_t  ArrayHasRollover;

    uint32_t MaxInputReportBytes; /* longest input report of the device, including the report ID byte */
} FNREMAP_LAYOUT;

/* Usage pages Apple has used for Fn (Linux hid-apple.c apple_input_mapping()), always usage 0x0003. */
#define FNREMAP_FN_USAGE_CUSTOM    0x00FF0003u
#define FNREMAP_FN_USAGE_MSVENDOR  0xFF000003u
#define FNREMAP_FN_USAGE_HPVENDOR2 0xFF010003u

#define FNREMAP_USAGE_LEFT_CTRL 0x000700E0u
#define FNREMAP_USAGE_F24       0x00070073u

/*
 * Parses a report descriptor. Returns 1 when the layout is usable for remapping (Layout->Valid),
 * 0 otherwise. MaxInputReportBytes is filled in either way, as long as the descriptor parses.
 * A malformed descriptor returns 0 with Valid = 0; the driver then passes every report through.
 */
int FnRemapParseDescriptor(const uint8_t* Descriptor, size_t Length, FNREMAP_LAYOUT* Layout);

/*
 * Rewrites one input report in place (Report includes the report ID byte when the device uses IDs).
 * Pure function of the report and the mode: Fn pressed adds the mapped key, Fn released leaves the
 * report as the keyboard sent it, so no key can stay stuck. Reports with another ID, short reports and
 * Mode == FnRemapNone are left alone. Returns 1 if the report changed.
 */
int FnRemapApply(const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, uint8_t* Report, size_t Length);

/* 1 if this report has the Fn field set (used only by tests and diagnostics, never logged). */
int FnRemapIsFnDown(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length);

/*
 * Mapping from the registry. Text (case-insensitive): "LeftCtrl" (also "Ctrl", "LeftControl"), "F24",
 * "None" (also "Off"). Numbers: "0", "1", "2". Anything else, or NULL, gives the default FnRemapLeftCtrl.
 */
FNREMAP_MODE FnRemapParseMode(const char* Text);
FNREMAP_MODE FnRemapModeFromNumber(uint32_t Value);
const char* FnRemapModeName(FNREMAP_MODE Mode);

/*
 * Small FIFO of whole input reports, for reports that arrive while Windows has no read pending.
 * When full, the oldest report is dropped: each keyboard report is a full snapshot of the keys held,
 * so keeping the newest one can never leave a key stuck.
 */
#define FNREMAP_RING_SLOTS 64
/* Room for the longest input report seen on Apple keyboards (the Touch ID models declare reports of
   several hundred bytes), so a read never has to be shorter than a report. */
#define FNREMAP_RING_SLOT_BYTES 1024

typedef struct FNREMAP_RING {
    uint32_t Head;  /* next slot to read */
    uint32_t Count; /* reports stored */
    uint32_t Dropped;
    uint16_t Length[FNREMAP_RING_SLOTS];
    uint8_t  Data[FNREMAP_RING_SLOTS][FNREMAP_RING_SLOT_BYTES];
} FNREMAP_RING;

void FnRemapRingInit(FNREMAP_RING* Ring);
/* Stores a report (truncated to FNREMAP_RING_SLOT_BYTES). Returns 0 if the oldest report was dropped. */
int FnRemapRingPush(FNREMAP_RING* Ring, const uint8_t* Report, size_t Length);
/* Copies the oldest report into Buffer and removes it. Returns its length, or 0 when empty. */
size_t FnRemapRingPop(FNREMAP_RING* Ring, uint8_t* Buffer, size_t BufferLength);
/* Forgets everything stored (device stopped or removed). */
void FnRemapRingClear(FNREMAP_RING* Ring);

#ifdef __cplusplus
}
#endif

#endif /* ORCHARD_FNREMAP_H */
