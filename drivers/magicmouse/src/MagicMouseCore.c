/*
 * MagicMouseCore.c - see MagicMouseCore.h.
 *
 * Integer arithmetic only (usable in kernel mode without saving the FPU state), no allocation, and
 * every read is bounds-checked against the length passed in (the tests fuzz the parser and the engine).
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "MagicMouseCore.h"

#include <string.h>

/* ------------------------------------------------------------------------------------------- */
/* Small helpers                                                                               */
/* ------------------------------------------------------------------------------------------- */

static int32_t AbsI32(int32_t v) { return v < 0 ? -v : v; }
static int64_t AbsI64(int64_t v) { return v < 0 ? -v : v; }

static int IsDown(uint8_t state);

static int64_t ClampI64(int64_t v, int64_t lo, int64_t hi)
{
    return v < lo ? lo : (v > hi ? hi : v);
}

static int16_t ClampI16(int64_t v)
{
    return (int16_t)ClampI64(v, -32767, 32767);
}

static void PutI16(uint8_t* p, int16_t v)
{
    uint16_t u = (uint16_t)v;
    p[0] = (uint8_t)(u & 0xFF);
    p[1] = (uint8_t)(u >> 8);
}

/* ------------------------------------------------------------------------------------------- */
/* Parser                                                                                      */
/* ------------------------------------------------------------------------------------------- */

void MmDecodeTouch(const uint8_t t[MM_TOUCH_BLOCK_BYTES], MM_TOUCH* touch)
{
    /* x: 12 bits, t0 = low byte, t1 low nibble = high bits. y: 12 bits, t1 high nibble = low bits,
       t2 = high byte, then negated. Sign extension by shifting in 32-bit unsigned space, then an
       arithmetic shift of the signed value (as the device layout documents). */
    int32_t x = (int32_t)(((uint32_t)t[1] << 28) | ((uint32_t)t[0] << 20)) >> 20;
    int32_t y = -((int32_t)(((uint32_t)t[2] << 24) | ((uint32_t)t[1] << 16)) >> 20);

    touch->Id = (int16_t)((((unsigned)t[6] << 2) | ((unsigned)t[5] >> 6)) & 0x0F);
    touch->X = (int16_t)x;
    touch->Y = (int16_t)y;
    touch->TouchMajor = t[3];
    touch->TouchMinor = t[4];
    touch->Size = (uint8_t)(t[5] & 0x3F);
    touch->Orientation = (int8_t)((int)(t[6] >> 2) - 32);
    touch->State = (uint8_t)(t[7] & 0xF0);
}

static int ParseMouse2(const uint8_t* d, size_t n, MM_REPORT* r)
{
    size_t touches;
    size_t i;

    if (n == MM_MOUSE2_PLAIN_BYTES) {
        touches = 0;
    } else if (n >= MM_MOUSE2_HEADER_BYTES && (n - MM_MOUSE2_HEADER_BYTES) % MM_TOUCH_BLOCK_BYTES == 0) {
        touches = (n - MM_MOUSE2_HEADER_BYTES) / MM_TOUCH_BLOCK_BYTES;
    } else {
        return 0;
    }
    if (touches > MM_MAX_TOUCHES) {
        return 0;
    }

    r->Generation = MmGenerationMouse2;
    r->Buttons = (uint8_t)(d[1] & 0x03);
    r->DeltaX = (int16_t)(uint16_t)(d[2] | (d[3] << 8));
    r->DeltaY = (int16_t)(uint16_t)(d[4] | (d[5] << 8));
    r->Multitouch = (uint8_t)(n >= MM_MOUSE2_HEADER_BYTES);
    r->Timestamp = r->Multitouch ? (uint32_t)((d[11] >> 6) | (d[12] << 2) | ((uint32_t)d[13] << 10)) : 0u;
    r->TouchCount = (uint8_t)touches;
    for (i = 0; i < touches; i++) {
        MmDecodeTouch(d + MM_MOUSE2_HEADER_BYTES + i * MM_TOUCH_BLOCK_BYTES, &r->Touches[i]);
    }
    return 1;
}

static int ParseMouse1(const uint8_t* d, size_t n, MM_REPORT* r)
{
    size_t touches;
    size_t i;

    if (n < MM_MOUSE1_HEADER_BYTES || (n - MM_MOUSE1_HEADER_BYTES) % MM_TOUCH_BLOCK_BYTES != 0) {
        return 0;
    }
    touches = (n - MM_MOUSE1_HEADER_BYTES) / MM_TOUCH_BLOCK_BYTES;
    if (touches > MM_MAX_TOUCHES) {
        return 0;
    }

    r->Generation = MmGenerationMouse1;
    /* 10-bit signed deltas: low 8 bits in bytes 1 and 2, high 2 bits in byte 3 (bits 2-3 for x,
       bits 4-5 for y). Buttons in byte 3 bits 0-1; an 18-bit timestamp in bytes 3-5. */
    r->DeltaX = (int32_t)((((uint32_t)d[3] & 0x0C) << 28) | ((uint32_t)d[1] << 22)) >> 22;
    r->DeltaY = (int32_t)((((uint32_t)d[3] & 0x30) << 26) | ((uint32_t)d[2] << 22)) >> 22;
    r->Buttons = (uint8_t)(d[3] & 0x03);
    r->Timestamp = (uint32_t)((d[3] >> 6) | (d[4] << 2) | ((uint32_t)d[5] << 10));
    r->Multitouch = 1;
    r->TouchCount = (uint8_t)touches;
    for (i = 0; i < touches; i++) {
        MmDecodeTouch(d + MM_MOUSE1_HEADER_BYTES + i * MM_TOUCH_BLOCK_BYTES, &r->Touches[i]);
    }
    return 1;
}

