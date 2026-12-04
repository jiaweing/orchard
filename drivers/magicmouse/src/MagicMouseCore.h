/*
 * MagicMouseCore.h - Apple Magic Mouse report parsing and touch gestures, in portable C.
 *
 * Used by the Orchard Magic Mouse driver (UMDF 2, drivers/magicmouse/src) and kept free of any
 * Windows or driver-framework header, so it builds unchanged in user mode, in kernel mode (no
 * floating point, no allocation, no CRT beyond memset/memcpy) and in the unit tests
 * (drivers/magicmouse/tests).
 *
 * Three parts:
 *   1. MmParseReport: Magic Mouse input reports in multitouch mode -> MM_REPORT. Same rules and
 *      results as the C# parser in src/Orchard.MagicMouse.Protocol (both suites run the shared vectors
 *      in drivers/magicmouse/tests/report-vectors.txt).
 *   2. MM_ENGINE: touches -> scrolling (vertical and horizontal, high resolution, acceleration,
 *      inertia, natural direction), a one-finger tap at the centre as middle click, and a two-finger
 *      horizontal swipe as Back/Forward (mouse buttons 4/5).
 *   3. The HID report descriptor the driver presents (a 5-button mouse with wheel and AC Pan and a
 *      resolution-multiplier feature report) and the matching report serialisation.
 *
 * The byte layouts are facts about the device as documented in Linux drivers/hid/hid-magicmouse.c.
 * No Linux code was copied; the gesture logic is Orchard's own.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#pragma once

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* ------------------------------------------------------------------------------------------- */
/* Device facts                                                                                */
/* ------------------------------------------------------------------------------------------- */

#define MM_VID_APPLE_USB        0x05AC
#define MM_VID_APPLE_BLUETOOTH  0x004C
#define MM_PID_MAGIC_MOUSE_1    0x030D /* 2009, Bluetooth only */
#define MM_PID_MAGIC_MOUSE_2    0x0269 /* 2015, Lightning */
#define MM_PID_MAGIC_MOUSE_USBC 0x0323 /* 2024, USB-C */

#define MM_REPORT_ID_MOUSE1     0x29 /* 2009 mouse, multitouch: 6 + 8*N bytes */
#define MM_REPORT_ID_MOUSE2     0x12 /* MM2 / USB-C: 8 bytes plain, 14 + 8*N bytes multitouch */
#define MM_BT_INPUT_HEADER      0xA1 /* Bluetooth HIDP DATA|Input header, as an L2CAP filter sees it */

#define MM_TOUCH_BLOCK_BYTES    8
#define MM_MOUSE1_HEADER_BYTES  6
#define MM_MOUSE2_HEADER_BYTES  14
#define MM_MOUSE2_PLAIN_BYTES   8
#define MM_MAX_TOUCHES          15
#define MM_MAX_REPORT_BYTES     (MM_MOUSE2_HEADER_BYTES + MM_MAX_TOUCHES * MM_TOUCH_BLOCK_BYTES) /* 134 */

/* Touch state nibble (byte 7 & 0xF0). Linux names 0x30 START and 0x40 DRAG. */
#define MM_TOUCH_STATE_NONE     0x00
#define MM_TOUCH_STATE_START    0x30
#define MM_TOUCH_STATE_DRAG     0x40

/* Surface coordinate range documented in Linux. x grows to the right; y (after the negation Linux
   applies, because the device's touch Y is inverted relative to pointer motion) grows towards the
   user, like pointer Y. */
#define MM_SURFACE_MIN_X        (-1100)
#define MM_SURFACE_MAX_X        1258
#define MM_SURFACE_MIN_Y        (-1589)
#define MM_SURFACE_MAX_Y        2047

typedef enum MM_GENERATION {
    MmGenerationUnknown = 0,
    MmGenerationMouse1 = 1, /* report 0x29 */
    MmGenerationMouse2 = 2  /* report 0x12 (Magic Mouse 2 and USB-C) */
} MM_GENERATION;

typedef struct MM_TOUCH {
    int16_t Id;          /* 0..15, stable while the finger is down */
    int16_t X;           /* signed 12-bit */
    int16_t Y;           /* signed 12-bit, negated: grows towards the user (the back of the mouse) */
    uint8_t TouchMajor;
    uint8_t TouchMinor;
    uint8_t Size;        /* 0..63 */
    int8_t  Orientation; /* -32..31 */
    uint8_t State;       /* MM_TOUCH_STATE_* (raw nibble, low bits cleared) */
} MM_TOUCH;

typedef struct MM_REPORT {
    MM_GENERATION Generation;
    uint8_t  Buttons;    /* bit 0 left, bit 1 right */
    uint8_t  TouchCount; /* 0..MM_MAX_TOUCHES */
    uint8_t  Multitouch; /* 1 when the report had the multitouch header (touch data is meaningful) */
    int32_t  DeltaX;
    int32_t  DeltaY;
    uint32_t Timestamp;  /* device clock, 18 bits; 0 for plain reports */
    MM_TOUCH Touches[MM_MAX_TOUCHES];
} MM_REPORT;

/* Decodes one 8-byte touch block (same layout on every Magic Mouse). */
void MmDecodeTouch(const uint8_t block[MM_TOUCH_BLOCK_BYTES], MM_TOUCH* touch);

/* Parses one input report. Data starts at the report ID, or at the Bluetooth 0xA1 header followed by
   the report ID. Returns 1 on success, 0 for unknown IDs and lengths the device never sends.
   Never reads outside [Data, Data + Length). */
int MmParseReport(const uint8_t* data, size_t length, MM_REPORT* report);

/* The feature report that switches the mouse to multitouch reports, report ID first:
   F1 02 01 for Magic Mouse 2 / USB-C, D7 01 for the 2009 mouse. Returns its length, or 0 for an
   unknown product ID or a buffer smaller than the report. */
size_t MmEnableMultitouchReport(uint16_t productId, uint8_t* buffer, size_t capacity);

/* ------------------------------------------------------------------------------------------- */
/* Settings                                                                                    */
/* ------------------------------------------------------------------------------------------- */

#define MM_SCROLL_SPEED_MIN      25
#define MM_SCROLL_SPEED_MAX      400
#define MM_SCROLL_SPEED_DEFAULT  100
#define MM_WHEEL_RESOLUTION_DEFAULT 120 /* resolution multiplier the descriptor offers (see below) */

#define MM_MIDDLE_OFF   0
#define MM_MIDDLE_TAP   1 /* one-finger tap (touch and lift, no click) at the centre */
#define MM_MIDDLE_CLICK 2 /* physical click with a single finger at the centre (as Linux emulate_3button) */

typedef struct MM_SETTINGS {
    int32_t ScrollSpeed;       /* percent, MM_SCROLL_SPEED_MIN..MAX */
    uint8_t NaturalScrolling;  /* 1: content follows the finger (macOS default); 0: wheel direction */
    uint8_t HorizontalScroll;  /* 1: sideways finger movement scrolls horizontally */
    uint8_t Inertia;           /* 1: scrolling coasts on after a flick */
    uint8_t MiddleClick;       /* MM_MIDDLE_*: tap at the centre, or click with one finger at the centre */
    uint8_t SwipeNavigation;   /* 1: two-finger horizontal swipe = Back / Forward */
    uint8_t HighResolution;    /* 1: use the wheel resolution multiplier Windows sets */
    uint8_t WheelResolution;   /* multiplier offered in the descriptor: a divisor of 120, 1..120 */
} MM_SETTINGS;

void MmSettingsDefaults(MM_SETTINGS* settings);

/* Applies one registry value by name (ASCII, case-insensitive): ScrollSpeed, NaturalScrolling,
   HorizontalScroll, Inertia, MiddleClick, SwipeNavigation, HighResolution, WheelResolution.
   Out-of-range numbers are clamped (booleans: 0 = off, anything else = on). Returns 1 if the name
   is known. MiddleClick takes 0, 1 or 2 (other values mean 1). The C# mirror is Orchard.MagicMouse.Protocol.MagicMouseDriverSettings. */
int MmSettingsApply(MM_SETTINGS* settings, const char* name, uint32_t value);

/* ------------------------------------------------------------------------------------------- */
/* Output: the HID mouse the driver presents                                                    */
/* ------------------------------------------------------------------------------------------- */

#define MM_HID_INPUT_REPORT_ID    0x01
#define MM_HID_FEATURE_REPORT_ID  0x02
#define MM_HID_INPUT_REPORT_BYTES 10 /* ID, buttons, X, Y, Wheel, AC Pan (int16 LE each) */
#define MM_HID_FEATURE_REPORT_BYTES 2 /* ID, wheel multiplier (bits 0-1), pan multiplier (bits 2-3) */

#define MM_BUTTON_LEFT    0x01
#define MM_BUTTON_RIGHT   0x02
#define MM_BUTTON_MIDDLE  0x04
#define MM_BUTTON_BACK    0x08 /* button 4: Windows XBUTTON1 = Back */
#define MM_BUTTON_FORWARD 0x10 /* button 5: Windows XBUTTON2 = Forward */