int MmParseReport(const uint8_t* data, size_t length, MM_REPORT* report)
{
    if (report == NULL) {
        return 0;
    }
    memset(report, 0, sizeof(*report));
    if (data == NULL || length == 0) {
        return 0;
    }
    if (length >= 2 && data[0] == MM_BT_INPUT_HEADER &&
        (data[1] == MM_REPORT_ID_MOUSE2 || data[1] == MM_REPORT_ID_MOUSE1)) {
        data++;
        length--;
    }
    switch (data[0]) {
    case MM_REPORT_ID_MOUSE2:
        return ParseMouse2(data, length, report) ? 1 : (memset(report, 0, sizeof(*report)), 0);
    case MM_REPORT_ID_MOUSE1:
        return ParseMouse1(data, length, report) ? 1 : (memset(report, 0, sizeof(*report)), 0);
    default:
        return 0;
    }
}

size_t MmEnableMultitouchReport(uint16_t productId, uint8_t* buffer, size_t capacity)
{
    if (buffer == NULL) {
        return 0;
    }
    if (productId == MM_PID_MAGIC_MOUSE_2 || productId == MM_PID_MAGIC_MOUSE_USBC) {
        if (capacity < 3) {
            return 0;
        }
        buffer[0] = 0xF1;
        buffer[1] = 0x02;
        buffer[2] = 0x01;
        return 3;
    }
    if (productId == MM_PID_MAGIC_MOUSE_1) {
        if (capacity < 2) {
            return 0;
        }
        buffer[0] = 0xD7;
        buffer[1] = 0x01;
        return 2;
    }
    return 0;
}

/* ------------------------------------------------------------------------------------------- */
/* Settings                                                                                    */
/* ------------------------------------------------------------------------------------------- */

void MmSettingsDefaults(MM_SETTINGS* s)
{
    memset(s, 0, sizeof(*s));
    s->ScrollSpeed = MM_SCROLL_SPEED_DEFAULT;
    s->NaturalScrolling = 0;
    s->HorizontalScroll = 1;
    s->Inertia = 1;
    s->MiddleClick = MM_MIDDLE_TAP;
    s->SwipeNavigation = 1;
    s->HighResolution = 1;
    s->WheelResolution = MM_WHEEL_RESOLUTION_DEFAULT;
}

static int NameIs(const char* a, const char* b)
{
    for (;; a++, b++) {
        char ca = *a, cb = *b;
        if (ca >= 'A' && ca <= 'Z') {
            ca = (char)(ca - 'A' + 'a');
        }
        if (cb >= 'A' && cb <= 'Z') {
            cb = (char)(cb - 'A' + 'a');
        }
        if (ca != cb) {
            return 0;
        }
        if (ca == 0) {
            return 1;
        }
    }
}

/* Largest divisor of 120 that is <= value (so wheel counts map to whole WHEEL_DELTA units). */
static uint8_t ResolutionFrom(uint32_t value)
{
    static const uint8_t divisors[] = { 120, 60, 40, 30, 24, 20, 15, 12, 10, 8, 6, 5, 4, 3, 2, 1 };
    size_t i;
    for (i = 0; i < sizeof(divisors); i++) {
        if (value >= divisors[i]) {
            return divisors[i];
        }
    }
    return 1;
}

int MmSettingsApply(MM_SETTINGS* s, const char* name, uint32_t value)
{
    uint8_t on = (uint8_t)(value != 0);
    if (s == NULL || name == NULL) {
        return 0;
    }
    if (NameIs(name, "ScrollSpeed")) {
        s->ScrollSpeed = (int32_t)ClampI64((int64_t)value, MM_SCROLL_SPEED_MIN, MM_SCROLL_SPEED_MAX);
    } else if (NameIs(name, "NaturalScrolling")) {
        s->NaturalScrolling = on;
    } else if (NameIs(name, "HorizontalScroll")) {
        s->HorizontalScroll = on;
    } else if (NameIs(name, "Inertia")) {
        s->Inertia = on;
    } else if (NameIs(name, "MiddleClick")) {
        s->MiddleClick = (uint8_t)(value == MM_MIDDLE_CLICK ? MM_MIDDLE_CLICK : (on ? MM_MIDDLE_TAP : MM_MIDDLE_OFF));
    } else if (NameIs(name, "SwipeNavigation")) {
        s->SwipeNavigation = on;
    } else if (NameIs(name, "HighResolution")) {
        s->HighResolution = on;
    } else if (NameIs(name, "WheelResolution")) {
        s->WheelResolution = ResolutionFrom(value);
    } else {
        return 0;
    }
    return 1;
}