typedef struct MM_MOUSE_OUT {
    uint8_t Buttons;
    int16_t X;
    int16_t Y;
    int16_t Wheel; /* in 1/multiplier detents, positive = away from the user (scroll up) */
    int16_t Pan;   /* in 1/multiplier detents, positive = scroll right */
} MM_MOUSE_OUT;

/* Writes the report descriptor; returns its length, or 0 if capacity is too small. Resolution is the
   multiplier offered for wheel and pan (a divisor of 120; 1 = no high-resolution scrolling). */
size_t MmBuildReportDescriptor(uint8_t resolution, uint8_t* buffer, size_t capacity);

/* Serialises an output report (MM_HID_INPUT_REPORT_BYTES). Returns the length or 0. */
size_t MmWriteInputReport(const MM_MOUSE_OUT* out, uint8_t* buffer, size_t capacity);

/* Feature report 2: multiplier selectors. Each 2-bit field is 0 (multiplier 1) or 1 (multiplier =
   resolution). MmReadFeatureReport returns 1 if the report is ours and well formed. */
size_t MmWriteFeatureReport(uint8_t wheelSelector, uint8_t panSelector, uint8_t* buffer, size_t capacity);
int MmReadFeatureReport(const uint8_t* data, size_t length, uint8_t* wheelSelector, uint8_t* panSelector);

/* ------------------------------------------------------------------------------------------- */
/* Gesture engine                                                                              */
/* ------------------------------------------------------------------------------------------- */

/* Fine scroll units: 1 detent (WHEEL_DELTA 120) = 120 * 256 fine units. */
#define MM_FINE_PER_DETENT (120 * 256)

/* Tuning. Surface units are about 40 per millimetre (2358 x 3636 units over the touch area). All of
   these need checking on a real mouse; see docs/magic-mouse-driver.md. */
#define MM_ACTIVE_MIN_X          (-850)  /* scroll/tap area: excludes the side grip and the palm end */
#define MM_ACTIVE_MAX_X          1000
#define MM_ACTIVE_MAX_Y          1500    /* y grows towards the user; the palm rests at the far end */
#define MM_PALM_SIZE             48      /* contacts this large are palms, never gestures */
#define MM_SCROLL_START_TRAVEL   48      /* surface units before a finger starts scrolling */
#define MM_POINTER_QUIET_US      150000  /* no scroll start within this long after the mouse moved */
#define MM_POINTER_MOVING        3       /* |dx|+|dy| per report that counts as moving the mouse */
#define MM_FINE_PER_UNIT         120     /* fine units per surface unit at 100 % (about 6 mm per detent) */
#define MM_ACCEL_START           128     /* speed (surface units per ms, x256) where acceleration starts */
#define MM_ACCEL_FULL            1024    /* speed (x256) where it reaches MM_ACCEL_MAX */
#define MM_ACCEL_MAX             (4 * 256) /* gain factor x256 at full speed */
#define MM_INERTIA_MIN_SPEED     24000   /* fine units per 100 ms (about 8 detents/s) to start coasting */
#define MM_INERTIA_STOP_SPEED    800     /* coasting stops below this (fine units per 100 ms) */
#define MM_INERTIA_DECAY_PER_MS  3       /* per-mille of speed lost per ms (time constant ~330 ms) */
#define MM_INERTIA_MAX_IDLE_US   60000   /* the finger must have moved within this long before lifting */
#define MM_INERTIA_TICK_US       8000    /* timer period while coasting */
#define MM_TAP_MAX_US            220000
#define MM_TAP_MIN_US            15000
#define MM_TAP_MAX_TRAVEL        40
#define MM_TAP_CENTER_X          79      /* middle of the documented x range */
#define MM_TAP_HALF_WIDTH        400
#define MM_TAP_MIN_Y             (-1200)
#define MM_TAP_MAX_Y             1200
#define MM_CLICK_HALF_WIDTH      350     /* MM_MIDDLE_CLICK: |x - centre| for a middle click */
#define MM_CLICK_FIRM_SIZE       8       /* MM_MIDDLE_CLICK: smallest contact that counts as a finger */
#define MM_SWIPE_TRAVEL          350     /* average sideways travel of both fingers */
#define MM_SWIPE_MAX_US          700000
#define MM_MAX_OUTPUTS           4       /* most reports one call can produce */

typedef enum MM_SCROLL_STATE {
    MmScrollIdle = 0,
    MmScrollVertical = 1,
    MmScrollHorizontal = 2
} MM_SCROLL_STATE;