/* ------------------------------------------------------------------------------------------- */
/* HID descriptor and reports                                                                   */
/* ------------------------------------------------------------------------------------------- */

size_t MmBuildReportDescriptor(uint8_t resolution, uint8_t* buffer, size_t capacity)
{
    /* A 5-button relative mouse with X, Y, Wheel and AC Pan in input report 1, and one Resolution
       Multiplier per scroll axis in feature report 2, following the HID Usage Tables (Generic Desktop
       0x48) and Microsoft's "Enhanced wheel support" layout: each multiplier shares a logical
       collection with the axis it scales. Physical 1..R on the multiplier means selector 1 = R. */
    const uint8_t r = ResolutionFrom(resolution);
    const uint8_t d[] = {
        0x05, 0x01,             /* Usage Page (Generic Desktop) */
        0x09, 0x02,             /* Usage (Mouse) */
        0xA1, 0x01,             /* Collection (Application) */
        0x85, MM_HID_INPUT_REPORT_ID,
        0x09, 0x01,             /*   Usage (Pointer) */
        0xA1, 0x00,             /*   Collection (Physical) */
        0x05, 0x09,             /*     Usage Page (Button) */
        0x19, 0x01, 0x29, 0x05, /*     Usage Minimum (1), Maximum (5) */
        0x15, 0x00, 0x25, 0x01, /*     Logical 0..1 */
        0x95, 0x05, 0x75, 0x01, /*     Report Count 5, Size 1 */
        0x81, 0x02,             /*     Input (Data, Var, Abs)      buttons */
        0x95, 0x01, 0x75, 0x03, /*     Report Count 1, Size 3 */
        0x81, 0x01,             /*     Input (Const)               padding */
        0x05, 0x01,             /*     Usage Page (Generic Desktop) */
        0x09, 0x30, 0x09, 0x31, /*     Usage (X), Usage (Y) */
        0x16, 0x01, 0x80,       /*     Logical Minimum (-32767) */
        0x26, 0xFF, 0x7F,       /*     Logical Maximum (32767) */
        0x75, 0x10, 0x95, 0x02, /*     Report Size 16, Count 2 */
        0x81, 0x06,             /*     Input (Data, Var, Rel)      X, Y */
        0xA1, 0x02,             /*     Collection (Logical) */
        0x85, MM_HID_FEATURE_REPORT_ID,
        0x09, 0x48,             /*       Usage (Resolution Multiplier) */
        0x15, 0x00, 0x25, 0x01, /*       Logical 0..1 */
        0x35, 0x01, 0x45, r,    /*       Physical 1..R */
        0x75, 0x02, 0x95, 0x01, /*       Report Size 2, Count 1 */
        0xB1, 0x02,             /*       Feature (Data, Var, Abs)  wheel multiplier, bits 0-1 */
        0x85, MM_HID_INPUT_REPORT_ID,
        0x35, 0x00, 0x45, 0x00, /*       Physical 0..0 (back to "same as logical") */
        0x09, 0x38,             /*       Usage (Wheel) */
        0x16, 0x01, 0x80, 0x26, 0xFF, 0x7F,
        0x75, 0x10, 0x95, 0x01,
        0x81, 0x06,             /*       Input (Data, Var, Rel)    wheel */
        0xC0,                   /*     End Collection */
        0xA1, 0x02,             /*     Collection (Logical) */
        0x85, MM_HID_FEATURE_REPORT_ID,
        0x09, 0x48,             /*       Usage (Resolution Multiplier) */
        0x15, 0x00, 0x25, 0x01,
        0x35, 0x01, 0x45, r,
        0x75, 0x02, 0x95, 0x01,
        0xB1, 0x02,             /*       Feature (Data, Var, Abs)  pan multiplier, bits 2-3 */
        0x75, 0x04, 0x95, 0x01,
        0xB1, 0x01,             /*       Feature (Const)           padding, bits 4-7 */
        0x85, MM_HID_INPUT_REPORT_ID,
        0x35, 0x00, 0x45, 0x00,
        0x05, 0x0C,             /*       Usage Page (Consumer) */
        0x0A, 0x38, 0x02,       /*       Usage (AC Pan) */
        0x16, 0x01, 0x80, 0x26, 0xFF, 0x7F,
        0x75, 0x10, 0x95, 0x01,
        0x81, 0x06,             /*       Input (Data, Var, Rel)    AC Pan */
        0xC0,                   /*     End Collection */
        0xC0,                   /*   End Collection */
        0xC0                    /* End Collection */
    };
    if (buffer == NULL || capacity < sizeof(d)) {
        return 0;
    }
    memcpy(buffer, d, sizeof(d));
    return sizeof(d);
}

size_t MmWriteInputReport(const MM_MOUSE_OUT* out, uint8_t* buffer, size_t capacity)
{
    if (out == NULL || buffer == NULL || capacity < MM_HID_INPUT_REPORT_BYTES) {
        return 0;
    }
    buffer[0] = MM_HID_INPUT_REPORT_ID;
    buffer[1] = (uint8_t)(out->Buttons & 0x1F);
    PutI16(buffer + 2, out->X);
    PutI16(buffer + 4, out->Y);
    PutI16(buffer + 6, out->Wheel);
    PutI16(buffer + 8, out->Pan);
    return MM_HID_INPUT_REPORT_BYTES;
}

size_t MmWriteFeatureReport(uint8_t wheelSelector, uint8_t panSelector, uint8_t* buffer, size_t capacity)
{
    if (buffer == NULL || capacity < MM_HID_FEATURE_REPORT_BYTES) {
        return 0;
    }
    buffer[0] = MM_HID_FEATURE_REPORT_ID;
    buffer[1] = (uint8_t)((wheelSelector ? 1 : 0) | ((panSelector ? 1 : 0) << 2));
    return MM_HID_FEATURE_REPORT_BYTES;
}

int MmReadFeatureReport(const uint8_t* data, size_t length, uint8_t* wheelSelector, uint8_t* panSelector)
{
    if (data == NULL || length < MM_HID_FEATURE_REPORT_BYTES || data[0] != MM_HID_FEATURE_REPORT_ID) {
        return 0;
    }
    /* Logical range 0..1 per field; any other value is out of range and treated as 1 (high res),
       which is what Windows asks for. */
    if (wheelSelector != NULL) {
        *wheelSelector = (uint8_t)((data[1] & 0x03) != 0);
    }
    if (panSelector != NULL) {
        *panSelector = (uint8_t)(((data[1] >> 2) & 0x03) != 0);
    }
    return 1;
}

/* ------------------------------------------------------------------------------------------- */
/* Gesture engine                                                                              */
/* ------------------------------------------------------------------------------------------- */

#define MM_FINE_LIMIT ((int64_t)MM_FINE_PER_DETENT * 4000) /* accumulator bound (far beyond use) */
#define MM_VELOCITY_LIMIT ((int64_t)MM_FINE_PER_DETENT * 2000)

void MmEngineInit(MM_ENGINE* e, const MM_SETTINGS* settings)
{
    memset(e, 0, sizeof(*e));
    if (settings != NULL) {
        e->Settings = *settings;
    } else {
        MmSettingsDefaults(&e->Settings);
    }
    MmEngineSetSettings(e, &e->Settings);
}

void MmEngineSetSettings(MM_ENGINE* e, const MM_SETTINGS* settings)
{
    MM_SETTINGS s = *settings;
    s.ScrollSpeed = (int32_t)ClampI64(s.ScrollSpeed, MM_SCROLL_SPEED_MIN, MM_SCROLL_SPEED_MAX);
    s.WheelResolution = ResolutionFrom(s.WheelResolution);
    if (s.MiddleClick > MM_MIDDLE_CLICK) {
        s.MiddleClick = MM_MIDDLE_TAP;
    }
    e->Settings = s;
    if (!s.Inertia) {
        e->Coasting = 0;
    }
}

void MmEngineSetSelectors(MM_ENGINE* e, uint8_t wheelSelector, uint8_t panSelector)
{
    e->WheelSelector = (uint8_t)(wheelSelector != 0);
    e->PanSelector = (uint8_t)(panSelector != 0);
}

void MmEngineReset(MM_ENGINE* e)
{
    MM_SETTINGS s = e->Settings;
    uint8_t w = e->WheelSelector, p = e->PanSelector;
    memset(e, 0, sizeof(*e));
    e->Settings = s;
    e->WheelSelector = w;
    e->PanSelector = p;
}

uint32_t MmEngineWheelMultiplier(const MM_ENGINE* e)
{
    return (e->Settings.HighResolution && e->WheelSelector) ? e->Settings.WheelResolution : 1u;
}

uint32_t MmEnginePanMultiplier(const MM_ENGINE* e)
{
    return (e->Settings.HighResolution && e->PanSelector) ? e->Settings.WheelResolution : 1u;
}

int MmEngineNeedsTick(const MM_ENGINE* e)
{
    return e->Coasting != 0;
}

static int InActiveArea(const MM_TOUCH* t)
{
    return t->X >= MM_ACTIVE_MIN_X && t->X <= MM_ACTIVE_MAX_X && t->Y <= MM_ACTIVE_MAX_Y && t->Size < MM_PALM_SIZE;
}

static int IsDown(uint8_t state)
{
    return state == MM_TOUCH_STATE_START || state == MM_TOUCH_STATE_DRAG;
}