typedef struct MM_TRACK {
    uint8_t  Active;      /* touch is down (START or DRAG) */
    uint8_t  Usable;      /* landed inside the active area and is not a palm */
    uint8_t  Tainted;     /* not a tap: moved, clicked, overlapped, or the mouse moved */
    int16_t  X0, Y0;      /* where it landed */
    int16_t  BX, BY;      /* scroll-start baseline (moves along while the mouse itself moves) */
    int16_t  SX, SY;      /* swipe baseline */
    int16_t  X, Y;        /* last position */
    int16_t  DX, DY;      /* movement in the current report */
    uint8_t  Size;        /* last contact size */
    int32_t  MaxTravel;   /* largest |dx|+|dy| from X0,Y0 */
    uint64_t DownUs;
} MM_TRACK;

typedef struct MM_ENGINE {
    MM_SETTINGS Settings;
    uint8_t  WheelSelector; /* set by Windows through feature report 2 */
    uint8_t  PanSelector;

    MM_TRACK Tracks[16];
    uint8_t  PhysicalButtons;
    uint8_t  EmittedButtons;   /* buttons in the last report handed to Windows */
    uint8_t  PressedAs;        /* MM_MIDDLE_CLICK: what the current physical press is reported as */
    uint8_t  HaveReport;
    uint8_t  HavePointerMove;
    uint64_t LastReportUs;
    uint64_t LastPointerMoveUs;

    MM_SCROLL_STATE Scroll;
    int16_t  ScrollId;
    uint64_t LastScrollMoveUs;
    int64_t  Velocity;      /* fine units per 100 ms on the scroll axis, smoothed */
    int64_t  WheelFine;     /* not yet emitted, fine units */
    int64_t  PanFine;

    uint8_t  Coasting;
    MM_SCROLL_STATE CoastAxis;
    int64_t  CoastVelocity; /* fine units per 100 ms */
    uint64_t LastTickUs;

    uint8_t  SwipeDone;     /* a swipe fired; wait for all fingers to lift */
    uint64_t SwipeStartUs;  /* when two usable fingers were first down together (0 = not) */
} MM_ENGINE;

void MmEngineInit(MM_ENGINE* engine, const MM_SETTINGS* settings);
void MmEngineSetSettings(MM_ENGINE* engine, const MM_SETTINGS* settings);
/* Feature report 2 from Windows (mouhid sets the multipliers when it starts). */
void MmEngineSetSelectors(MM_ENGINE* engine, uint8_t wheelSelector, uint8_t panSelector);
/* Forgets touches, scrolling and coasting (device stopped or reconnected). */
void MmEngineReset(MM_ENGINE* engine);

/* Effective multiplier for wheel or pan (1..WheelResolution). */
uint32_t MmEngineWheelMultiplier(const MM_ENGINE* engine);
uint32_t MmEnginePanMultiplier(const MM_ENGINE* engine);

/* Feeds one parsed report received at NowUs (microseconds, monotonic). Writes up to Capacity output
   reports (at most MM_MAX_OUTPUTS) and returns how many. */
int MmEngineReport(MM_ENGINE* engine, const MM_REPORT* report, uint64_t nowUs, MM_MOUSE_OUT* out, int capacity);

/* Coasting timer. Returns the number of reports written; *NextTickUs is the delay until the next
   tick, or 0 when no timer is needed. */
int MmEngineTick(MM_ENGINE* engine, uint64_t nowUs, MM_MOUSE_OUT* out, int capacity, uint32_t* nextTickUs);

/* True while the engine wants ticks (coasting). */
int MmEngineNeedsTick(const MM_ENGINE* engine);

/* ------------------------------------------------------------------------------------------- */
/* Output queue: reports waiting for HIDClass to read them                                     */
/* ------------------------------------------------------------------------------------------- */

#define MM_QUEUE_SLOTS 32

typedef struct MM_OUT_QUEUE {
    MM_MOUSE_OUT Slots[MM_QUEUE_SLOTS];
    uint32_t Head;
    uint32_t Count;
    uint32_t Merged; /* reports folded into the newest one because the queue was full */
} MM_OUT_QUEUE;

void MmQueueInit(MM_OUT_QUEUE* queue);
/* Adds a report. When full, motion and scrolling are added into the newest report if its buttons are
   the same (nothing is lost); otherwise the oldest report is dropped. */
void MmQueuePush(MM_OUT_QUEUE* queue, const MM_MOUSE_OUT* report);
int MmQueuePop(MM_OUT_QUEUE* queue, MM_MOUSE_OUT* report); /* 1 if a report was taken */

#ifdef __cplusplus
}
#endif