/* Gain (x256) for a finger speed given in surface units per ms (x256). */
static int64_t AccelGain(int64_t speed256)
{
    if (speed256 <= MM_ACCEL_START) {
        return 256;
    }
    if (speed256 >= MM_ACCEL_FULL) {
        return MM_ACCEL_MAX;
    }
    return 256 + ((int64_t)(MM_ACCEL_MAX - 256) * (speed256 - MM_ACCEL_START)) / (MM_ACCEL_FULL - MM_ACCEL_START);
}

/* Takes whole wheel counts out of an accumulator of fine units. */
static int16_t TakeCounts(int64_t* fine, uint32_t multiplier)
{
    int64_t counts;
    if (multiplier == 0) {
        multiplier = 1;
    }
    counts = (*fine * (int64_t)multiplier) / MM_FINE_PER_DETENT; /* truncates towards zero */
    counts = ClampI64(counts, -32767, 32767);
    *fine -= (counts * MM_FINE_PER_DETENT) / (int64_t)multiplier;
    return (int16_t)counts;
}

static void StopScroll(MM_ENGINE* e)
{
    e->Scroll = MmScrollIdle;
    e->ScrollId = -1;
    e->Velocity = 0;
}

static void StopCoasting(MM_ENGINE* e)
{
    if (e->Coasting) {
        e->Coasting = 0;
        e->CoastVelocity = 0;
        e->WheelFine = 0;
        e->PanFine = 0;
    }
}

static uint8_t ReportedButtons(const MM_ENGINE* e);

static void AddClick(MM_ENGINE* e, uint8_t button, MM_MOUSE_OUT* out, int capacity, int* n)
{
    MM_MOUSE_OUT press;
    if (*n + 2 > capacity) {
        return;
    }
    memset(&press, 0, sizeof(press));
    press.Buttons = (uint8_t)(ReportedButtons(e) | button);
    out[(*n)++] = press;
    press.Buttons = ReportedButtons(e);
    out[(*n)++] = press;
    e->EmittedButtons = press.Buttons;
}

/* Output direction. Windows: positive wheel = scroll up, positive pan = scroll right. Touch y grows
   towards the user, so a finger drawn towards you scrolls down, as when a wheel is rolled towards
   you (wheel = -dy), and a finger moving right scrolls right (pan = +dx). Linux maps the axes the
   same way. Natural scrolling flips both, so the content follows the finger as on a Mac. */
static int64_t DirectionSign(const MM_ENGINE* e, MM_SCROLL_STATE axis)
{
    int64_t sign = (axis == MmScrollVertical) ? -1 : 1;
    return e->Settings.NaturalScrolling ? -sign : sign;
}

static void ScrollMove(MM_ENGINE* e, const MM_TRACK* t, uint64_t dtUs)
{
    int32_t delta = (e->Scroll == MmScrollVertical) ? t->DY : t->DX;
    int64_t speed256;
    int64_t fine;
    int64_t instant;

    if (delta == 0) {
        /* Finger resting: let the velocity fade so a slow stop does not coast. */
        e->Velocity /= 2;
        return;
    }
    speed256 = ((int64_t)AbsI32(delta) * 256 * 1000) / (int64_t)dtUs;
    fine = (int64_t)delta * MM_FINE_PER_UNIT;
    fine = (fine * AccelGain(speed256)) / 256;
    fine = (fine * e->Settings.ScrollSpeed) / 100;
    fine *= DirectionSign(e, e->Scroll);

    if (e->Scroll == MmScrollVertical) {
        e->WheelFine = ClampI64(e->WheelFine + fine, -MM_FINE_LIMIT, MM_FINE_LIMIT);
    } else {
        e->PanFine = ClampI64(e->PanFine + fine, -MM_FINE_LIMIT, MM_FINE_LIMIT);
    }
    instant = ClampI64((fine * 100000) / (int64_t)dtUs, -MM_VELOCITY_LIMIT, MM_VELOCITY_LIMIT);
    /* Opposite direction: start fresh instead of averaging through zero. */
    if ((instant < 0) != (e->Velocity < 0)) {
        e->Velocity = instant;
    } else {
        e->Velocity = (e->Velocity + instant) / 2;
    }
}

/* MM_MIDDLE_CLICK: a press made with exactly one firm finger, at the centre, is a middle click. */
static uint8_t MiddleFromPress(const MM_REPORT* r)
{
    int i;
    int firm = 0;
    int16_t x = 0;
    for (i = 0; i < r->TouchCount && i < MM_MAX_TOUCHES; i++) {
        const MM_TOUCH* t = &r->Touches[i];
        if (IsDown(t->State) && t->Size >= MM_CLICK_FIRM_SIZE && t->Size < MM_PALM_SIZE) {
            firm++;
            x = t->X;
        }
    }
    return (uint8_t)((firm == 1 && AbsI32(x - MM_TAP_CENTER_X) <= MM_CLICK_HALF_WIDTH) ? MM_BUTTON_MIDDLE : 0);
}

/* Buttons as Windows sees them: the physical ones, unless the press was turned into a middle click. */
static uint8_t ReportedButtons(const MM_ENGINE* e)
{
    return (e->PressedAs != 0 && e->PhysicalButtons != 0) ? e->PressedAs : e->PhysicalButtons;
}

int MmEngineReport(MM_ENGINE* e, const MM_REPORT* r, uint64_t nowUs, MM_MOUSE_OUT* out, int capacity)
{
    int n = 0;
    int i;
    uint64_t dtUs;
    int moving;
    uint8_t buttons;
    uint8_t click = 0;
    uint8_t seen[16];
    int usable = 0;
    int usableIds[16];
    MM_MOUSE_OUT base;

    if (e == NULL || r == NULL || out == NULL || capacity <= 0) {
        return 0;
    }
    if (capacity > MM_MAX_OUTPUTS) {
        capacity = MM_MAX_OUTPUTS;
    }

    /* Time since the previous report, bounded so a pause or a clock jump cannot explode a speed. */
    dtUs = (e->HaveReport && nowUs > e->LastReportUs) ? nowUs - e->LastReportUs : 11000;
    if (dtUs < 1000) {
        dtUs = 1000;
    }
    if (dtUs > 50000) {
        dtUs = 50000;
    }
    e->LastReportUs = nowUs;
    e->HaveReport = 1;

    /* The mouse itself moving: no scroll may start, no tap counts, coasting stops. */
    moving = (AbsI32(r->DeltaX) + AbsI32(r->DeltaY)) >= MM_POINTER_MOVING;
    if (moving) {
        e->LastPointerMoveUs = nowUs;
        e->HavePointerMove = 1;
        StopCoasting(e);
    }

    /* Physical buttons. A press ends scrolling and coasting and spoils any tap in progress. */
    buttons = (uint8_t)(r->Buttons & (MM_BUTTON_LEFT | MM_BUTTON_RIGHT));
    if (buttons & ~e->PhysicalButtons) {
        StopScroll(e);
        StopCoasting(e);
        for (i = 0; i < 16; i++) {
            e->Tracks[i].Tainted = 1;
        }
        if (e->PhysicalButtons == 0) {
            e->PressedAs = (e->Settings.MiddleClick == MM_MIDDLE_CLICK && r->Multitouch) ? MiddleFromPress(r) : 0;
        }
    }
    if (buttons == 0) {
        e->PressedAs = 0;
    }
    e->PhysicalButtons = buttons;

    if (r->Multitouch) {
        memset(seen, 0, sizeof(seen));

        /* 1. Landings and moves. */
        for (i = 0; i < r->TouchCount && i < MM_MAX_TOUCHES; i++) {
            const MM_TOUCH* t = &r->Touches[i];
            int id = t->Id & 0x0F;
            MM_TRACK* tr = &e->Tracks[id];
            if (!IsDown(t->State) || seen[id]) {
                continue; /* lifting, hovering, or a duplicate ID */
            }
            seen[id] = 1;
            if (!tr->Active) {
                memset(tr, 0, sizeof(*tr));
                tr->Active = 1;
                tr->X0 = tr->BX = tr->SX = tr->X = t->X;
                tr->Y0 = tr->BY = tr->SY = tr->Y = t->Y;
                tr->DownUs = nowUs;
                tr->Usable = (uint8_t)InActiveArea(t);
                tr->Size = t->Size;
                tr->Tainted = (uint8_t)(moving || e->PhysicalButtons != 0);
                if (tr->Usable && e->Coasting) {
                    StopCoasting(e); /* a finger landing catches the coasting scroll, like a page */
                    tr->Tainted = 1;
                }
            } else {
                int32_t travel;
                tr->DX = (int16_t)(t->X - tr->X);
                tr->DY = (int16_t)(t->Y - tr->Y);
                tr->X = t->X;
                tr->Y = t->Y;
                travel = AbsI32(tr->X - tr->X0) + AbsI32(tr->Y - tr->Y0);
                if (travel > tr->MaxTravel) {
                    tr->MaxTravel = travel;
                }
                if (travel > MM_TAP_MAX_TRAVEL) {
                    tr->Tainted = 1;
                }
                tr->Size = t->Size;
                if (t->Size >= MM_PALM_SIZE) {
                    tr->Usable = 0;
                }
            }
            if (moving) {
                /* Fingers shift a little on the shell while the mouse is pushed around; that is not
                   scrolling, so the scroll-start baseline follows them. */
                tr->Tainted = 1;
                tr->BX = tr->X;
                tr->BY = tr->Y;
            }
        }

        /* 2. Lifts: taps, the end of scrolling, coasting. */
        for (i = 0; i < 16; i++) {
            MM_TRACK* tr = &e->Tracks[i];
            if (!tr->Active || seen[i]) {
                continue;
            }
            if (e->Scroll != MmScrollIdle && e->ScrollId == i) {
                if (e->Settings.Inertia && nowUs - e->LastScrollMoveUs <= MM_INERTIA_MAX_IDLE_US &&
                    AbsI64(e->Velocity) >= MM_INERTIA_MIN_SPEED) {
                    e->Coasting = 1;
                    e->CoastAxis = e->Scroll;
                    e->CoastVelocity = e->Velocity;
                    e->LastTickUs = nowUs;
                }
                StopScroll(e);
            } else if (e->Settings.MiddleClick == MM_MIDDLE_TAP && tr->Usable && !tr->Tainted && e->PhysicalButtons == 0 &&
                       nowUs - tr->DownUs >= MM_TAP_MIN_US && nowUs - tr->DownUs <= MM_TAP_MAX_US &&
                       tr->MaxTravel <= MM_TAP_MAX_TRAVEL && AbsI32(tr->X0 - MM_TAP_CENTER_X) <= MM_TAP_HALF_WIDTH &&
                       tr->Y0 >= MM_TAP_MIN_Y && tr->Y0 <= MM_TAP_MAX_Y) {
                click = MM_BUTTON_MIDDLE;
            }
            tr->Active = 0;
        }

        /* 3. Fingers that count for gestures. Two or more at once: no taps. */
        for (i = 0; i < 16; i++) {
            if (e->Tracks[i].Active && e->Tracks[i].Usable) {
                usableIds[usable++] = i;
            }
        }
        if (usable >= 2) {
            for (i = 0; i < usable; i++) {
                e->Tracks[usableIds[i]].Tainted = 1;
            }
            if (click == MM_BUTTON_MIDDLE) {
                click = 0; /* a finger lifted while another was still on the surface */
            }
        }
        if (usable == 0) {
            e->SwipeDone = 0;
        }

        /* 4. Two-finger horizontal swipe = Back / Forward. */
        if (usable == 2 && e->Scroll == MmScrollIdle && !e->SwipeDone && e->Settings.SwipeNavigation) {
            MM_TRACK* a = &e->Tracks[usableIds[0]];
            MM_TRACK* b = &e->Tracks[usableIds[1]];
            if (e->SwipeStartUs == 0 || nowUs - e->SwipeStartUs > MM_SWIPE_MAX_US || moving) {
                /* Start (or restart, after resting too long or moving the mouse) the swipe window. */
                e->SwipeStartUs = nowUs ? nowUs : 1;
                a->SX = a->X; a->SY = a->Y;
                b->SX = b->X; b->SY = b->Y;
            } else {
                int32_t adx = a->X - a->SX, ady = a->Y - a->SY;
                int32_t bdx = b->X - b->SX, bdy = b->Y - b->SY;
                if (((adx > 0 && bdx > 0) || (adx < 0 && bdx < 0)) && AbsI32(adx) > 2 * AbsI32(ady) &&
                    AbsI32(bdx) > 2 * AbsI32(bdy) && (AbsI32(adx) + AbsI32(bdx)) / 2 >= MM_SWIPE_TRAVEL) {
                    /* Fingers moving right drag the previous page in: Back. Left: Forward. */
                    click = (uint8_t)(adx > 0 ? MM_BUTTON_BACK : MM_BUTTON_FORWARD);
                    e->SwipeDone = 1;
                    e->SwipeStartUs = 0;
                }
            }
        } else if (usable != 2) {
            e->SwipeStartUs = 0;
        }

        /* 5. One-finger scrolling. */
        if (e->Scroll == MmScrollIdle) {
            int quiet = !e->HavePointerMove || nowUs - e->LastPointerMoveUs >= MM_POINTER_QUIET_US;
            if (usable == 1 && !e->SwipeDone && e->PhysicalButtons == 0 && quiet) {
                MM_TRACK* t = &e->Tracks[usableIds[0]];
                int32_t dx = t->X - t->BX, dy = t->Y - t->BY;
                if (AbsI32(dx) + AbsI32(dy) >= MM_SCROLL_START_TRAVEL) {
                    e->Scroll = (e->Settings.HorizontalScroll && AbsI32(dx) > 2 * AbsI32(dy)) ? MmScrollHorizontal
                                                                                             : MmScrollVertical;
                    e->ScrollId = (int16_t)usableIds[0];
                    e->Velocity = 0;
                    e->WheelFine = 0;
                    e->PanFine = 0;
                    e->LastScrollMoveUs = nowUs;
                    t->Tainted = 1;
                }
            }
        } else if (e->ScrollId >= 0 && e->ScrollId < 16 && e->Tracks[e->ScrollId].Active) {
            MM_TRACK* t = &e->Tracks[e->ScrollId];
            if ((e->Scroll == MmScrollVertical ? t->DY : t->DX) != 0) {
                e->LastScrollMoveUs = nowUs;
            }
            ScrollMove(e, t, dtUs);
        }

        for (i = 0; i < 16; i++) {
            e->Tracks[i].DX = 0;
            e->Tracks[i].DY = 0;
        }
    }

    /* The report for Windows: buttons, motion, and any whole wheel counts. */
    memset(&base, 0, sizeof(base));
    base.Buttons = ReportedButtons(e);
    base.X = ClampI16(r->DeltaX);
    base.Y = ClampI16(r->DeltaY);
    if (!e->Coasting) {
        base.Wheel = TakeCounts(&e->WheelFine, MmEngineWheelMultiplier(e));
        base.Pan = TakeCounts(&e->PanFine, MmEnginePanMultiplier(e));
    }
    if (base.X != 0 || base.Y != 0 || base.Wheel != 0 || base.Pan != 0 || base.Buttons != e->EmittedButtons) {
        out[n++] = base;
        e->EmittedButtons = base.Buttons;
    }
    if (click != 0) {
        AddClick(e, click, out, capacity, &n);
    }
    return n;
}

int MmEngineTick(MM_ENGINE* e, uint64_t nowUs, MM_MOUSE_OUT* out, int capacity, uint32_t* nextTickUs)
{
    int n = 0;
    uint64_t dt;
    int64_t fine;
    MM_MOUSE_OUT report;

    if (nextTickUs != NULL) {
        *nextTickUs = 0;
    }
    if (e == NULL || out == NULL || capacity <= 0 || !e->Coasting) {
        return 0;
    }
    if (!e->Settings.Inertia) {
        StopCoasting(e);
        return 0;
    }
    dt = nowUs > e->LastTickUs ? nowUs - e->LastTickUs : 0;
    if (dt > 100000) {
        dt = 100000; /* a late timer must not dump a large jump */
    }
    e->LastTickUs = nowUs;

    fine = (e->CoastVelocity * (int64_t)dt) / 100000;
    if (e->CoastAxis == MmScrollVertical) {
        e->WheelFine = ClampI64(e->WheelFine + fine, -MM_FINE_LIMIT, MM_FINE_LIMIT);
    } else {
        e->PanFine = ClampI64(e->PanFine + fine, -MM_FINE_LIMIT, MM_FINE_LIMIT);
    }
    /* Exponential decay: lose MM_INERTIA_DECAY_PER_MS per mille of the speed per millisecond. */
    e->CoastVelocity -= (e->CoastVelocity * MM_INERTIA_DECAY_PER_MS * (int64_t)dt) / 1000000;

    memset(&report, 0, sizeof(report));
    report.Buttons = ReportedButtons(e);
    report.Wheel = TakeCounts(&e->WheelFine, MmEngineWheelMultiplier(e));
    report.Pan = TakeCounts(&e->PanFine, MmEnginePanMultiplier(e));
    if (report.Wheel != 0 || report.Pan != 0) {
        out[n++] = report;
        e->EmittedButtons = report.Buttons;
    }

    if (AbsI64(e->CoastVelocity) < MM_INERTIA_STOP_SPEED) {
        StopCoasting(e);
    } else if (nextTickUs != NULL) {
        *nextTickUs = MM_INERTIA_TICK_US;
    }
    return n;
}

/* ------------------------------------------------------------------------------------------- */
/* Output queue                                                                                */
/* ------------------------------------------------------------------------------------------- */

void MmQueueInit(MM_OUT_QUEUE* q)
{
    memset(q, 0, sizeof(*q));
}

static int AddFits(int16_t a, int16_t b)
{
    int32_t s = (int32_t)a + (int32_t)b;
    return s >= -32767 && s <= 32767;
}

void MmQueuePush(MM_OUT_QUEUE* q, const MM_MOUSE_OUT* report)
{
    if (q->Count == MM_QUEUE_SLOTS) {
        MM_MOUSE_OUT* last = &q->Slots[(q->Head + q->Count - 1) % MM_QUEUE_SLOTS];
        if (last->Buttons == report->Buttons && AddFits(last->X, report->X) && AddFits(last->Y, report->Y) &&
            AddFits(last->Wheel, report->Wheel) && AddFits(last->Pan, report->Pan)) {
            last->X = (int16_t)(last->X + report->X);
            last->Y = (int16_t)(last->Y + report->Y);
            last->Wheel = (int16_t)(last->Wheel + report->Wheel);
            last->Pan = (int16_t)(last->Pan + report->Pan);
            q->Merged++;
            return;
        }
        q->Head = (q->Head + 1) % MM_QUEUE_SLOTS; /* drop the oldest */
        q->Count--;
        q->Merged++;
    }
    q->Slots[(q->Head + q->Count) % MM_QUEUE_SLOTS] = *report;
    q->Count++;
}

int MmQueuePop(MM_OUT_QUEUE* q, MM_MOUSE_OUT* report)
{
    if (q->Count == 0) {
        return 0;
    }
    *report = q->Slots[q->Head];
    q->Head = (q->Head + 1) % MM_QUEUE_SLOTS;
    q->Count--;
    return 1;
}
