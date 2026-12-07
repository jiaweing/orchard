/*
 * Unit tests for drivers/keyboard/src/FnRemap.c, the code the Orchard keyboard driver uses to find the
 * Fn/globe bit and rewrite keyboard reports. Plain C, no hardware: build and run with
 *     pwsh drivers/keyboard/build.ps1 -Test
 *
 * The Magic Keyboard A3203 (USB-C 2024, PID 0x0320) descriptor below is rebuilt from the published
 * capability dump of its MI_01 interface (mtoof/OpenMagicKeyboard docs/hid-findings.md, MIT): report ID 1
 * is 10 bytes, modifiers E0-E7, a six-byte key array 0x00-0xFF at data bit 16, Fn = page 0x00FF usage 3
 * at data bit 65 (wire byte 9, mask 0x02), plus Consumer 0xB8 / 0x40 / 0x19E buttons; consumer report
 * 0x52 and vendor report 0x3F (64 bytes) live in their own collections. The real descriptor is read
 * from the keyboard at run time; these tests check the parser against that published layout.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "../src/FnRemap.h"

static int g_failures = 0;
static int g_checks = 0;
static const char* g_test = "";

#define CHECK(cond)                                                                                     \
    do {                                                                                                \
        g_checks++;                                                                                     \
        if (!(cond)) {                                                                                  \
            g_failures++;                                                                               \
            printf("  FAIL %s (line %d): %s\n", g_test, __LINE__, #cond);                               \
        }                                                                                               \
    } while (0)

#define CHECK_EQ(a, b)                                                                                  \
    do {                                                                                                \
        unsigned long long _a = (unsigned long long)(a), _b = (unsigned long long)(b);                  \
        g_checks++;                                                                                     \
        if (_a != _b) {                                                                                 \
            g_failures++;                                                                               \
            printf("  FAIL %s (line %d): %s == %s (0x%llX != 0x%llX)\n", g_test, __LINE__, #a, #b, _a, _b); \
        }                                                                                               \
    } while (0)

#define TEST(name) static void name(void)
#define RUN(name)                                                                                       \
    do {                                                                                                \
        int before = g_failures;                                                                        \
        g_test = #name;                                                                                 \
        name();                                                                                         \
        printf("%s %s\n", g_failures == before ? "pass" : "FAIL", #name);                               \
    } while (0)

/* --------------------------------------------------------------------------------------------- */
/* Descriptors                                                                                   */
/* --------------------------------------------------------------------------------------------- */

static const uint8_t kMagicKeyboard0320[] = {
    0x05, 0x01,       /* Usage Page (Generic Desktop) */
    0x09, 0x06,       /* Usage (Keyboard) */
    0xA1, 0x01,       /* Collection (Application) */
    0x85, 0x01,       /*   Report ID (1) */
    0x05, 0x07,       /*   Usage Page (Keyboard) */
    0x19, 0xE0,       /*   Usage Minimum (Left Control) */
    0x29, 0xE7,       /*   Usage Maximum (Right GUI) */
    0x15, 0x00,       /*   Logical Minimum (0) */
    0x25, 0x01,       /*   Logical Maximum (1) */
    0x75, 0x01,       /*   Report Size (1) */
    0x95, 0x08,       /*   Report Count (8) */
    0x81, 0x02,       /*   Input (Data,Var,Abs)          data bits 0-7 */
    0x95, 0x01,       /*   Report Count (1) */
    0x75, 0x08,       /*   Report Size (8) */
    0x81, 0x01,       /*   Input (Const)                 bits 8-15 */
    0x95, 0x05,       /*   Report Count (5) */
    0x75, 0x01,       /*   Report Size (1) */
    0x05, 0x08,       /*   Usage Page (LEDs) */
    0x19, 0x01,       /*   Usage Minimum (Num Lock) */
    0x29, 0x05,       /*   Usage Maximum (Kana) */
    0x91, 0x02,       /*   Output (Data,Var,Abs) */
    0x95, 0x01,       /*   Report Count (1) */
    0x75, 0x03,       /*   Report Size (3) */
    0x91, 0x01,       /*   Output (Const) */
    0x95, 0x06,       /*   Report Count (6) */
    0x75, 0x08,       /*   Report Size (8) */
    0x15, 0x00,       /*   Logical Minimum (0) */
    0x26, 0xFF, 0x00, /*   Logical Maximum (255) */
    0x05, 0x07,       /*   Usage Page (Keyboard) */
    0x19, 0x00,       /*   Usage Minimum (0) */
    0x2A, 0xFF, 0x00, /*   Usage Maximum (255) */
    0x81, 0x00,       /*   Input (Data,Array,Abs)        bits 16-63 */
    0x75, 0x01,       /*   Report Size (1) */
    0x95, 0x01,       /*   Report Count (1) */
    0x15, 0x00,       /*   Logical Minimum (0) */
    0x25, 0x01,       /*   Logical Maximum (1) */
    0x05, 0x0C,       /*   Usage Page (Consumer) */
    0x09, 0xB8,       /*   Usage (Eject) */
    0x81, 0x02,       /*   Input (Data,Var,Abs)          bit 64 */
    0x06, 0xFF, 0x00, /*   Usage Page (0x00FF, Apple) */
    0x09, 0x03,       /*   Usage (3, Fn) */
    0x81, 0x02,       /*   Input (Data,Var,Abs)          bit 65 */
    0x05, 0x0C,       /*   Usage Page (Consumer) */
    0x0A, 0x9E, 0x01, /*   Usage (AL Terminal Lock) */
    0x81, 0x02,       /*   Input                         bit 66 */
    0x09, 0x40,       /*   Usage (Menu) */
    0x81, 0x02,       /*   Input                         bit 67 */
    0x95, 0x04,       /*   Report Count (4) */
    0x81, 0x01,       /*   Input (Const)                 bits 68-71 */
    0xC0,             /* End Collection */

    0x05, 0x0C,       /* Usage Page (Consumer) */
    0x09, 0x01,       /* Usage (Consumer Control) */
    0xA1, 0x01,       /* Collection (Application) */
    0x85, 0x52,       /*   Report ID (0x52) */
    0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x01,
    0x09, 0xCD, 0x81, 0x02, /* Play/Pause */
    0x09, 0xB3, 0x81, 0x02, /* Fast Forward */
    0x09, 0xB4, 0x81, 0x02, /* Rewind */
    0x09, 0xB5, 0x81, 0x02, /* Next */
    0x09, 0xB6, 0x81, 0x02, /* Previous */
    0x95, 0x03, 0x81, 0x01,
    0x85, 0x09,       /*   Report ID (9) */
    0x06, 0x01, 0xFF, /*   Usage Page (0xFF01) */
    0x09, 0x0B,       /*   Usage (0x0B) */
    0x75, 0x08, 0x95, 0x03, 0x26, 0xFF, 0x00,
    0xB1, 0x02,       /*   Feature (Data,Var,Abs) */
    0xC0,

    0x06, 0x00, 0xFF, /* Usage Page (0xFF00) */
    0x09, 0x06,       /* Usage (6) */
    0xA1, 0x01,       /* Collection (Application) */
    0x85, 0x3F,       /*   Report ID (0x3F) */
    0x09, 0x06, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x40,
    0x81, 0x22,       /*   Input (Data,Var,Abs,NoPref) 64 bytes */
    0xC0,
};

/* Same keyboard report, but Fn declared with a 4-byte usage on page 0xFF01 (2021 BLE firmware style),
   inside Push/Pop, and the key array ending at 0x65 like many boot keyboards (F24 not reachable). */
static const uint8_t kFnFF01NoF24[] = {
    0x05, 0x01, 0x09, 0x06, 0xA1, 0x01,
    0x85, 0x01,
    0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02,
    0x95, 0x01, 0x75, 0x08, 0x81, 0x01,
    0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25, 0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x81, 0x00,
    0xA4,                         /* Push */
    0x75, 0x01, 0x95, 0x01, 0x15, 0x00, 0x25, 0x01,
    0x0B, 0x03, 0x00, 0x01, 0xFF, /* Usage (0xFF010003) */
    0x81, 0x02,                   /* bit 64 */
    0xB4,                         /* Pop: Report Size 8 again */
    0x95, 0x01, 0x81, 0x01,       /* 8 constant bits 65-72 (only 1 bit wide if Pop failed) */
    0xC0,
};

/* No report IDs at all, one-bit-per-key (NKRO) bitmap 0x00-0x7F, Fn at the end. */
static const uint8_t kNkroNoIds[] = {
    0x05, 0x01, 0x09, 0x06, 0xA1, 0x01,
    0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02,
    0x19, 0x00, 0x29, 0x7F, 0x95, 0x80, 0x81, 0x02, /* bits 8-135 */
    0x06, 0x00, 0xFF, 0x09, 0x03, 0x95, 0x01, 0x81, 0x02, /* bit 136 = Fn (page 0xFF00) */
    0x95, 0x07, 0x81, 0x01,
    0xC0,
};

/* Aluminium Apple Wireless Keyboard style: Fn in its own vendor report 0x11, no modifiers there. */
static const uint8_t kSeparateFnReport[] = {
    0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01,
    0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02,
    0x95, 0x06, 0x75, 0x08, 0x26, 0xFF, 0x00, 0x19, 0x00, 0x2A, 0xFF, 0x00, 0x81, 0x00,
    0xC0,
    0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x11,
    0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x01, 0x09, 0x03, 0x81, 0x02, 0x95, 0x07, 0x81, 0x01,
    0xC0,
};

/* The A3203's real Bluetooth report descriptor (189 bytes), byte for byte as Windows' Bluetooth stack
   cached it from the keyboard's SDP record (HIDDescriptorList, attribute 0x0206) on the build PC. The
   same bytes are published by mtoof/OpenMagicKeyboard (tools/DriverTests/main.cpp, MIT). Report 1 has
   the USB layout (Fn = wire byte 9, mask 0x02), but Fn is on page 0xFF01, byte 2 is a constant field
   that also names usage FF00:0003, the key array stops at 0x65, and report 0x90 is the battery. */
static const uint8_t kMagicKeyboard0320Bluetooth[] = {
    0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x05, 0x07, 0x15, 0x00, 0x25, 0x01, 0x19, 0xE0,
    0x29, 0xE7, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02, 0x95, 0x05, 0x75, 0x01, 0x05, 0x08, 0x19, 0x01,
    0x29, 0x05, 0x91, 0x02, 0x95, 0x01, 0x75, 0x03, 0x91, 0x03, 0x95, 0x08, 0x75, 0x01, 0x15, 0x00,
    0x25, 0x01, 0x06, 0x00, 0xFF, 0x09, 0x03, 0x81, 0x03, 0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25,
    0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x81, 0x00, 0x95, 0x01, 0x75, 0x01, 0x15, 0x00, 0x25,
    0x01, 0x05, 0x0C, 0x09, 0x00, 0x81, 0x01, 0x95, 0x01, 0x75, 0x01, 0x06, 0x01, 0xFF, 0x09, 0x03,
    0x81, 0x02, 0x05, 0x0C, 0x09, 0x00, 0x95, 0x01, 0x75, 0x01, 0x81, 0x01, 0x0A, 0x9E, 0x01, 0x95,
    0x01, 0x75, 0x01, 0x81, 0x02, 0x95, 0x01, 0x75, 0x04, 0x81, 0x03, 0x06, 0x02, 0xFF, 0x09, 0x55,
    0x85, 0x55, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x40, 0xB1, 0xA2, 0xC0, 0x06, 0x00,
    0xFF, 0x09, 0x14, 0xA1, 0x01, 0x85, 0x90, 0x05, 0x84, 0x75, 0x01, 0x95, 0x03, 0x15, 0x00, 0x25,
    0x01, 0x09, 0x61, 0x05, 0x85, 0x09, 0x44, 0x09, 0x46, 0x81, 0x02, 0x95, 0x05, 0x81, 0x01, 0x75,
    0x08, 0x95, 0x01, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x09, 0x65, 0x81, 0x02, 0xC0,
};

/* The descriptor the A3203 itself returned on the user's PC on 4 December 2026 (207 bytes), as the
   driver saved it in OrchardReportDescriptor. Report 1: modifiers (bits 0-7), constant byte, key array
   (bits 16-63), Consumer Eject (bit 64), Fn FF:0003 (bit 65), Consumer Menu 0x40 (bit 66), AL 0x19E
   (bit 67), 4 constant bits. Same as the published layout except Menu and 0x19E swap places. */
static const uint8_t kMagicKeyboard0320Real[] = {
    0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00,
    0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02, 0x95, 0x01, 0x75, 0x08, 0x81, 0x01, 0x95, 0x05,
    0x75, 0x01, 0x05, 0x08, 0x19, 0x01, 0x29, 0x05, 0x91, 0x02, 0x95, 0x01, 0x75, 0x03, 0x91, 0x01,
    0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x05, 0x07, 0x19, 0x00, 0x29, 0xFF, 0x81,
    0x00, 0x05, 0x0C, 0x75, 0x01, 0x95, 0x01, 0x09, 0xB8, 0x15, 0x00, 0x25, 0x01, 0x81, 0x02, 0x05,
    0xFF, 0x09, 0x03, 0x75, 0x01, 0x95, 0x01, 0x81, 0x02, 0x05, 0x0C, 0x09, 0x40, 0x75, 0x01, 0x95,
    0x01, 0x81, 0x02, 0x0A, 0x9E, 0x01, 0x75, 0x01, 0x95, 0x01, 0x81, 0x02, 0x75, 0x04, 0x95, 0x01,
    0x81, 0x03, 0xC0, 0x05, 0x0C, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x52, 0x15, 0x00, 0x25, 0x01, 0x75,
    0x01, 0x95, 0x01, 0x09, 0xCD, 0x81, 0x02, 0x09, 0xB3, 0x81, 0x02, 0x09, 0xB4, 0x81, 0x02, 0x09,
    0xB5, 0x81, 0x02, 0x09, 0xB6, 0x81, 0x02, 0x81, 0x01, 0x81, 0x01, 0x81, 0x01, 0x85, 0x09, 0x15,
    0x00, 0x25, 0x01, 0x75, 0x08, 0x95, 0x01, 0x06, 0x01, 0xFF, 0x09, 0x0B, 0xB1, 0x02, 0x75, 0x08,
    0x95, 0x02, 0xB1, 0x01, 0xC0, 0x06, 0x00, 0xFF, 0x09, 0x06, 0xA1, 0x01, 0x06, 0x00, 0xFF, 0x09,
    0x06, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x40, 0x85, 0x3F, 0x81, 0x22, 0xC0,
};

/* --------------------------------------------------------------------------------------------- */
/* Helpers                                                                                       */
/* --------------------------------------------------------------------------------------------- */

static FNREMAP_LAYOUT Parse0320(void)
{
    FNREMAP_LAYOUT layout;
    int ok = FnRemapParseDescriptor(kMagicKeyboard0320, sizeof(kMagicKeyboard0320), &layout);
    CHECK(ok == 1);
    return layout;
}

/* Report ID 1: [1][mods][0][k1..k6][buttons]; buttons bit 1 = Fn. */
static void MakeReport(uint8_t* r, uint8_t mods, const uint8_t* keys, int nkeys, int fn)
{
    int i;
    memset(r, 0, 10);
    r[0] = 0x01;
    r[1] = mods;
    for (i = 0; i < nkeys && i < 6; i++) {
        r[3 + i] = keys[i];
    }
    r[9] = (uint8_t)(fn ? 0x02 : 0x00);
}

static uint32_t g_rand = 0x12345678u;
static uint32_t NextRand(void)
{
    g_rand = g_rand * 1664525u + 1013904223u;
    return g_rand >> 8;
}

/* --------------------------------------------------------------------------------------------- */
/* Tests                                                                                         */
/* --------------------------------------------------------------------------------------------- */

TEST(Parse_MagicKeyboard0320_Layout)
{
    FNREMAP_LAYOUT l = Parse0320();
    CHECK_EQ(l.Valid, 1);
    CHECK_EQ(l.UsesReportIds, 1);
    CHECK_EQ(l.ReportId, 1);
    CHECK_EQ(l.ReportBits, 72);
    CHECK_EQ(l.FnUsage, 0x00FF0003u);
    CHECK_EQ(l.FnBit, 65);
    CHECK_EQ(l.FnSize, 1);
    CHECK_EQ(l.LeftCtrlBit, 0);
    CHECK_EQ(l.F24Kind, FnRemapF24Array);
    CHECK_EQ(l.ArrayBit, 16);
    CHECK_EQ(l.ArrayElementBits, 8);
    CHECK_EQ(l.ArrayCount, 6);
    CHECK_EQ(l.ArrayF24Value, 0x73);
    CHECK_EQ(l.ArrayEmptyValue, 0);
    CHECK_EQ(l.ArrayHasRollover, 1);
    CHECK_EQ(l.ArrayRolloverValue, 1);
    CHECK_EQ(l.MaxInputReportBytes, 65); /* vendor report 0x3F: ID + 64 bytes */
}

TEST(LeftCtrl_FnAlone_SetsLeftCtrl)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t r[10];
    MakeReport(r, 0, NULL, 0, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 1);
    CHECK_EQ(r[1], 0x01);
    CHECK_EQ(r[9], 0x00); /* the vendor Fn bit is cleared: kbdhid cannot translate it (see FnRemap.h) */
}

TEST(LeftCtrl_FnPlusK_IsCtrlK)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t k = 0x0E; /* K */
    uint8_t r[10];
    MakeReport(r, 0, &k, 1, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 1);
    CHECK_EQ(r[1], 0x01);
    CHECK_EQ(r[3], 0x0E);
}

TEST(LeftCtrl_FnUp_ReportUnchanged)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t k = 0x0E;
    uint8_t r[10], copy[10];
    MakeReport(r, 0x02 /* Left Shift */, &k, 1, 0);
    memcpy(copy, r, sizeof(r));
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 0);
    CHECK(memcmp(r, copy, sizeof(r)) == 0);
}

TEST(LeftCtrl_RealLeftCtrlHeld_OnlyFnCleared)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t r[10];
    MakeReport(r, 0x01, NULL, 0, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 1);
    CHECK_EQ(r[1], 0x01);
    CHECK_EQ(r[9], 0x00);
}

TEST(LeftCtrl_OtherModifiersKept)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t r[10];
    MakeReport(r, 0xF6 /* every modifier but Left Ctrl and Left Alt... */, NULL, 0, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 1);
    CHECK_EQ(r[1], 0xF7);
}

/* Windows tracks key state from successive reports. Simulate what it would see. */
TEST(LeftCtrl_ReleaseSequences_NoStuckCtrl)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t k = 0x0E, a = 0x04;
    uint8_t both[2] = { 0x0E, 0x04 };
    uint8_t r[10];

    /* Fn down, K down, Fn+K released in the SAME report. */
    MakeReport(r, 0, NULL, 0, 1); FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1] & 1, 1);
    MakeReport(r, 0, &k, 1, 1);   FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1] & 1, 1);
    MakeReport(r, 0, NULL, 0, 0); FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1] & 1, 0); CHECK_EQ(r[3], 0);

    /* Fn released first while K is still held. */
    MakeReport(r, 0, &k, 1, 1);   FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1] & 1, 1);
    MakeReport(r, 0, &k, 1, 0);   FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1] & 1, 0); CHECK_EQ(r[3], 0x0E);
    MakeReport(r, 0, NULL, 0, 0); FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1], 0);

    /* Fn + two keys, everything released at once, with Shift held across. */
    MakeReport(r, 0x02, both, 2, 1); FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1], 0x03);
    MakeReport(r, 0x02, &a, 1, 1);   FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1], 0x03);
    MakeReport(r, 0x02, NULL, 0, 0); FnRemapApply(&l, FnRemapLeftCtrl, r, 10); CHECK_EQ(r[1], 0x02);
}

TEST(OtherReports_PassThroughByteForByte)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t consumer[2] = { 0x52, 0xFF };
    uint8_t vendor[65];
    uint8_t copy[65];
    int i;
    for (i = 0; i < 65; i++) {
        vendor[i] = (uint8_t)(0xFF - i);
    }
    vendor[0] = 0x3F;
    memcpy(copy, vendor, sizeof(vendor));
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, consumer, sizeof(consumer)), 0);
    CHECK_EQ(consumer[1], 0xFF);
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, vendor, sizeof(vendor)), 0);
    CHECK(memcmp(vendor, copy, sizeof(vendor)) == 0);
}

TEST(ShortOrEmptyReports_Untouched)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t r[10];
    MakeReport(r, 0, NULL, 0, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, 9), 0); /* one byte short */
    CHECK_EQ(r[1], 0);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, 0), 0);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, NULL, 10), 0);
    CHECK_EQ(FnRemapApply(NULL, FnRemapLeftCtrl, r, 10), 0);
}

/* None: globe adds nothing, but its Fn bit is still taken out (1.4.0.0); without globe nothing changes. */
TEST(ModeNone_OnlyClearsFn)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t k = 0x0E;
    uint8_t r[10], copy[10];
    MakeReport(r, 0x02, &k, 1, 1);
    memcpy(copy, r, 10);
    copy[9] = 0;
    CHECK_EQ(FnRemapApply(&l, FnRemapNone, r, 10), 1);
    CHECK(memcmp(r, copy, 10) == 0);
    MakeReport(r, 0x02, &k, 1, 0);
    memcpy(copy, r, 10);
    CHECK_EQ(FnRemapApply(&l, FnRemapNone, r, 10), 0);
    CHECK(memcmp(r, copy, 10) == 0);
}

TEST(F24_FnAlone_AddsF24ToArray)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t r[10];
    MakeReport(r, 0, NULL, 0, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, r, 10), 1);
    CHECK_EQ(r[1], 0);    /* no Ctrl in F24 mode */
    CHECK_EQ(r[3], 0x73);
}

TEST(F24_UsesFirstFreeSlot_AndKeepsKeys)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t keys[3] = { 0x04, 0x05, 0x06 };
    uint8_t r[10];
    MakeReport(r, 0x08, keys, 3, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, r, 10), 1);
    CHECK_EQ(r[1], 0x08);
    CHECK_EQ(r[3], 0x04);
    CHECK_EQ(r[4], 0x05);
    CHECK_EQ(r[5], 0x06);
    CHECK_EQ(r[6], 0x73);
    CHECK_EQ(r[7], 0x00);
}

TEST(F24_FullArrayOrRollover_OnlyFnCleared)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t six[6] = { 4, 5, 6, 7, 8, 9 };
    uint8_t roll[6] = { 1, 1, 1, 1, 1, 1 };
    uint8_t r[10], copy[10];
    MakeReport(r, 0, six, 6, 1);
    memcpy(copy, r, 10);
    copy[9] = 0;
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, r, 10), 1);
    CHECK(memcmp(r, copy, 10) == 0);
    MakeReport(r, 0, roll, 6, 1);
    memcpy(copy, r, 10);
    copy[9] = 0;
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, r, 10), 1);
    CHECK(memcmp(r, copy, 10) == 0);
}

TEST(F24_Release_RemovesF24)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint8_t k = 0x0E;
    uint8_t r[10];
    MakeReport(r, 0, &k, 1, 1); FnRemapApply(&l, FnRemapF24, r, 10); CHECK_EQ(r[4], 0x73);
    MakeReport(r, 0, NULL, 0, 0); FnRemapApply(&l, FnRemapF24, r, 10);
    CHECK_EQ(r[3], 0); CHECK_EQ(r[4], 0);
}

/* The key array a report should have after the driver: the lock key's Delete goes first into the first free
   slot (1.6.0.0), then F24; a key already there is not added twice; rollover is left alone. */
static void ExpectedArray(const uint8_t* before, int fn, int lock, FNREMAP_MODE m, uint8_t* out)
{
    int j, roll = 0;
    memcpy(out, before + 3, 6);
    for (j = 0; j < 6; j++) {
        if (out[j] == 0x01) roll = 1;
    }
    if (roll) {
        return;
    }
    if (lock && FNREMAP_LOCK_DELETE(m) && memchr(out, 0x4C, 6) == NULL) {
        uint8_t* slot = (uint8_t*)memchr(out, 0x00, 6);
        if (slot != NULL) *slot = 0x4C;
    }
    if (fn && FNREMAP_FN_MODE(m) == FnRemapF24 && memchr(out, 0x73, 6) == NULL) {
        uint8_t* slot = (uint8_t*)memchr(out, 0x00, 6);
        if (slot != NULL) *slot = 0x73;
    }
}

/* Every modifier/button byte pair and random key arrays, in every mode: only the mapped keys change, and the
   Fn and lock bits (published layout: bit 65 = 0x02, bit 66 = 0x04) never go up. */
TEST(Property_OnlyMappedBitChanges)
{
    FNREMAP_LAYOUT l = Parse0320();
    uint32_t mods, buttons;
    int mi;
    static const FNREMAP_MODE modes[6] = {
        FnRemapLeftCtrl, FnRemapF24, FnRemapNone,
        FNREMAP_MAKE_MODE(FnRemapLeftCtrl, 1), FNREMAP_MAKE_MODE(FnRemapF24, 1), FNREMAP_MAKE_MODE(FnRemapNone, 1)
    };
    CHECK_EQ(l.HasLock, 1);
    CHECK_EQ(l.LockBit, 66);
    for (mods = 0; mods < 256; mods++) {
        for (buttons = 0; buttons < 256; buttons++) {
            uint8_t r[10], before[10], arr[6];
            int fn = (buttons & 0x02) != 0;
            int lock = (buttons & 0x04) != 0;
            int j;
            r[0] = 1;
            r[1] = (uint8_t)mods;
            r[2] = (uint8_t)NextRand();
            for (j = 3; j < 9; j++) {
                uint32_t x = NextRand() % 4;
                r[j] = (uint8_t)(x == 0 ? 0 : NextRand());
            }
            r[9] = (uint8_t)buttons;
            memcpy(before, r, 10);

            for (mi = 0; mi < 6; mi++) {
                FNREMAP_MODE m = modes[mi];
                memcpy(r, before, 10);
                CHECK_EQ(FnRemapApply(&l, m, r, 10), (fn || lock) ? 1 : 0);
                CHECK(r[0] == 1);
                CHECK(r[1] == (uint8_t)(before[1] | ((fn && FNREMAP_FN_MODE(m) == FnRemapLeftCtrl) ? 1 : 0)));
                CHECK(r[2] == before[2]);
                CHECK(r[9] == (uint8_t)(before[9] & ~0x06)); /* Fn and lock never go up; Eject, Menu untouched */
                ExpectedArray(before, fn, lock, m, arr);
                CHECK(memcmp(r + 3, arr, 6) == 0);
                for (j = 3; j < 9; j++) {
                    CHECK(r[j] == before[j] || (before[j] == 0x00 && (r[j] == 0x73 || r[j] == 0x4C)));
                }
            }
        }
    }
}

TEST(Parse_FF01FourByteUsage_PushPop_NoF24)
{
    FNREMAP_LAYOUT l;
    uint8_t r[11] = { 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0x01, 0 };
    CHECK_EQ(FnRemapParseDescriptor(kFnFF01NoF24, sizeof(kFnFF01NoF24), &l), 1);
    CHECK_EQ(l.FnUsage, 0xFF010003u);
    CHECK_EQ(l.FnBit, 64);
    CHECK_EQ(l.ReportBits, 73); /* Pop restored Report Size 8 for the padding item */
    CHECK_EQ(l.MaxInputReportBytes, 11);
    CHECK_EQ(l.F24Kind, FnRemapF24Unavailable);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, 11), 1);
    CHECK_EQ(r[1], 1);
    r[1] = 0;
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, r, 11), 0); /* no place for F24: pass through */
    CHECK_EQ(r[1], 0);
}

TEST(Parse_NkroBitmapWithoutReportIds)
{
    FNREMAP_LAYOUT l;
    uint8_t r[18];
    CHECK_EQ(FnRemapParseDescriptor(kNkroNoIds, sizeof(kNkroNoIds), &l), 1);
    CHECK_EQ(l.UsesReportIds, 0);
    CHECK_EQ(l.FnUsage, 0xFF000003u);
    CHECK_EQ(l.FnBit, 136);
    CHECK_EQ(l.F24Kind, FnRemapF24Bitmap);
    CHECK_EQ(l.F24Bit, 8 + 0x73);
    CHECK_EQ(l.MaxInputReportBytes, 18);
    memset(r, 0, sizeof(r));
    r[17] = 0x01; /* Fn */
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, r, sizeof(r)), 1);
    CHECK_EQ(r[(8 + 0x73) / 8], 1u << ((8 + 0x73) % 8));
    memset(r, 0, sizeof(r));
    r[17] = 0x01;
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 1);
    CHECK_EQ(r[0], 0x01);
}

TEST(Parse_FnInSeparateReport_NotRemapped)
{
    FNREMAP_LAYOUT l;
    uint8_t fnReport[2] = { 0x11, 0x01 };
    CHECK_EQ(FnRemapParseDescriptor(kSeparateFnReport, sizeof(kSeparateFnReport), &l), 0);
    CHECK_EQ(l.Valid, 0);
    CHECK(l.MaxInputReportBytes >= 8);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, fnReport, 2), 0);
    CHECK_EQ(fnReport[1], 0x01);
}

TEST(Parse_Malformed_Rejected)
{
    FNREMAP_LAYOUT l;
    static const uint8_t truncated[] = { 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x26, 0xFF };
    static const uint8_t popWithoutPush[] = { 0x05, 0x01, 0xB4, 0x09, 0x06 };
    static const uint8_t reportIdZero[] = { 0x05, 0x01, 0x85, 0x00 };
    static const uint8_t hugeReportSize[] = { 0x75, 0xFF, 0x95, 0x01, 0x09, 0x01, 0x81, 0x02 };
    static const uint8_t longItemTruncated[] = { 0xFE, 0x10, 0x00, 0x01 };
    /* Report Count 0xFFFFFFFF on a variable keyboard field: must be rejected quickly, not looped. */
    static const uint8_t hugeReportCount[] = { 0x05, 0x07, 0x19, 0x00, 0x29, 0xFF, 0x75, 0x01,
                                               0x97, 0xFF, 0xFF, 0xFF, 0xFF, 0x81, 0x02 };
    /* Many 32 x 0xFFFF fields in one report: total size must not wrap around. */
    static const uint8_t reportTooBig[] = { 0x75, 0x20, 0x96, 0xFF, 0xFF, 0x09, 0x01, 0x81, 0x02,
                                            0x81, 0x02, 0x81, 0x02 };
    CHECK_EQ(FnRemapParseDescriptor(hugeReportCount, sizeof(hugeReportCount), &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(reportTooBig, sizeof(reportTooBig), &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(truncated, sizeof(truncated), &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(popWithoutPush, sizeof(popWithoutPush), &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(reportIdZero, sizeof(reportIdZero), &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(hugeReportSize, sizeof(hugeReportSize), &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(longItemTruncated, sizeof(longItemTruncated), &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(NULL, 10, &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(kMagicKeyboard0320, 0, &l), 0);
    CHECK_EQ(FnRemapParseDescriptor(kMagicKeyboard0320, sizeof(kMagicKeyboard0320), NULL), 0);
    CHECK_EQ(l.Valid, 0);
}

/* Random and mutated descriptors must never crash (run the tests with AddressSanitizer). */
TEST(Fuzz_ParserAndApplyAreMemorySafe)
{
    uint8_t desc[300];
    uint8_t report[300];
    int iter;
    for (iter = 0; iter < 20000; iter++) {
        FNREMAP_LAYOUT l;
        size_t n;
        size_t i;
        if (iter % 2 == 0) {
            n = sizeof(kMagicKeyboard0320);
            memcpy(desc, kMagicKeyboard0320, n);
            for (i = 0; i < 4; i++) {
                desc[NextRand() % n] = (uint8_t)NextRand();
            }
            n = n - (NextRand() % 8);
        } else {
            n = NextRand() % sizeof(desc);
            for (i = 0; i < n; i++) {
                desc[i] = (uint8_t)NextRand();
            }
        }
        /* Exact-size heap copy so AddressSanitizer catches any read past the end. */
        {
            uint8_t* exact = (uint8_t*)malloc(n ? n : 1);
            size_t len;
            uint8_t* rep;
            memcpy(exact, desc, n);
            FnRemapParseDescriptor(exact, n, &l);
            free(exact);
            len = NextRand() % 80;
            for (i = 0; i < len; i++) {
                report[i] = (uint8_t)NextRand();
            }
            rep = (uint8_t*)malloc(len ? len : 1);
            memcpy(rep, report, len);
            FnRemapApply(&l, FNREMAP_MAKE_MODE(NextRand() % 3, NextRand() & 1), rep, len);
            FnRemapIsFnDown(&l, rep, len);
            FnRemapIsLockDown(&l, rep, len);
            free(rep);
        }
    }
    CHECK(1);
}

TEST(ParseMode_Names)
{
    CHECK_EQ(FnRemapParseMode(NULL), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapParseMode(""), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapParseMode("LeftCtrl"), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapParseMode("leftctrl"), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapParseMode("F24"), FnRemapF24);
    CHECK_EQ(FnRemapParseMode(" f24 "), FnRemapF24);
    CHECK_EQ(FnRemapParseMode("None"), FnRemapNone);
    CHECK_EQ(FnRemapParseMode("OFF"), FnRemapNone);
    CHECK_EQ(FnRemapParseMode("1"), FnRemapF24);
    CHECK_EQ(FnRemapParseMode("2"), FnRemapNone);
    CHECK_EQ(FnRemapParseMode("0"), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapParseMode("F25"), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapParseMode("a-very-long-value-that-is-not-a-mapping-name"), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapModeFromNumber(0), FnRemapLeftCtrl);
    CHECK_EQ(FnRemapModeFromNumber(1), FnRemapF24);
    CHECK_EQ(FnRemapModeFromNumber(2), FnRemapNone);
    CHECK_EQ(FnRemapModeFromNumber(99), FnRemapLeftCtrl);
    CHECK(strcmp(FnRemapModeName(FnRemapLeftCtrl), "LeftCtrl") == 0);
    CHECK(strcmp(FnRemapModeName(FnRemapF24), "F24") == 0);
    CHECK(strcmp(FnRemapModeName(FnRemapNone), "None") == 0);
}

TEST(Ring_FifoOrder_DropOldest_Clear)
{
    static FNREMAP_RING ring;
    uint8_t buf[FNREMAP_RING_SLOT_BYTES + 8];
    uint8_t big[FNREMAP_RING_SLOT_BYTES + 8];
    uint8_t one;
    int i;
    FnRemapRingInit(&ring);
    CHECK_EQ(FnRemapRingPop(&ring, buf, sizeof(buf)), 0);

    for (i = 0; i < FNREMAP_RING_SLOTS; i++) {
        one = (uint8_t)i;
        CHECK_EQ(FnRemapRingPush(&ring, &one, 1), 1);
    }
    one = 0xEE;
    CHECK_EQ(FnRemapRingPush(&ring, &one, 1), 0); /* full: report 0 dropped */
    CHECK_EQ(ring.Dropped, 1);
    CHECK_EQ(FnRemapRingPop(&ring, buf, sizeof(buf)), 1);
    CHECK_EQ(buf[0], 1);
    for (i = 2; i < FNREMAP_RING_SLOTS; i++) {
        CHECK_EQ(FnRemapRingPop(&ring, buf, sizeof(buf)), 1);
        CHECK_EQ(buf[0], i);
    }
    CHECK_EQ(FnRemapRingPop(&ring, buf, sizeof(buf)), 1);
    CHECK_EQ(buf[0], 0xEE); /* the newest report survives */
    CHECK_EQ(FnRemapRingPop(&ring, buf, sizeof(buf)), 0);

    memset(big, 0xAB, sizeof(big));
    FnRemapRingPush(&ring, big, sizeof(big));
    CHECK_EQ(FnRemapRingPop(&ring, buf, 4), 4); /* truncated to the caller's buffer */
    FnRemapRingPush(&ring, big, sizeof(big));
    CHECK_EQ(FnRemapRingPop(&ring, buf, sizeof(buf)), FNREMAP_RING_SLOT_BYTES);

    FnRemapRingPush(&ring, big, 10);
    FnRemapRingClear(&ring);
    CHECK_EQ(ring.Count, 0);
    CHECK_EQ(FnRemapRingPop(&ring, buf, sizeof(buf)), 0);
    for (i = 0; i < FNREMAP_RING_SLOTS; i++) {
        CHECK_EQ(ring.Data[i][0], 0); /* nothing left behind in memory */
    }
}

/* --- Bluetooth report layout (real descriptor) ----------------------------------------------- */

static FNREMAP_LAYOUT ParseBluetooth0320(void)
{
    FNREMAP_LAYOUT layout;
    int ok = FnRemapParseDescriptor(kMagicKeyboard0320Bluetooth, sizeof(kMagicKeyboard0320Bluetooth), &layout);
    CHECK(ok == 1);
    return layout;
}

TEST(Bluetooth_Parse_RealDescriptor_Layout)
{
    FNREMAP_LAYOUT l = ParseBluetooth0320();
    CHECK_EQ(sizeof(kMagicKeyboard0320Bluetooth), 189);
    CHECK_EQ(l.Valid, 1);
    CHECK_EQ(l.UsesReportIds, 1);
    CHECK_EQ(l.ReportId, 1);
    CHECK_EQ(l.ReportBits, 72);            /* 10-byte report with its ID, as over USB */
    CHECK_EQ(l.FnUsage, 0xFF010003u);      /* page 0xFF01 on Bluetooth (0x00FF on USB) */
    CHECK_EQ(l.FnBit, 65);                 /* wire byte 9, mask 0x02 */
    CHECK_EQ(l.FnSize, 1);
    CHECK_EQ(l.LeftCtrlBit, 0);
    CHECK_EQ(l.F24Kind, FnRemapF24Unavailable); /* key array stops at 0x65, so F24 (0x73) cannot be sent */
    CHECK_EQ(l.MaxInputReportBytes, 10);   /* report 1; the battery report 0x90 is 3 bytes */
}

TEST(Bluetooth_ConstantFF00Byte_IsNotFn)
{
    /* Byte 2 is a constant field that names usage FF00:0003. Garbage there must never count as Fn. */
    FNREMAP_LAYOUT l = ParseBluetooth0320();
    uint8_t r[10], copy[10];
    MakeReport(r, 0, NULL, 0, 0);
    r[2] = 0xFF;
    memcpy(copy, r, sizeof(r));
    CHECK_EQ(FnRemapIsFnDown(&l, r, sizeof(r)), 0);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 0);
    CHECK(memcmp(r, copy, sizeof(r)) == 0);
}

TEST(Bluetooth_LeftCtrl_FnPlusK_AndRelease)
{
    FNREMAP_LAYOUT l = ParseBluetooth0320();
    uint8_t k = 0x0E;
    uint8_t r[10];
    MakeReport(r, 0, &k, 1, 1);
    r[9] |= 0x08; /* the lock key (Consumer 0x19E) held as well: since 1.6.0.0 it is forward Delete */
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 1);
    CHECK_EQ(r[1], 0x01);
    CHECK_EQ(r[3], 0x0E);
    CHECK_EQ(r[4], 0x4C); /* Delete in the next free slot */
    CHECK_EQ(r[9], 0x00); /* Fn and lock bits cleared */
    MakeReport(r, 0, &k, 1, 0);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, sizeof(r)), 0);
    CHECK_EQ(r[1], 0x00);
}

TEST(Bluetooth_F24Mode_And_BatteryReport_Untouched)
{
    FNREMAP_LAYOUT l = ParseBluetooth0320();
    uint8_t r[10], copy[10];
    uint8_t battery[3] = { 0x90, 0x03, 0x5D };
    MakeReport(r, 0, NULL, 0, 1);
    memcpy(copy, r, sizeof(r));
    copy[9] = 0;
    CHECK_EQ(FnRemapApply(&l, FnRemapF24, r, sizeof(r)), 1); /* no F24 slot on Bluetooth: only Fn cleared */
    CHECK(memcmp(r, copy, sizeof(r)) == 0);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, battery, sizeof(battery)), 0);
    CHECK_EQ(battery[1], 0x03);
    CHECK_EQ(battery[2], 0x5D);
}

TEST(Ring_HoldsLongReports)
{
    /* Touch ID models declare input reports of several hundred bytes; a slot must hold one whole. */
    static FNREMAP_RING ring;
    static uint8_t in[704], out[704];
    int i;
    for (i = 0; i < (int)sizeof(in); i++) {
        in[i] = (uint8_t)(i * 7);
    }
    FnRemapRingInit(&ring);
    FnRemapRingPush(&ring, in, sizeof(in));
    CHECK_EQ(FnRemapRingPop(&ring, out, sizeof(out)), sizeof(in));
    CHECK(memcmp(in, out, sizeof(in)) == 0);
}

/* --- The keyboard's own descriptor and the key-state guard ------------------------------------ */

static FNREMAP_LAYOUT ParseReal0320(void)
{
    FNREMAP_LAYOUT layout;
    int ok = FnRemapParseDescriptor(kMagicKeyboard0320Real, sizeof(kMagicKeyboard0320Real), &layout);
    CHECK(ok == 1);
    return layout;
}

/*
 * What Windows does with report 1: a model of kbdhid's read completion (KbdHid_ReadComplete in
 * kbdhid.sys 10.0.26100.9818, read with Microsoft's public symbols), not just "the last report":
 *   1. usages = HidP_GetUsagesEx(report), in descriptor order: modifiers, key array, then the bits of
 *      byte 9 (Eject 0C:B8, Fn FF:0003, Menu 0C:40, AL 0C:19E). ErrorRollOver: the report is ignored.
 *   2. breaks = previous - usages, makes = usages - previous; nothing changed: done.
 *   3. HidP_TranslateUsageAndPagesToI8042ScanCodes(breaks, Break), then (makes, Make). Each usage is
 *      delivered as it is translated; an untranslatable usage (any page but 0x07 and 0x0C) stops the
 *      call with HIDP_STATUS_I8042_TRANS_UNKNOWN, and then kbdhid does NOT store usages as previous.
 *   4. previous = usages.
 * Consumer usages are untranslatable here too. That is what hidparse.sys 10.0.26100.9974 does for every
 * usage in report 1: its consumer table (.data+0x140) has only 0x18A and 0x221-0x22A (mail, browser keys),
 * so Eject 0xB8, Menu 0x40 and the lock key 0x19E all fail with HIDP_STATUS_I8042_TRANS_UNKNOWN.
 * Report keeps the last report bytes, for checks of what was sent.
 */
#define KBD_MAX_USAGES 24
typedef struct WINDOWS_VIEW {
    uint8_t  Report[10];
    uint32_t Prev[KBD_MAX_USAGES]; /* page << 16 | usage */
    int      PrevCount;
    uint8_t  Down[256];            /* keyboard-page keys Windows holds (what GetAsyncKeyState shows) */
    uint32_t TranslateFailures;
} WINDOWS_VIEW;

static int UsagesOf(const uint8_t* r, uint32_t* u)
{
    static const uint32_t byte9[8] = { 0x000C00B8u, 0x00FF0003u, 0x000C0040u, 0x000C019Eu, 0, 0, 0, 0 };
    int n = 0, i;
    for (i = 0; i < 8; i++) {
        if (r[1] & (1u << i)) u[n++] = 0x000700E0u + (uint32_t)i;
    }
    for (i = 3; i < 9; i++) {
        if (r[i] == 0x01) return -1; /* ErrorRollOver */
        if (r[i] >= 0x02) u[n++] = 0x00070000u | r[i];
    }
    for (i = 0; i < 8; i++) {
        if ((r[9] & (1u << i)) && byte9[i] != 0) u[n++] = byte9[i];
    }
    return n;
}

static int ListHas(const uint32_t* list, int n, uint32_t usage)
{
    int i;
    for (i = 0; i < n; i++) {
        if (list[i] == usage) return 1;
    }
    return 0;
}

/* One HidP_TranslateUsageAndPagesToI8042ScanCodes call: 0 when it fails part way. */
static int Translate(WINDOWS_VIEW* w, const uint32_t* list, int n, int make)
{
    int i;
    for (i = 0; i < n; i++) {
        if ((list[i] >> 16) != 0x0007) {
            w->TranslateFailures++;
            return 0; /* HIDP_STATUS_I8042_TRANS_UNKNOWN; what came before is already delivered */
        }
        w->Down[list[i] & 0xFF] = (uint8_t)make;
    }
    return 1;
}

static void WindowsGets(WINDOWS_VIEW* w, const uint8_t* r, size_t n)
{
    uint32_t cur[KBD_MAX_USAGES], brk[KBD_MAX_USAGES], mk[KBD_MAX_USAGES];
    int count, nb = 0, nm = 0, i;
    if (n < 10 || r[0] != 0x01) {
        return;
    }
    memcpy(w->Report, r, 10);
    count = UsagesOf(r, cur);
    if (count < 0) {
        return;
    }
    for (i = 0; i < w->PrevCount; i++) {
        if (!ListHas(cur, count, w->Prev[i])) brk[nb++] = w->Prev[i];
    }
    for (i = 0; i < count; i++) {
        if (!ListHas(w->Prev, w->PrevCount, cur[i])) mk[nm++] = cur[i];
    }
    if (nb == 0 && nm == 0) {
        return;
    }
    if (!Translate(w, brk, nb, 0) || !Translate(w, mk, nm, 1)) {
        return; /* kbdhid skips "previous = usages" */
    }
    memcpy(w->Prev, cur, sizeof(uint32_t) * (size_t)count);
    w->PrevCount = count;
}

static int WindowsCtrlDown(const WINDOWS_VIEW* w) { return w->Down[0xE0]; }

static int WindowsAnyDown(const WINDOWS_VIEW* w)
{
    int i;
    for (i = 0; i < 256; i++) {
        if (w->Down[i]) {
            return 1;
        }
    }
    return 0;
}

/* Keyboard sends r; the driver rewrites it and Windows gets it. Returns the poll delay. */
static uint32_t Send(FNREMAP_GUARD* g, const FNREMAP_LAYOUT* l, FNREMAP_MODE m, WINDOWS_VIEW* w, const uint8_t* r)
{
    uint8_t copy[10];
    uint32_t delay;
    memcpy(copy, r, 10);
    delay = FnRemapGuardOnReport(g, l, m, copy, 10);
    WindowsGets(w, copy, 10);
    return delay;
}

/* A poll answered with the keyboard's current state; whatever the guard sends goes to Windows. */
static size_t Poll(FNREMAP_GUARD* g, const FNREMAP_LAYOUT* l, FNREMAP_MODE m, WINDOWS_VIEW* w, const uint8_t* state,
                   uint32_t* next)
{
    uint8_t out[FNREMAP_GUARD_REPORT_BYTES];
    size_t n;
    FnRemapGuardBeginPoll(g);
    n = FnRemapGuardOnPoll(g, l, m, 1, state, 10, out, sizeof(out), next);
    WindowsGets(w, out, n);
    return n;
}

TEST(Real_Descriptor_FnIsBit65_NotMenuOrEject)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    uint8_t r[10];
    CHECK_EQ(sizeof(kMagicKeyboard0320Real), 207);
    CHECK_EQ(l.Valid, 1);
    CHECK_EQ(l.ReportId, 1);
    CHECK_EQ(l.ReportBits, 72);
    CHECK_EQ(l.FnUsage, 0x00FF0003u);
    CHECK_EQ(l.FnBit, 65);
    CHECK_EQ(l.FnSize, 1);
    CHECK_EQ(l.LeftCtrlBit, 0);
    CHECK_EQ(l.F24Kind, FnRemapF24Array);
    CHECK_EQ(l.MaxInputReportBytes, 65);
    CHECK_EQ(FnRemapKeyboardReportBytes(&l), 10);
    MakeReport(r, 0, NULL, 0, 0);
    r[9] = 0x01; /* Eject */
    CHECK_EQ(FnRemapIsFnDown(&l, r, 10), 0);
    r[9] = 0x04; /* Menu */
    CHECK_EQ(FnRemapIsFnDown(&l, r, 10), 0);
    r[9] = 0xF8; /* AL 0x19E and the constant bits */
    CHECK_EQ(FnRemapIsFnDown(&l, r, 10), 0);
    r[9] = 0x02; /* Fn */
    CHECK_EQ(FnRemapIsFnDown(&l, r, 10), 1);
}

/* Globe down, globe up: Ctrl must be up, and nothing is left to poll. */
TEST(Guard_GlobeDownUp_CtrlUp)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], up[10];
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    MakeReport(up, 0, NULL, 0, 0);

    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, down), FNREMAP_GUARD_FIRST_POLL_MS);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, up), 0);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 0);

    /* Many taps in a row, and globe + K with every release order. */
    {
        uint8_t k = 0x0E, r[10];
        int i;
        for (i = 0; i < 100; i++) {
            Send(&g, &l, FnRemapLeftCtrl, &w, down);
            if (i & 1) {
                MakeReport(r, 0, &k, 1, 1); Send(&g, &l, FnRemapLeftCtrl, &w, r);
                CHECK_EQ(w.Report[1], 0x01); CHECK_EQ(w.Report[3], 0x0E);
                MakeReport(r, 0, &k, 1, 0); Send(&g, &l, FnRemapLeftCtrl, &w, r); /* globe first */
                CHECK_EQ(WindowsCtrlDown(&w), 0);
            }
            Send(&g, &l, FnRemapLeftCtrl, &w, up);
            CHECK_EQ(WindowsAnyDown(&w), 0);
        }
    }
}

/* The "globe released" report never reaches the driver: two polls that agree release Ctrl. */
TEST(Guard_LostRelease_PollReleasesCtrl)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], up[10];
    uint32_t next = 99;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    MakeReport(up, 0, NULL, 0, 0);

    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    /* first poll while globe is really held: consistent, nothing sent, keyboard now trusted */
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, down, &next), 0);
    CHECK_EQ(g.Trust, FnRemapTrustYes);
    CHECK_EQ(next, FNREMAP_GUARD_POLL_MS);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    /* globe released, report lost; the keyboard sends nothing more. One answer is not enough... */
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, up, &next), 0);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(next, FNREMAP_GUARD_POLL_MS);
    /* ... the next one, the same and with no report in between, is */
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, up, &next), 10);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    CHECK_EQ(WindowsAnyDown(&w), 0);
    CHECK_EQ(next, 0); /* nothing held any more: polling stops */
    CHECK_EQ(g.Stats.Corrections, 1);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 0);
}

/* Globe + K + A held, then everything but Shift released and those reports lost. */
TEST(Guard_LostReleases_PollSendsTrueState)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t keys[2] = { 0x0E, 0x04 };
    uint8_t held[10], now[10];
    uint32_t next;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(held, 0x02, keys, 2, 1);
    MakeReport(now, 0x02, NULL, 0, 0);
    Send(&g, &l, FnRemapLeftCtrl, &w, held);
    CHECK_EQ(w.Report[1], 0x03);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, held, &next), 0); /* trusted */
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, now, &next), 0);  /* first sighting */
    CHECK_EQ(w.Report[1], 0x03);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, now, &next), 10); /* confirmed */
    CHECK_EQ(w.Report[1], 0x02); /* Shift only */
    CHECK_EQ(w.Report[3], 0);
    CHECK_EQ(w.Report[4], 0);
    CHECK_EQ(next, 0);
}

/* A poll answered before a newer interrupt report must never undo it. */
TEST(Guard_StalePoll_NeverUndoesNewerReport)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], up[10], downK[10], out[FNREMAP_GUARD_REPORT_BYTES], copy[10];
    uint8_t k = 0x0E;
    uint32_t next;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    MakeReport(up, 0, NULL, 0, 0);
    MakeReport(downK, 0, &k, 1, 1);

    /* poll starts while globe is held; the release arrives before the answer, which still says "held" */
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    FnRemapGuardBeginPoll(&g);
    Send(&g, &l, FnRemapLeftCtrl, &w, up);
    CHECK_EQ(FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, down, 10, out, sizeof(out), &next), 0);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    CHECK_EQ(g.Stats.PollStale, 1);
    CHECK_EQ(next, 0);

    /* poll starts while globe is held; K arrives before the answer, which says "nothing held" */
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    FnRemapGuardBeginPoll(&g);
    Send(&g, &l, FnRemapLeftCtrl, &w, downK);
    CHECK_EQ(FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, up, 10, out, sizeof(out), &next), 0);
    CHECK_EQ(w.Report[1], 0x01);
    CHECK_EQ(w.Report[3], 0x0E);
    CHECK_EQ(next, FNREMAP_GUARD_POLL_MS); /* globe still held: keep polling */

    /* a keys-up report also counts as newer */
    FnRemapGuardBeginPoll(&g);
    memset(copy, 0, sizeof(copy));
    CHECK_EQ(FnRemapGuardKeysUp(&g, &l, 1, copy, sizeof(copy)), 10);
    WindowsGets(&w, copy, 10);
    CHECK_EQ(FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, downK, 10, out, sizeof(out), &next), 0);
    CHECK_EQ(WindowsAnyDown(&w), 0);
}

/* The keyboard path replays an old "globe down" report after the release: the polls put it right once
   this keyboard's GET_REPORT is known to show globe (here: a poll during the first press). */
TEST(Guard_ReplayedGlobeReport_DoesNotKeepCtrlDown)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], up[10];
    uint32_t next = 0, delay;
    int polls = 0;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    MakeReport(up, 0, NULL, 0, 0);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    Poll(&g, &l, FnRemapLeftCtrl, &w, down, &next);
    CHECK_EQ(g.Trust, FnRemapTrustYes);
    Send(&g, &l, FnRemapLeftCtrl, &w, up);
    delay = Send(&g, &l, FnRemapLeftCtrl, &w, down); /* stale replay */
    CHECK(delay != 0);                                /* the driver schedules a poll */
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    do {
        Poll(&g, &l, FnRemapLeftCtrl, &w, up, &next); /* the keyboard: nothing held */
        polls++;
    } while (next != 0 && polls < 5);
    CHECK_EQ(polls, 2);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
}

TEST(Guard_PollDelays)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], up[10], downK[10];
    uint8_t k = 0x0E;
    uint32_t next;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    MakeReport(up, 0, NULL, 0, 0);
    MakeReport(downK, 0, &k, 1, 1);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, up), 0);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, down), FNREMAP_GUARD_FIRST_POLL_MS);  /* first press: soon */
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, downK), FNREMAP_GUARD_FIRST_POLL_MS); /* trust still unknown */
    Poll(&g, &l, FnRemapLeftCtrl, &w, downK, &next);
    CHECK_EQ(g.Trust, FnRemapTrustYes);
    CHECK_EQ(next, FNREMAP_GUARD_POLL_MS);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, up), 0);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, down), FNREMAP_GUARD_POLL_MS); /* trusted: normal period */
    /* F24 mode polls too; None adds nothing, so there is nothing to guard */
    CHECK_EQ(Send(&g, &l, FnRemapF24, &w, down), FNREMAP_GUARD_POLL_MS);
    CHECK_EQ(Send(&g, &l, FnRemapNone, &w, down), 0);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapNone), 0);
}

/* A keyboard whose GET_REPORT never shows Fn (it answers zeros): the early "globe up" answers are only
   probes, never sent, so Ctrl stays down for the real hold; two strikes turn polling off, and globe works
   from the interrupt reports alone. (1.3.0.0 sent such an answer and released Ctrl mid-hold.) */
TEST(Guard_UntrustedGetReport_PollingTurnsOff)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], zero[10], downK[10], downJ[10];
    uint8_t k = 0x0E, j = 0x0D;
    uint32_t next;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    MakeReport(zero, 0, NULL, 0, 0);
    MakeReport(downK, 0, &k, 1, 1);
    MakeReport(downJ, 0, &j, 1, 1);

    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, zero, &next), 0); /* a probe only */
    CHECK_EQ(WindowsCtrlDown(&w), 1);                             /* the hold goes on */
    CHECK_EQ(g.Strikes, 1);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, downK), FNREMAP_GUARD_FIRST_POLL_MS);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, zero, &next), 0);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(g.Stats.PollIgnored, 2);
    CHECK_EQ(g.Stats.Corrections, 0);
    CHECK_EQ(g.Trust, FnRemapTrustNo);
    CHECK_EQ(next, 0);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, downJ), 0); /* no more polls */
    CHECK_EQ(w.Report[1], 0x01);
    CHECK_EQ(w.Report[3], 0x0D);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 0);
    Send(&g, &l, FnRemapLeftCtrl, &w, zero);
    CHECK_EQ(WindowsAnyDown(&w), 0); /* a plain release still works */

    /* A trusted keyboard never collects strikes: a "released" answer is believed when it comes twice. */
    FnRemapGuardInit(&g);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    Poll(&g, &l, FnRemapLeftCtrl, &w, down, &next);
    CHECK_EQ(g.Trust, FnRemapTrustYes);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, zero, &next), 0);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, zero, &next), 10);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, zero, &next), 0);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, zero, &next), 10);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    CHECK_EQ(g.Strikes, 0);
    CHECK_EQ(g.Trust, FnRemapTrustYes);
}

/*
 * Globe held for ten minutes (2400 polls, 250 ms apart) with Ctrl+K now and then, against keyboards whose
 * GET_REPORT is wrong in every way we can think of: always zeros, always stale by one report, one stray
 * "globe up" answer between true ones, an answer that presses a key that is not down. Windows must hold
 * Ctrl the whole time, and lose it exactly when globe goes up.
 */
TEST(Guard_LongHold_BadGetReport_NeverCutsCtrl)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    int kind;
    for (kind = 0; kind < 4; kind++) {
        FNREMAP_GUARD g;
        WINDOWS_VIEW w;
        uint8_t down[10], downK[10], up[10], prev[10], cur[10], ghost[10], answer[10];
        uint8_t k = 0x0E, x = 0x1B;
        uint32_t next = 0;
        int i, ctrlEverUp = 0;
        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        MakeReport(down, 0, NULL, 0, 1);
        MakeReport(downK, 0, &k, 1, 1);
        MakeReport(up, 0, NULL, 0, 0);
        MakeReport(ghost, 0, &x, 1, 1); /* globe + X: X is not held */
        memcpy(prev, up, 10);
        memcpy(cur, down, 10);
        Send(&g, &l, FnRemapLeftCtrl, &w, down);
        for (i = 0; i < 2400; i++) {
            if (i % 200 == 100) { memcpy(prev, cur, 10); memcpy(cur, downK, 10); Send(&g, &l, FnRemapLeftCtrl, &w, downK); }
            if (i % 200 == 101) { memcpy(prev, cur, 10); memcpy(cur, down, 10); Send(&g, &l, FnRemapLeftCtrl, &w, down); }
            switch (kind) {
            case 0: memcpy(answer, up, 10); break;                          /* zeros */
            case 1: memcpy(answer, prev, 10); break;                        /* stale by one report */
            case 2: memcpy(answer, (i % 7 == 3) ? up : cur, 10); break;     /* a stray "up" now and then */
            default: memcpy(answer, (i % 2) ? ghost : cur, 10); break;      /* invents a key */
            }
            if (FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl)) {
                Poll(&g, &l, FnRemapLeftCtrl, &w, answer, &next);
            }
            if (!WindowsCtrlDown(&w)) ctrlEverUp = 1;
            CHECK_EQ(w.Down[0x1B], 0);
        }
        CHECK_EQ(ctrlEverUp, 0);
        CHECK_EQ(g.Stats.Corrections, 0);
        Send(&g, &l, FnRemapLeftCtrl, &w, up);
        CHECK_EQ(WindowsAnyDown(&w), 0);
        CHECK_EQ(w.TranslateFailures, 0);
    }
}

/* Keys can move between slots of the key array: K and A held, K released (lost): A now in slot 0. That is a
   release, and once confirmed it goes up; globe stays held. */
TEST(Guard_ArraySlotsMove_StillARelease)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t ka[2] = { 0x0E, 0x04 }, a = 0x04;
    uint8_t held[10], now[10];
    uint32_t next;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(held, 0, ka, 2, 1);
    MakeReport(now, 0, &a, 1, 1);
    Send(&g, &l, FnRemapLeftCtrl, &w, held);
    Poll(&g, &l, FnRemapLeftCtrl, &w, held, &next);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, now, &next), 0);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, now, &next), 10);
    CHECK_EQ(w.Down[0x0E], 0);
    CHECK_EQ(w.Down[0x04], 1);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(next, FNREMAP_GUARD_POLL_MS); /* globe still held */
}

TEST(Guard_PollFailures)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], out[FNREMAP_GUARD_REPORT_BYTES], wrongId[10];
    uint32_t next;
    int i;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    memcpy(wrongId, down, 10);
    wrongId[0] = 0x3F;
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    for (i = 0; i < FNREMAP_GUARD_MAX_POLL_FAILURES; i++) {
        CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 1);
        FnRemapGuardBeginPoll(&g);
        if (i == 0) {
            CHECK_EQ(FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 0, NULL, 0, out, sizeof(out), &next), 0);
        } else if (i == 1) {
            CHECK_EQ(FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, down, 9, out, sizeof(out), &next), 0); /* short */
        } else {
            CHECK_EQ(FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, wrongId, 10, out, sizeof(out), &next), 0);
        }
    }
    CHECK_EQ(g.Trust, FnRemapTrustNo);
    CHECK_EQ(next, 0);
    CHECK_EQ(g.Stats.PollFailures, 3);
    CHECK_EQ(WindowsCtrlDown(&w), 1); /* failures never invent a state */

    /* trusted keyboard: a few failures do not stop the guard */
    FnRemapGuardInit(&g);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    Poll(&g, &l, FnRemapLeftCtrl, &w, down, &next);
    for (i = 0; i < 5; i++) {
        FnRemapGuardBeginPoll(&g);
        FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 0, NULL, 0, out, sizeof(out), &next);
    }
    CHECK_EQ(g.Trust, FnRemapTrustYes);
    CHECK_EQ(next, FNREMAP_GUARD_POLL_MS);
}

/* On stop or removal an all-keys-up report goes out, whatever Windows was last told. */
TEST(Guard_KeysUp_OnStopOrRemoval)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t keys[2] = { 0x04, 0x1B }; /* A and X, as stuck on 4 December */
    uint8_t held[10], out[FNREMAP_GUARD_REPORT_BYTES], zero[10];
    memset(&w, 0, sizeof(w));
    memset(zero, 0, sizeof(zero));
    zero[0] = 0x01;
    FnRemapGuardInit(&g);
    CHECK_EQ(FnRemapGuardKeysUp(&g, &l, 1, out, sizeof(out)), 0); /* nothing ever sent: nothing to release */

    MakeReport(held, 0x02, keys, 2, 1);
    Send(&g, &l, FnRemapLeftCtrl, &w, held);
    CHECK_EQ(w.Report[1], 0x03);
    CHECK_EQ(FnRemapGuardKeysUp(&g, &l, 1, out, sizeof(out)), 10);
    CHECK(memcmp(out, zero, 10) == 0);
    WindowsGets(&w, out, 10);
    CHECK_EQ(WindowsAnyDown(&w), 0);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 0);
    CHECK_EQ(FnRemapGuardKeysUp(&g, &l, 0, out, sizeof(out)), 0);  /* reader failure: nothing held now */
    CHECK_EQ(FnRemapGuardKeysUp(&g, &l, 1, out, sizeof(out)), 10); /* stop: always, Windows may differ */
    CHECK_EQ(FnRemapGuardKeysUp(&g, &l, 1, out, 9), 0);            /* buffer too small */
    CHECK_EQ(g.Stats.KeysUpSent, 2);

    /* reader failure while globe is held: released; the keyboard's next report presses it again */
    Send(&g, &l, FnRemapLeftCtrl, &w, held);
    CHECK_EQ(FnRemapGuardKeysUp(&g, &l, 0, out, sizeof(out)), 10);
    WindowsGets(&w, out, 10);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
}

/* FnMapping set to None (the installer's emergency stop) releases an added Ctrl at once. */
TEST(Guard_ModeChange_ResendsLastReport)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], out[FNREMAP_GUARD_REPORT_BYTES];
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    CHECK_EQ(FnRemapGuardRemap(&g, &l, FnRemapNone, out, sizeof(out)), 0); /* nothing sent yet */
    MakeReport(down, 0, NULL, 0, 1);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(FnRemapGuardRemap(&g, &l, FnRemapNone, out, sizeof(out)), 10);
    WindowsGets(&w, out, 10);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    CHECK_EQ(out[1], 0x00);
    CHECK_EQ(out[9], 0x00); /* no Fn bit either, so kbdhid takes this state in full */
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapNone), 0);
    CHECK_EQ(FnRemapGuardRemap(&g, &l, FnRemapNone, out, sizeof(out)), 0); /* no change, nothing sent */
    CHECK_EQ(FnRemapGuardRemap(&g, &l, FnRemapF24, out, sizeof(out)), 10);  /* globe still held: F24 */
    CHECK_EQ(out[3], 0x73);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapF24), 1);
    CHECK_EQ(g.Stats.Remaps, 2);
}

TEST(Guard_OtherReports_PassThrough_NotRemembered)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    uint8_t consumer[2] = { 0x52, 0x1F };
    uint8_t vendor[65];
    uint8_t copy[65];
    int i;
    for (i = 0; i < 65; i++) {
        vendor[i] = (uint8_t)(i * 3 + 1);
    }
    vendor[0] = 0x3F;
    memcpy(copy, vendor, sizeof(copy));
    FnRemapGuardInit(&g);
    CHECK_EQ(FnRemapGuardOnReport(&g, &l, FnRemapLeftCtrl, consumer, sizeof(consumer)), 0);
    CHECK_EQ(consumer[1], 0x1F);
    CHECK_EQ(FnRemapGuardOnReport(&g, &l, FnRemapLeftCtrl, vendor, sizeof(vendor)), 0);
    CHECK(memcmp(vendor, copy, sizeof(copy)) == 0);
    CHECK_EQ(g.HaveLast, 0);
    CHECK_EQ(g.Sequence, 0);
    /* a short keyboard report is not remembered either (never guess) */
    {
        uint8_t r[10];
        MakeReport(r, 0, NULL, 0, 1);
        CHECK_EQ(FnRemapGuardOnReport(&g, &l, FnRemapLeftCtrl, r, 9), 0);
        CHECK_EQ(r[1], 0);
        CHECK_EQ(g.HaveLast, 0);
    }
    /* no usable layout: everything passes through, nothing to guard */
    {
        FNREMAP_LAYOUT none;
        uint8_t r[10], out[FNREMAP_GUARD_REPORT_BYTES];
        memset(&none, 0, sizeof(none));
        MakeReport(r, 0, NULL, 0, 1);
        CHECK_EQ(FnRemapGuardOnReport(&g, &none, FnRemapLeftCtrl, r, 10), 0);
        CHECK_EQ(r[1], 0);
        CHECK_EQ(FnRemapGuardKeysUp(&g, &none, 1, out, sizeof(out)), 0);
    }
}

/*
 * The whole path: random globe/key sequences, interrupt reports lost at random (20 %, the last one
 * 50 %), reports queued in the FIFO and read by "HIDClass" at random moments, polls answered with the
 * keyboard's true state. Whatever is lost, once the keyboard is idle with nothing held and the guard
 * has finished polling, Windows must hold no Ctrl and no key.
 */
TEST(Pipeline_LostReports_NeverLeaveCtrlDown)
{
    static FNREMAP_RING ring;
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t state[10], copy[10], out[FNREMAP_GUARD_REPORT_BYTES], buf[64];
    int run, step, i, trusted = 0;
    uint32_t next;

    for (run = 0; run < 3000; run++) {
        int steps = 1 + (int)(NextRand() % 12);
        memset(&w, 0, sizeof(w));
        FnRemapRingInit(&ring);
        FnRemapGuardInit(&g);
        for (step = 0; step <= steps; step++) {
            int lose;
            if (step == steps) {
                MakeReport(state, 0, NULL, 0, 0); /* finally everything released */
                lose = (NextRand() % 2) == 0;
            } else {
                uint8_t keys[3];
                int nkeys = (int)(NextRand() % 4);
                for (i = 0; i < nkeys; i++) {
                    keys[i] = (uint8_t)(4 + NextRand() % 40);
                }
                MakeReport(state, (uint8_t)(NextRand() & 0x22), keys, nkeys, (NextRand() & 1) != 0);
                lose = (NextRand() % 5) == 0;
            }
            if (!lose) {
                memcpy(copy, state, 10);
                FnRemapGuardOnReport(&g, &l, FnRemapLeftCtrl, copy, 10);
                FnRemapRingPush(&ring, copy, 10);
                /* until trust is known the first poll runs 20 ms after the report, before a person can
                   change keys again; it is answered with the same state */
                if (FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl) && g.Trust == FnRemapTrustUnknown) {
                    size_t n;
                    FnRemapGuardBeginPoll(&g);
                    n = FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, state, 10, out, sizeof(out), &next);
                    CHECK_EQ(n, 0);
                    CHECK_EQ(g.Trust, FnRemapTrustYes);
                }
            }
            /* sometimes a poll runs, answered with the keyboard's state right now */
            if (FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl) && (NextRand() % 3) == 0) {
                size_t n;
                FnRemapGuardBeginPoll(&g);
                n = FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, state, 10, out, sizeof(out), &next);
                if (n != 0) {
                    FnRemapRingPush(&ring, out, n);
                }
            }
            while (ring.Count > 0 && (NextRand() % 2) == 0) {
                size_t n = FnRemapRingPop(&ring, buf, sizeof(buf));
                WindowsGets(&w, buf, n);
            }
        }
        /* idle: the guard polls until it is satisfied (at most a few rounds) */
        for (i = 0; i < 4 && FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl); i++) {
            size_t n;
            FnRemapGuardBeginPoll(&g);
            n = FnRemapGuardOnPoll(&g, &l, FnRemapLeftCtrl, 1, state, 10, out, sizeof(out), &next);
            if (n != 0) {
                FnRemapRingPush(&ring, out, n);
            }
        }
        while (ring.Count > 0) {
            size_t n = FnRemapRingPop(&ring, buf, sizeof(buf));
            WindowsGets(&w, buf, n);
        }
        CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 0);
        CHECK_EQ(WindowsCtrlDown(&w), 0);
        /* keys other than the added Ctrl can stay held only when their release was lost while globe was
           up, exactly as with Windows' own driver; with globe involved the poll fixes them too */
        CHECK(g.Trust != FnRemapTrustNo);
        if (g.Trust == FnRemapTrustYes) {
            trusted++;
        }
        /* stop: keys-up clears whatever is left */
        {
            size_t n = FnRemapGuardKeysUp(&g, &l, 1, out, sizeof(out));
            WindowsGets(&w, out, n);
            CHECK_EQ(WindowsAnyDown(&w), 0);
        }
    }
    CHECK(trusted > 0);
}

/* --- kbdhid and the Fn bit (the stuck Ctrl of 4 and 5 December 2026) ---------------------------- */

/* Exactly what driver 1.2.0.0 sent: Ctrl added, Fn bit left in. Windows never releases Ctrl. */
TEST(Kbdhid_Repro_FnBitLeftIn_CtrlNeverReleased)
{
    WINDOWS_VIEW w;
    uint8_t down[10], up[10], k = 0x0E;
    uint8_t a = 0x04, ax[2] = { 0x04, 0x1B }, r[10];

    /* 5 December: globe pressed and released once (the 20 ms poll matched, so it sent nothing). */
    memset(&w, 0, sizeof(w));
    MakeReport(down, 0x01, NULL, 0, 1); /* 1.2.0.0's rewrite of "globe down" */
    MakeReport(up, 0, NULL, 0, 0);      /* "globe up", passed through */
    WindowsGets(&w, down, 10);
    CHECK_EQ(WindowsCtrlDown(&w), 1);   /* Ctrl make delivered before FF:0003 failed */
    CHECK_EQ(w.TranslateFailures, 1);
    CHECK_EQ(w.PrevCount, 0);           /* ... and kbdhid kept "nothing held" as previous */
    WindowsGets(&w, up, 10);
    CHECK_EQ(WindowsCtrlDown(&w), 1);   /* the release diffs as "no change": Ctrl stays held */

    /* 4 December: a Ctrl key-up sent by hand is undone by the next report while globe is held. */
    memset(&w, 0, sizeof(w));
    WindowsGets(&w, down, 10);
    w.Down[0xE0] = 0;                   /* SendInput key-up */
    MakeReport(r, 0x01, &k, 1, 1);
    WindowsGets(&w, r, 10);
    CHECK_EQ(WindowsCtrlDown(&w), 1);

    /* 4 December: A and X typed with globe held stay held after everything is released. */
    memset(&w, 0, sizeof(w));
    WindowsGets(&w, down, 10);
    MakeReport(r, 0x01, &a, 1, 1); WindowsGets(&w, r, 10);
    MakeReport(r, 0x01, ax, 2, 1); WindowsGets(&w, r, 10);
    WindowsGets(&w, down, 10);
    WindowsGets(&w, up, 10);
    CHECK_EQ(w.Down[0x04], 1);
    CHECK_EQ(w.Down[0x1B], 1);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
}

/* The same sequences through the driver now: every release reaches Windows. */
TEST(Kbdhid_GlobeRelease_AlwaysReleasesCtrl)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], up[10], r[10], out[FNREMAP_GUARD_REPORT_BYTES];
    uint8_t a = 0x04, ax[2] = { 0x04, 0x1B };
    uint32_t next;

    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(down, 0, NULL, 0, 1);
    MakeReport(up, 0, NULL, 0, 0);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    CHECK_EQ(w.Report[9] & 0x02, 0);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, down, &next), 0); /* the 20 ms poll */
    Send(&g, &l, FnRemapLeftCtrl, &w, up);
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    CHECK_EQ(WindowsAnyDown(&w), 0);

    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    MakeReport(r, 0, &a, 1, 1); Send(&g, &l, FnRemapLeftCtrl, &w, r);
    CHECK_EQ(WindowsCtrlDown(&w), 1); CHECK_EQ(w.Down[0x04], 1);
    MakeReport(r, 0, ax, 2, 1); Send(&g, &l, FnRemapLeftCtrl, &w, r);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    CHECK_EQ(w.Down[0x04], 0); CHECK_EQ(w.Down[0x1B], 0); CHECK_EQ(WindowsCtrlDown(&w), 1);
    Send(&g, &l, FnRemapLeftCtrl, &w, up);
    CHECK_EQ(WindowsAnyDown(&w), 0);

    /* F24 mode, and the keys-up report on stop */
    Send(&g, &l, FnRemapF24, &w, down);
    CHECK_EQ(w.Down[0x73], 1);
    Send(&g, &l, FnRemapF24, &w, up);
    CHECK_EQ(WindowsAnyDown(&w), 0);
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    WindowsGets(&w, out, FnRemapGuardKeysUp(&g, &l, 1, out, sizeof(out)));
    CHECK_EQ(WindowsAnyDown(&w), 0);
    CHECK_EQ(w.TranslateFailures, 0);
}

/* Random globe/modifier/key sequences, no losses: after every report Windows holds exactly the keys the
   keyboard holds, plus the mapped key while globe is down, and kbdhid never fails a translation. */
TEST(Kbdhid_RandomSequences_WindowsMatchesKeyboard)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    int modeIndex, step, i;
    for (modeIndex = 0; modeIndex < 3; modeIndex++) {
        FNREMAP_MODE m = modeIndex == 0 ? FnRemapLeftCtrl : (modeIndex == 1 ? FnRemapF24 : FnRemapNone);
        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        for (step = 0; step < 20000; step++) {
            uint8_t keys[5], r[10], expect[256];
            int nkeys = (int)(NextRand() % 6), fn = (NextRand() % 3) == 0, ok = 1;
            uint8_t mods = (uint8_t)(NextRand() & 0xFF);
            for (i = 0; i < nkeys; i++) {
                keys[i] = (uint8_t)(4 + NextRand() % 0x60); /* 0x04-0x63, never F24 itself */
            }
            if (step % 7 == 6) { nkeys = 0; mods = 0; fn = 0; } /* everything up now and then */
            MakeReport(r, mods, keys, nkeys, fn);
            Send(&g, &l, m, &w, r);
            memset(expect, 0, sizeof(expect));
            for (i = 0; i < 8; i++) {
                if (mods & (1u << i)) expect[0xE0 + i] = 1;
            }
            for (i = 0; i < nkeys; i++) {
                expect[keys[i]] = 1;
            }
            if (fn && m != FnRemapNone) {
                expect[m == FnRemapLeftCtrl ? 0xE0 : 0x73] = 1;
            }
            for (i = 0; i < 256; i++) {
                if (expect[i] != w.Down[i]) ok = 0;
            }
            CHECK(ok);
        }
        CHECK_EQ(w.TranslateFailures, 0);
    }
}

/* Windows' own driver (Fn bit passed through): a key released while globe is held stays held in Windows.
   FnMapping=None did the same up to 1.3.0.0; since 1.4.0.0 None drops the Fn bit, so the key comes up. */
TEST(ModeNone_GlobeDoesNothing_NoKeyStuck)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t r[10], a = 0x04;

    memset(&w, 0, sizeof(w)); /* Windows' own driver */
    MakeReport(r, 0, NULL, 0, 1); WindowsGets(&w, r, 10);
    MakeReport(r, 0, &a, 1, 1); WindowsGets(&w, r, 10);
    MakeReport(r, 0, NULL, 0, 1); WindowsGets(&w, r, 10);
    CHECK_EQ(w.Down[0x04], 1);
    CHECK(w.TranslateFailures > 0);

    memset(&w, 0, sizeof(w)); /* the driver with FnMapping=None */
    FnRemapGuardInit(&g);
    MakeReport(r, 0, NULL, 0, 1); Send(&g, &l, FnRemapNone, &w, r);
    CHECK_EQ(WindowsAnyDown(&w), 0); /* globe alone: nothing at all */
    MakeReport(r, 0, &a, 1, 1); Send(&g, &l, FnRemapNone, &w, r);
    CHECK_EQ(w.Down[0x04], 1);
    MakeReport(r, 0, NULL, 0, 1); Send(&g, &l, FnRemapNone, &w, r);
    CHECK_EQ(w.Down[0x04], 0);
    CHECK_EQ(w.TranslateFailures, 0);
}

/* The kill switch while globe and A are held: Ctrl goes up at once, A stays (it is held), and the
   keyboard's next report is taken in full. */
TEST(Guard_KillSwitch_WhileGlobeAndKeyHeld)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t r[10], out[FNREMAP_GUARD_REPORT_BYTES], a = 0x04;
    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeReport(r, 0, &a, 1, 1);
    Send(&g, &l, FnRemapLeftCtrl, &w, r);
    CHECK_EQ(WindowsCtrlDown(&w), 1);
    WindowsGets(&w, out, FnRemapGuardRemap(&g, &l, FnRemapNone, out, sizeof(out)));
    CHECK_EQ(WindowsCtrlDown(&w), 0);
    CHECK_EQ(w.Down[0x04], 1);
    MakeReport(r, 0, NULL, 0, 0);
    Send(&g, &l, FnRemapNone, &w, r);
    CHECK_EQ(WindowsAnyDown(&w), 0);
    CHECK_EQ(w.TranslateFailures, 0);
}

/* The opt-in trace: report ID, length and the Fn bit only; oldest first; keeps the last 48 events. */
TEST(Trace_FnBitIdAndLengthOnly)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_TRACE t;
    char text[2048];
    uint8_t r[10], keys[2] = { 0x1B, 0x04 };
    int i;
    memset(&t, 0, sizeof(t));
    MakeReport(r, 0x01, keys, 2, 1);
    CHECK_EQ(FnRemapTraceFn(&l, r, 10), 1);
    CHECK_EQ(FnRemapTraceFn(&l, r, 9), FNREMAP_TRACE_NONE);
    CHECK_EQ(FnRemapTraceReportId(&l, r, 10), 1);
    FnRemapTraceAdd(&t, 1234, FnRemapTraceInterrupt, FnRemapTraceReportId(&l, r, 10), 10, FnRemapTraceFn(&l, r, 10), 0,
                    FnRemapLeftCtrl);
    FnRemapTraceAdd(&t, 1500, FnRemapTracePollFailed, 0, 0, FNREMAP_TRACE_NONE, FNREMAP_TRACE_NONE, FnRemapLeftCtrl);
    FnRemapTraceAdd(&t, 1600, FnRemapTraceRemap, 0x01, 10, FNREMAP_TRACE_NONE, 0, FnRemapNone);
    FnRemapTraceFormat(&t, text, sizeof(text));
    CHECK(strcmp(text, "events=3; 1234 int id=01 len=10 fn=1>0 LeftCtrl; 1500 pollfail id=00 len=0 fn=->- LeftCtrl; "
                       "1600 remap id=01 len=10 fn=->0 None") == 0);
    CHECK(strstr(text, "1B") == NULL && strstr(text, "04") == NULL); /* no key codes */

    for (i = 0; i < 100; i++) {
        FnRemapTraceAdd(&t, (uint32_t)(2000 + i), FnRemapTraceInterrupt, 0x52, 2, FNREMAP_TRACE_NONE, FNREMAP_TRACE_NONE,
                        FnRemapLeftCtrl);
    }
    FnRemapTraceFormat(&t, text, sizeof(text));
    CHECK(strncmp(text, "events=103; 2052 int id=52", 26) == 0);
    CHECK(strstr(text, "; 2099 int id=52 len=2 fn=->- LeftCtrl") != NULL);
    CHECK_EQ(FnRemapTraceFormat(&t, text, 8), 7); /* truncated, still NUL-terminated */
    CHECK(strcmp(text, "events=") == 0);
    CHECK_EQ(FnRemapTraceFormat(&t, text, 0), 0);
}

/* --- The lock key (driver 1.6.0.0) ------------------------------------------------------------ */

/* Report 1 of the keyboard's own USB descriptor and of its Bluetooth descriptor: lock = wire byte 9, 0x08. */
static void MakeLockReport(uint8_t* r, uint8_t mods, const uint8_t* keys, int nkeys, int fn, int lock)
{
    MakeReport(r, mods, keys, nkeys, fn);
    if (lock) {
        r[9] |= 0x08;
    }
}

TEST(Lock_Parse_UsbAndBluetoothLayouts)
{
    FNREMAP_LAYOUT usb = ParseReal0320();
    FNREMAP_LAYOUT bt = ParseBluetooth0320();
    FNREMAP_LAYOUT pub = Parse0320();

    /* The keyboard's own USB descriptor (4 December 2026): AL Terminal Lock at data bit 67. */
    CHECK_EQ(usb.HasLock, 1);
    CHECK_EQ(usb.LockBit, 67);
    CHECK_EQ(usb.HasArray, 1);
    CHECK_EQ(usb.ArrayBit, 16);
    CHECK_EQ(usb.ArrayCount, 6);
    CHECK_EQ(usb.DeleteKind, FnRemapF24Array);
    CHECK_EQ(usb.ArrayDeleteValue, 0x4C);
    CHECK_EQ(usb.FnBit, 65); /* globe unchanged */
    CHECK_EQ(usb.F24Kind, FnRemapF24Array);

    /* Bluetooth (SDP record): same bit; the key array stops at 0x65, which still holds Delete (0x4C). */
    CHECK_EQ(bt.HasLock, 1);
    CHECK_EQ(bt.LockBit, 67);
    CHECK_EQ(bt.HasArray, 1);
    CHECK_EQ(bt.ArrayBit, 16);
    CHECK_EQ(bt.ArrayCount, 6);
    CHECK_EQ(bt.ArrayEmptyValue, 0);
    CHECK_EQ(bt.DeleteKind, FnRemapF24Array);
    CHECK_EQ(bt.ArrayDeleteValue, 0x4C);
    CHECK_EQ(bt.F24Kind, FnRemapF24Unavailable); /* globe as F24 still has no place over Bluetooth */
    CHECK_EQ(bt.FnBit, 65);

    /* The published capability dump lists 0x19E before Menu. */
    CHECK_EQ(pub.LockBit, 66);

    /* A keyboard without the lock usage: nothing to do. */
    {
        FNREMAP_LAYOUT nk;
        CHECK_EQ(FnRemapParseDescriptor(kFnFF01NoF24, sizeof(kFnFF01NoF24), &nk), 1);
        CHECK_EQ(nk.HasLock, 0);
        CHECK_EQ(nk.DeleteKind, FnRemapF24Array); /* its array 0x00-0x65 has Delete */
    }
}

/* Lock key press and release, over the cable and over Bluetooth: Windows gets Delete (0x4C) down, then up,
   never Backspace (0x2A), never Ctrl, and kbdhid never fails a translation. */
TEST(Lock_DeleteDownUp_CableAndBluetooth)
{
    FNREMAP_LAYOUT layouts[2];
    int t;
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    for (t = 0; t < 2; t++) {
        const FNREMAP_LAYOUT* l = &layouts[t];
        FNREMAP_GUARD g;
        WINDOWS_VIEW w;
        uint8_t down[10], up[10], copy[10];
        int i;
        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        MakeLockReport(down, 0, NULL, 0, 0, 1);
        MakeLockReport(up, 0, NULL, 0, 0, 0);

        memcpy(copy, down, 10);
        CHECK_EQ(FnRemapApply(l, FnRemapLeftCtrl, copy, 10), 1);
        CHECK_EQ(copy[3], 0x4C);
        CHECK_EQ(copy[1], 0x00);
        CHECK_EQ(copy[9], 0x00);
        memcpy(copy, up, 10);
        CHECK_EQ(FnRemapApply(l, FnRemapLeftCtrl, copy, 10), 0); /* released: report as the keyboard sent it */
        CHECK(memcmp(copy, up, 10) == 0);

        for (i = 0; i < 50; i++) {
            Send(&g, l, FnRemapLeftCtrl, &w, down);
            CHECK_EQ(w.Down[0x4C], 1);
            CHECK_EQ(w.Down[0x2A], 0);
            CHECK_EQ(WindowsCtrlDown(&w), 0);
            Send(&g, l, FnRemapLeftCtrl, &w, up);
            CHECK_EQ(w.Down[0x4C], 0);
            CHECK_EQ(WindowsAnyDown(&w), 0);
        }
        CHECK_EQ(w.TranslateFailures, 0);
    }
}

/* Windows' own driver and driver 1.5.0.0 pass the lock bit up: kbdhid makes no key of it, and a key typed
   while it is held stays down in Windows. The 1.6.0.0 reports release it. */
TEST(Lock_Kbdhid_Repro_LockBitLeftIn_KeyStuck)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t r[10], a = 0x04;

    memset(&w, 0, sizeof(w)); /* no rewriting */
    MakeLockReport(r, 0, NULL, 0, 0, 1); WindowsGets(&w, r, 10);
    CHECK_EQ(WindowsAnyDown(&w), 0);          /* the lock key alone: nothing */
    MakeLockReport(r, 0, &a, 1, 0, 1); WindowsGets(&w, r, 10);
    MakeLockReport(r, 0, NULL, 0, 0, 1); WindowsGets(&w, r, 10);
    MakeLockReport(r, 0, NULL, 0, 0, 0); WindowsGets(&w, r, 10);
    CHECK_EQ(w.Down[0x04], 1);                /* A stuck */
    CHECK(w.TranslateFailures > 0);

    memset(&w, 0, sizeof(w)); /* 1.6.0.0, both lock settings */
    FnRemapGuardInit(&g);
    MakeLockReport(r, 0, &a, 1, 0, 1); Send(&g, &l, FNREMAP_MAKE_MODE(FnRemapLeftCtrl, 1), &w, r);
    CHECK_EQ(w.Down[0x04], 1);
    CHECK_EQ(w.Down[0x4C], 0);                /* LockMapping=None: no Delete */
    MakeLockReport(r, 0, NULL, 0, 0, 1); Send(&g, &l, FNREMAP_MAKE_MODE(FnRemapLeftCtrl, 1), &w, r);
    CHECK_EQ(w.Down[0x04], 0);
    MakeLockReport(r, 0, &a, 1, 0, 1); Send(&g, &l, FnRemapLeftCtrl, &w, r);
    CHECK_EQ(w.Down[0x04], 1);
    CHECK_EQ(w.Down[0x4C], 1);
    MakeLockReport(r, 0, NULL, 0, 0, 1); Send(&g, &l, FnRemapLeftCtrl, &w, r);
    CHECK_EQ(w.Down[0x04], 0);
    CHECK_EQ(w.Down[0x4C], 1);
    MakeLockReport(r, 0, NULL, 0, 0, 0); Send(&g, &l, FnRemapLeftCtrl, &w, r);
    CHECK_EQ(WindowsAnyDown(&w), 0);
    CHECK_EQ(w.TranslateFailures, 0);
}

/* Backspace is never touched: alone it goes up byte for byte, with the lock key it stays next to Delete. */
TEST(Lock_BackspaceUntouched)
{
    FNREMAP_LAYOUT layouts[2];
    int t;
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    for (t = 0; t < 2; t++) {
        const FNREMAP_LAYOUT* l = &layouts[t];
        FNREMAP_GUARD g;
        WINDOWS_VIEW w;
        uint8_t bs = 0x2A, r[10], copy[10];
        int mi;
        for (mi = 0; mi < 4; mi++) {
            FNREMAP_MODE m = mi == 0 ? FnRemapLeftCtrl : mi == 1 ? FnRemapF24 : mi == 2 ? FnRemapNone
                                                                                : FNREMAP_MAKE_MODE(FnRemapLeftCtrl, 1);
            MakeLockReport(r, 0, &bs, 1, 0, 0);
            memcpy(copy, r, 10);
            CHECK_EQ(FnRemapApply(l, m, r, 10), 0);
            CHECK(memcmp(r, copy, 10) == 0);
            MakeLockReport(r, 0x02, &bs, 1, 0, 0); /* Shift + Backspace, Option-style modifiers: as sent */
            memcpy(copy, r, 10);
            CHECK_EQ(FnRemapApply(l, m, r, 10), 0);
            CHECK(memcmp(r, copy, 10) == 0);
        }

        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        MakeLockReport(r, 0, &bs, 1, 0, 0); Send(&g, l, FnRemapLeftCtrl, &w, r);
        CHECK_EQ(w.Down[0x2A], 1); CHECK_EQ(w.Down[0x4C], 0);
        MakeLockReport(r, 0, &bs, 1, 0, 1); Send(&g, l, FnRemapLeftCtrl, &w, r);
        CHECK_EQ(w.Report[3], 0x2A); CHECK_EQ(w.Report[4], 0x4C);
        CHECK_EQ(w.Down[0x2A], 1); CHECK_EQ(w.Down[0x4C], 1);
        MakeLockReport(r, 0, NULL, 0, 0, 1); Send(&g, l, FnRemapLeftCtrl, &w, r); /* Backspace released first */
        CHECK_EQ(w.Down[0x2A], 0); CHECK_EQ(w.Down[0x4C], 1);
        MakeLockReport(r, 0, NULL, 0, 0, 0); Send(&g, l, FnRemapLeftCtrl, &w, r);
        CHECK_EQ(WindowsAnyDown(&w), 0);
        CHECK_EQ(w.TranslateFailures, 0);
    }
}

/* Globe and Fn behave exactly as in 1.5.0.0 when the lock key is not pressed, in every globe mode and both lock
   settings; with both held, both keys are added (globe + lock = Ctrl + Delete). */
TEST(Lock_GlobeAndFnUnchanged)
{
    FNREMAP_LAYOUT usb = ParseReal0320();
    FNREMAP_LAYOUT bt = ParseBluetooth0320();
    uint8_t k = 0x0E, r[10];
    int mi;
    for (mi = 0; mi < 3; mi++) {
        FNREMAP_MODE fnMode = mi == 0 ? FnRemapLeftCtrl : mi == 1 ? FnRemapF24 : FnRemapNone;
        int lockNone;
        for (lockNone = 0; lockNone < 2; lockNone++) {
            FNREMAP_MODE m = FNREMAP_MAKE_MODE(fnMode, lockNone);
            uint8_t a[10], b[10];
            MakeLockReport(a, 0, &k, 1, 1, 0);
            MakeLockReport(b, 0, &k, 1, 1, 0);
            CHECK_EQ(FnRemapApply(&usb, m, a, 10), 1);
            CHECK_EQ(FnRemapApply(&usb, fnMode, b, 10), 1); /* the globe part alone, as before */
            CHECK(memcmp(a, b, 10) == 0);
            CHECK_EQ(a[9], 0x00);
            CHECK_EQ(a[1], fnMode == FnRemapLeftCtrl ? 0x01 : 0x00);
            CHECK_EQ(a[4], fnMode == FnRemapF24 ? 0x73 : 0x00);
            MakeLockReport(a, 0, &k, 1, 1, 0);
            CHECK_EQ(FnRemapApply(&bt, m, a, 10), 1);
            CHECK_EQ(a[1], fnMode == FnRemapLeftCtrl ? 0x01 : 0x00);
            CHECK_EQ(a[4], 0x00);
            CHECK_EQ(a[9], 0x00);
            CHECK_EQ(FnRemapIsFnDown(&usb, b, 10), 0);
        }
    }

    /* Globe + lock: Ctrl + Delete (Left Ctrl mode), F24 + Delete (F24 mode, cable). */
    MakeLockReport(r, 0, NULL, 0, 1, 1);
    CHECK_EQ(FnRemapApply(&usb, FnRemapLeftCtrl, r, 10), 1);
    CHECK_EQ(r[1], 0x01); CHECK_EQ(r[3], 0x4C); CHECK_EQ(r[9], 0x00);
    MakeLockReport(r, 0, NULL, 0, 1, 1);
    CHECK_EQ(FnRemapApply(&usb, FnRemapF24, r, 10), 1);
    CHECK_EQ(r[1], 0x00); CHECK_EQ(r[3], 0x4C); CHECK_EQ(r[4], 0x73);
    MakeLockReport(r, 0, NULL, 0, 1, 1);
    CHECK_EQ(FnRemapApply(&bt, FnRemapF24, r, 10), 1);
    CHECK_EQ(r[3], 0x4C); CHECK_EQ(r[4], 0x00); /* no F24 over Bluetooth, Delete still */
    CHECK_EQ(FnRemapIsLockDown(&usb, r, 10), 0);

    /* The guard still polls for globe exactly as before, and not for a lock key that adds nothing. */
    {
        FNREMAP_GUARD g;
        WINDOWS_VIEW w;
        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        MakeLockReport(r, 0, NULL, 0, 1, 0);
        CHECK_EQ(Send(&g, &usb, FnRemapLeftCtrl, &w, r), FNREMAP_GUARD_FIRST_POLL_MS);
        MakeLockReport(r, 0, NULL, 0, 0, 0);
        CHECK_EQ(Send(&g, &usb, FnRemapLeftCtrl, &w, r), 0);
        MakeLockReport(r, 0, NULL, 0, 0, 1);
        CHECK_EQ(Send(&g, &usb, FNREMAP_MAKE_MODE(FnRemapNone, 1), &w, r), 0);
        CHECK_EQ(FnRemapGuardWantsPoll(&g, FNREMAP_MAKE_MODE(FnRemapNone, 1)), 0);
        CHECK_EQ(WindowsAnyDown(&w), 0);
    }
}

/* Six keys held: Delete waits for a free slot, as F24 does; rollover is passed on as it is. */
TEST(Lock_FullArray_DeleteWaits)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    uint8_t six[6] = { 4, 5, 6, 7, 8, 9 }, five[5] = { 4, 5, 6, 7, 8 }, roll[6] = { 1, 1, 1, 1, 1, 1 };
    uint8_t r[10], copy[10];
    MakeLockReport(r, 0, six, 6, 0, 1);
    memcpy(copy, r, 10);
    copy[9] = 0;
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, 10), 1);
    CHECK(memcmp(r, copy, 10) == 0);
    MakeLockReport(r, 0, five, 5, 0, 1);
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, 10), 1);
    CHECK_EQ(r[8], 0x4C);
    MakeLockReport(r, 0, roll, 6, 0, 1);
    memcpy(copy, r, 10);
    copy[9] = 0;
    CHECK_EQ(FnRemapApply(&l, FnRemapLeftCtrl, r, 10), 1);
    CHECK(memcmp(r, copy, 10) == 0);
}

/* The key-state guard covers the lock key too: a lost release is put right by two polls that agree, the
   kill switch (LockMapping=None) and the keys-up report release Delete at once. */
TEST(Lock_Guard_LostRelease_KillSwitch_KeysUp)
{
    FNREMAP_LAYOUT l = ParseBluetooth0320();
    FNREMAP_GUARD g;
    WINDOWS_VIEW w;
    uint8_t down[10], up[10], out[FNREMAP_GUARD_REPORT_BYTES];
    uint32_t next = 0;

    memset(&w, 0, sizeof(w));
    FnRemapGuardInit(&g);
    MakeLockReport(down, 0, NULL, 0, 0, 1);
    MakeLockReport(up, 0, NULL, 0, 0, 0);
    CHECK_EQ(Send(&g, &l, FnRemapLeftCtrl, &w, down), FNREMAP_GUARD_FIRST_POLL_MS);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 1);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, down, &next), 0); /* GET_REPORT shows the lock key: trusted */
    CHECK_EQ(g.Trust, FnRemapTrustYes);
    CHECK_EQ(next, FNREMAP_GUARD_POLL_MS);
    /* the release report is lost */
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, up, &next), 0); /* first answer: wait for a second */
    CHECK_EQ(w.Down[0x4C], 1);
    CHECK_EQ(Poll(&g, &l, FnRemapLeftCtrl, &w, up, &next), 10);
    CHECK_EQ(w.Down[0x4C], 0);
    CHECK_EQ(next, 0);
    CHECK_EQ(g.Stats.Corrections, 1);

    /* Kill switch while held. */
    Send(&g, &l, FnRemapLeftCtrl, &w, down);
    CHECK_EQ(w.Down[0x4C], 1);
    WindowsGets(&w, out, FnRemapGuardRemap(&g, &l, FNREMAP_MAKE_MODE(FnRemapLeftCtrl, 1), out, sizeof(out)));
    CHECK_EQ(w.Down[0x4C], 0);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FNREMAP_MAKE_MODE(FnRemapLeftCtrl, 1)), 0);
    WindowsGets(&w, out, FnRemapGuardRemap(&g, &l, FnRemapLeftCtrl, out, sizeof(out))); /* and back */
    CHECK_EQ(w.Down[0x4C], 1);

    /* Keys-up on stop or removal. */
    WindowsGets(&w, out, FnRemapGuardKeysUp(&g, &l, 1, out, sizeof(out)));
    CHECK_EQ(WindowsAnyDown(&w), 0);
    CHECK_EQ(FnRemapGuardWantsPoll(&g, FnRemapLeftCtrl), 0);
    CHECK_EQ(w.TranslateFailures, 0);
}

/* Random lock/globe/modifier/key sequences on both layouts: Windows holds exactly the keyboard's keys, plus
   Ctrl while globe is down and Delete while the lock key is down (if a slot is free). */
TEST(Lock_RandomSequences_WindowsMatchesKeyboard)
{
    FNREMAP_LAYOUT layouts[2];
    int t, lockNone, step, i;
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    for (t = 0; t < 2; t++) {
        for (lockNone = 0; lockNone < 2; lockNone++) {
            FNREMAP_MODE m = FNREMAP_MAKE_MODE(FnRemapLeftCtrl, lockNone);
            FNREMAP_GUARD g;
            WINDOWS_VIEW w;
            memset(&w, 0, sizeof(w));
            FnRemapGuardInit(&g);
            for (step = 0; step < 10000; step++) {
                uint8_t keys[5], r[10], expect[256];
                int nkeys = (int)(NextRand() % 6), fn = (NextRand() % 3) == 0, lock = (NextRand() % 3) == 0, ok = 1;
                uint8_t mods = (uint8_t)(NextRand() & 0xFF);
                for (i = 0; i < nkeys; i++) {
                    keys[i] = (uint8_t)(4 + NextRand() % 0x60); /* 0x04-0x63, Backspace among them */
                    if (keys[i] == 0x4C) keys[i] = 0x2A;
                }
                if (step % 7 == 6) { nkeys = 0; mods = 0; fn = 0; lock = 0; }
                MakeLockReport(r, mods, keys, nkeys, fn, lock);
                Send(&g, &layouts[t], m, &w, r);
                memset(expect, 0, sizeof(expect));
                for (i = 0; i < 8; i++) {
                    if (mods & (1u << i)) expect[0xE0 + i] = 1;
                }
                for (i = 0; i < nkeys; i++) {
                    expect[keys[i]] = 1;
                }
                if (fn) expect[0xE0] = 1;
                if (lock && !lockNone && nkeys < 6) expect[0x4C] = 1;
                for (i = 0; i < 256; i++) {
                    if (expect[i] != w.Down[i]) ok = 0;
                }
                CHECK(ok);
            }
            CHECK_EQ(w.TranslateFailures, 0);
        }
    }
}

TEST(Lock_ParseLockMode_Names)
{
    CHECK_EQ(FnRemapParseLockMode(NULL), 0);
    CHECK_EQ(FnRemapParseLockMode(""), 0);
    CHECK_EQ(FnRemapParseLockMode("Delete"), 0);
    CHECK_EQ(FnRemapParseLockMode("delete"), 0);
    CHECK_EQ(FnRemapParseLockMode("0"), 0);
    CHECK_EQ(FnRemapParseLockMode("None"), 1);
    CHECK_EQ(FnRemapParseLockMode(" none "), 1);
    CHECK_EQ(FnRemapParseLockMode("OFF"), 1);
    CHECK_EQ(FnRemapParseLockMode("Nothing"), 1);
    CHECK_EQ(FnRemapParseLockMode("1"), 1);
    CHECK_EQ(FnRemapParseLockMode("Backspace"), 0);
    CHECK_EQ(FnRemapParseLockMode("a-very-long-value-that-is-not-a-mapping-name"), 0);
    CHECK_EQ(FnRemapLockModeFromNumber(0), 0);
    CHECK_EQ(FnRemapLockModeFromNumber(1), 1);
    CHECK_EQ(FnRemapLockModeFromNumber(7), 0);
    CHECK_EQ(FNREMAP_FN_MODE(FNREMAP_MAKE_MODE(FnRemapF24, 1)), FnRemapF24);
    CHECK_EQ(FNREMAP_LOCK_DELETE(FNREMAP_MAKE_MODE(FnRemapF24, 1)), 0);
    CHECK_EQ(FNREMAP_LOCK_DELETE(FnRemapNone), 1);
    CHECK(strcmp(FnRemapModeName(FNREMAP_MAKE_MODE(FnRemapNone, 1)), "None") == 0);
}

/* --- The modifier swap (driver 1.7.0.0) ------------------------------------------------------- */

/* What the swap should do to the modifier byte (bit n = usage 0xE0 + n). */
static uint8_t SwappedMods(uint8_t m, int swap)
{
    int a = -1, b = -1, c = -1, d = -1;
    uint8_t out = m;
    if (swap == (int)FnRemapSwapCommandOption) { a = 3; b = 2; c = 7; d = 6; }
    if (swap == (int)FnRemapSwapCommandControl) { a = 3; b = 0; c = 7; d = 4; }
    if (a < 0) {
        return m;
    }
    out = (uint8_t)(out & ~((1u << a) | (1u << b) | (1u << c) | (1u << d)));
    if (m & (1u << a)) out |= (uint8_t)(1u << b);
    if (m & (1u << b)) out |= (uint8_t)(1u << a);
    if (m & (1u << c)) out |= (uint8_t)(1u << d);
    if (m & (1u << d)) out |= (uint8_t)(1u << c);
    return out;
}

static const int kSwaps[3] = { 0, (int)FnRemapSwapCommandOption, (int)FnRemapSwapCommandControl };

TEST(Mods_Parse_UsbAndBluetoothLayouts)
{
    FNREMAP_LAYOUT layouts[3];
    int t, i;
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    layouts[2] = Parse0320();
    for (t = 0; t < 3; t++) {
        CHECK_EQ(layouts[t].HasModifiers, 1);
        for (i = 0; i < 8; i++) {
            CHECK_EQ(layouts[t].ModifierBit[i], (uint32_t)i); /* data byte 0, bit n = usage 0xE0 + n */
        }
    }
}

/* Every globe mode, both lock settings, every swap, all 256 modifier states, globe and the lock key up or down,
   over the cable and over Bluetooth: the modifiers trade places, globe adds Left Ctrl after the swap, the lock
   key adds Delete, and nothing else in the report changes. */
TEST(Mods_Swap_EveryModeAndModifierState)
{
    FNREMAP_LAYOUT layouts[2];
    uint8_t k = 0x0E;
    int t, fi, lockNone, si, mods, fn, lock;
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    for (t = 0; t < 2; t++) {
        for (fi = 0; fi < 3; fi++) {
            FNREMAP_MODE fnMode = fi == 0 ? FnRemapLeftCtrl : fi == 1 ? FnRemapF24 : FnRemapNone;
            for (lockNone = 0; lockNone < 2; lockNone++) {
                for (si = 0; si < 3; si++) {
                    FNREMAP_MODE m = FNREMAP_WITH_LAYOUT(FNREMAP_MAKE_MODE(fnMode, lockNone), kSwaps[si]);
                    CHECK_EQ(FNREMAP_MOD_LAYOUT(m), kSwaps[si]);
                    CHECK_EQ(FNREMAP_FN_MODE(m), fnMode);
                    CHECK_EQ(FNREMAP_LOCK_DELETE(m), !lockNone);
                    for (mods = 0; mods < 256; mods++) {
                        for (fn = 0; fn < 2; fn++) {
                            for (lock = 0; lock < 2; lock++) {
                                uint8_t r[10], before[10], expectMods;
                                int ret;
                                MakeLockReport(r, (uint8_t)mods, &k, 1, fn, lock);
                                memcpy(before, r, 10);
                                ret = FnRemapApply(&layouts[t], m, r, 10);
                                expectMods = SwappedMods((uint8_t)mods, kSwaps[si]);
                                if (fn && fnMode == FnRemapLeftCtrl) expectMods |= 0x01;
                                CHECK_EQ(r[1], expectMods);
                                CHECK_EQ(r[3], 0x0E);
                                CHECK_EQ(r[4], (lock && !lockNone) ? 0x4C
                                                                    : (fn && fnMode == FnRemapF24 && t == 0) ? 0x73 : 0x00);
                                CHECK_EQ(r[9], 0x00);
                                CHECK_EQ(ret, memcmp(before, r, 10) != 0);
                            }
                        }
                    }
                }
            }
        }
    }
}

/* Swap Command and Option: a lone tap of Option is a real Left GUI press and release in Windows (Start opens),
   and Command is Alt; the keys Windows holds never include the physical ones. */
TEST(Mods_LoneOptionTap_IsRealLeftGui)
{
    FNREMAP_LAYOUT layouts[2];
    int t, i;
    FNREMAP_MODE m = FNREMAP_WITH_LAYOUT(FnRemapLeftCtrl, FnRemapSwapCommandOption);
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    for (t = 0; t < 2; t++) {
        FNREMAP_GUARD g;
        WINDOWS_VIEW w;
        uint8_t r[10], tab = 0x2B;
        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        for (i = 0; i < 20; i++) {
            MakeReport(r, 0x04, NULL, 0, 0); /* Left Option down */
            CHECK_EQ(Send(&g, &layouts[t], m, &w, r), 0); /* nothing for the guard to watch */
            CHECK_EQ(w.Down[0xE3], 1);
            CHECK_EQ(w.Down[0xE2], 0);
            CHECK_EQ(w.Report[1], 0x08);
            MakeReport(r, 0x00, NULL, 0, 0);
            Send(&g, &layouts[t], m, &w, r);
            CHECK_EQ(WindowsAnyDown(&w), 0);
        }
        MakeReport(r, 0x08, &tab, 1, 0); /* Left Command + Tab = Alt + Tab */
        Send(&g, &layouts[t], m, &w, r);
        CHECK_EQ(w.Down[0xE2], 1); CHECK_EQ(w.Down[0xE3], 0); CHECK_EQ(w.Down[0x2B], 1);
        MakeReport(r, 0x80, NULL, 0, 0); /* Right Command alone = Right Alt */
        Send(&g, &layouts[t], m, &w, r);
        CHECK_EQ(w.Down[0xE6], 1); CHECK_EQ(w.Down[0xE7], 0); CHECK_EQ(w.Down[0xE2], 0);
        MakeReport(r, 0x40, NULL, 0, 0); /* Right Option alone = Right GUI */
        Send(&g, &layouts[t], m, &w, r);
        CHECK_EQ(w.Down[0xE7], 1); CHECK_EQ(w.Down[0xE6], 0);
        MakeReport(r, 0x00, NULL, 0, 0);
        Send(&g, &layouts[t], m, &w, r);
        CHECK_EQ(WindowsAnyDown(&w), 0);
        CHECK_EQ(w.TranslateFailures, 0);
    }
}

/* Globe stays Left Ctrl in every layout, also when the physical Control key is swapped away; globe + the lock
   key is still Ctrl + Delete; Shift is never touched. */
TEST(Mods_GlobeAndLock_WithSwap)
{
    FNREMAP_LAYOUT l = ParseReal0320();
    uint8_t r[10];
    FNREMAP_MODE cc = FNREMAP_WITH_LAYOUT(FnRemapLeftCtrl, FnRemapSwapCommandControl);
    FNREMAP_MODE co = FNREMAP_WITH_LAYOUT(FnRemapLeftCtrl, FnRemapSwapCommandOption);

    MakeLockReport(r, 0x01, NULL, 0, 1, 0); /* physical Control + globe, Command/Control swapped */
    CHECK_EQ(FnRemapApply(&l, cc, r, 10), 1);
    CHECK_EQ(r[1], 0x09);                   /* Left GUI (from Control) + Left Ctrl (from globe) */
    MakeLockReport(r, 0x08, NULL, 0, 1, 0); /* physical Command + globe */
    CHECK_EQ(FnRemapApply(&l, cc, r, 10), 1);
    CHECK_EQ(r[1], 0x01);                   /* Command is Ctrl and globe is Ctrl: one Left Ctrl */
    MakeLockReport(r, 0x04, NULL, 0, 1, 1); /* Option + globe + lock, Command/Option swapped */
    CHECK_EQ(FnRemapApply(&l, co, r, 10), 1);
    CHECK_EQ(r[1], 0x09); CHECK_EQ(r[3], 0x4C); CHECK_EQ(r[9], 0x00);
    MakeLockReport(r, 0x22, NULL, 0, 0, 0); /* both Shifts: as sent in every layout */
    CHECK_EQ(FnRemapApply(&l, co, r, 10), 0);
    CHECK_EQ(r[1], 0x22);
    CHECK_EQ(FnRemapApply(&l, cc, r, 10), 0);
    CHECK_EQ(r[1], 0x22);
    MakeLockReport(r, 0x0C, NULL, 0, 0, 0); /* Command and Option together: still both, the swap changes nothing */
    CHECK_EQ(FnRemapApply(&l, co, r, 10), 0);
    CHECK_EQ(r[1], 0x0C);

    /* Without all eight modifier fields the swap does nothing (globe and lock still work). */
    l.HasModifiers = 0;
    MakeLockReport(r, 0x04, NULL, 0, 1, 1);
    CHECK_EQ(FnRemapApply(&l, co, r, 10), 1);
    CHECK_EQ(r[1], 0x05); CHECK_EQ(r[3], 0x4C);
    MakeLockReport(r, 0x04, NULL, 0, 0, 0);
    CHECK_EQ(FnRemapApply(&l, co, r, 10), 0);
    CHECK_EQ(r[1], 0x04);

    /* Other reports are never touched. */
    {
        uint8_t battery[3] = { 0x90, 0x08, 0x04 };
        FNREMAP_LAYOUT bt = ParseBluetooth0320();
        CHECK_EQ(FnRemapApply(&bt, co, battery, sizeof(battery)), 0);
        CHECK_EQ(battery[1], 0x08); CHECK_EQ(battery[2], 0x04);
    }
}

/* The layout changes while keys are held (the app writes ModifierLayout): the resend moves a held modifier
   to its new meaning at once, so nothing stays down; the guard's lost-release fix and the keys-up report work
   with a swap; the poll only runs for globe and the lock key, never for a swapped modifier. */
TEST(Mods_Guard_ChangeWhileHeld_LostRelease_KeysUp)
{
    FNREMAP_LAYOUT layouts[2];
    int t;
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    for (t = 0; t < 2; t++) {
        const FNREMAP_LAYOUT* l = &layouts[t];
        FNREMAP_MODE native = FnRemapLeftCtrl;
        FNREMAP_MODE co = FNREMAP_WITH_LAYOUT(FnRemapLeftCtrl, FnRemapSwapCommandOption);
        FNREMAP_MODE cc = FNREMAP_WITH_LAYOUT(FnRemapLeftCtrl, FnRemapSwapCommandControl);
        FNREMAP_GUARD g;
        WINDOWS_VIEW w;
        uint8_t r[10], up[10], out[FNREMAP_GUARD_REPORT_BYTES];
        uint32_t next = 0;
        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        MakeReport(up, 0, NULL, 0, 0);

        MakeReport(r, 0x04, NULL, 0, 0); /* Left Option held, no swap: Alt */
        Send(&g, l, native, &w, r);
        CHECK_EQ(w.Down[0xE2], 1);
        WindowsGets(&w, out, FnRemapGuardRemap(&g, l, co, out, sizeof(out)));
        CHECK_EQ(w.Down[0xE2], 0); CHECK_EQ(w.Down[0xE3], 1); /* now Left GUI */
        WindowsGets(&w, out, FnRemapGuardRemap(&g, l, cc, out, sizeof(out)));
        CHECK_EQ(w.Down[0xE2], 1); CHECK_EQ(w.Down[0xE3], 0); /* Option is Alt again under Command/Control */
        CHECK_EQ(FnRemapGuardRemap(&g, l, native, out, sizeof(out)), 0); /* same bytes: nothing to send */
        CHECK_EQ(FnRemapGuardWantsPoll(&g, co), 0);
        Send(&g, l, co, &w, up);
        CHECK_EQ(WindowsAnyDown(&w), 0);

        /* Globe + Option held under the swap, then every release is lost: two polls that agree fix it. */
        MakeReport(r, 0x04, NULL, 0, 1);
        CHECK_EQ(Send(&g, l, co, &w, r), FNREMAP_GUARD_FIRST_POLL_MS);
        CHECK_EQ(w.Down[0xE0], 1); CHECK_EQ(w.Down[0xE3], 1);
        CHECK_EQ(Poll(&g, l, co, &w, r, &next), 0);
        CHECK_EQ(g.Trust, FnRemapTrustYes);
        CHECK_EQ(Poll(&g, l, co, &w, up, &next), 0);
        CHECK_EQ(Poll(&g, l, co, &w, up, &next), 10);
        CHECK_EQ(WindowsAnyDown(&w), 0);

        /* Kill switch (globe None) while globe + Command are held under the swap: Ctrl goes, Alt stays. */
        MakeReport(r, 0x08, NULL, 0, 1);
        Send(&g, l, co, &w, r);
        CHECK_EQ(w.Down[0xE0], 1); CHECK_EQ(w.Down[0xE2], 1);
        WindowsGets(&w, out, FnRemapGuardRemap(&g, l, FNREMAP_WITH_LAYOUT(FnRemapNone, FnRemapSwapCommandOption), out,
                                               sizeof(out)));
        CHECK_EQ(w.Down[0xE0], 0); CHECK_EQ(w.Down[0xE2], 1);

        /* Keys-up on stop or removal releases the swapped keys too. */
        WindowsGets(&w, out, FnRemapGuardKeysUp(&g, l, 0, out, sizeof(out)));
        CHECK_EQ(WindowsAnyDown(&w), 0);
        CHECK_EQ(w.TranslateFailures, 0);
    }
}

/* Random sequences with random layout changes: Windows holds exactly the keyboard's keys with the modifiers
   swapped, plus Ctrl while globe is down and Delete while the lock key is down. */
TEST(Mods_RandomSequences_WindowsMatchesKeyboard)
{
    FNREMAP_LAYOUT layouts[2];
    int t, step, i;
    layouts[0] = ParseReal0320();
    layouts[1] = ParseBluetooth0320();
    for (t = 0; t < 2; t++) {
        FNREMAP_GUARD g;
        WINDOWS_VIEW w;
        int swap = 0;
        uint8_t mods = 0, keys[5], r[10], out[FNREMAP_GUARD_REPORT_BYTES];
        int nkeys = 0, fn = 0, lock = 0;
        memset(&w, 0, sizeof(w));
        FnRemapGuardInit(&g);
        for (step = 0; step < 20000; step++) {
            uint8_t expect[256], em;
            int ok = 1;
            if (NextRand() % 10 == 0) {
                swap = kSwaps[NextRand() % 3]; /* the app changed ModifierLayout: the driver resends */
                WindowsGets(&w, out, FnRemapGuardRemap(&g, &layouts[t], FNREMAP_WITH_LAYOUT(FnRemapLeftCtrl, swap), out,
                                                       sizeof(out)));
            } else {
                nkeys = (int)(NextRand() % 6);
                fn = (NextRand() % 3) == 0;
                lock = (NextRand() % 4) == 0;
                mods = (uint8_t)(NextRand() & 0xFF);
                for (i = 0; i < nkeys; i++) {
                    keys[i] = (uint8_t)(4 + NextRand() % 0x60);
                    if (keys[i] == 0x4C) keys[i] = 0x2A;
                }
                if (step % 7 == 6) { nkeys = 0; mods = 0; fn = 0; lock = 0; }
                MakeLockReport(r, mods, keys, nkeys, fn, lock);
                Send(&g, &layouts[t], FNREMAP_WITH_LAYOUT(FnRemapLeftCtrl, swap), &w, r);
            }
            memset(expect, 0, sizeof(expect));
            em = SwappedMods(mods, swap);
            for (i = 0; i < 8; i++) {
                if (em & (1u << i)) expect[0xE0 + i] = 1;
            }
            for (i = 0; i < nkeys; i++) {
                expect[keys[i]] = 1;
            }
            if (fn) expect[0xE0] = 1;
            if (lock && nkeys < 6) expect[0x4C] = 1;
            for (i = 0; i < 256; i++) {
                if (expect[i] != w.Down[i]) ok = 0;
            }
            CHECK(ok);
        }
        CHECK_EQ(w.TranslateFailures, 0);
    }
}

TEST(Mods_ParseModifierLayout_Names)
{
    CHECK_EQ(FnRemapParseModifierLayout(NULL), 0);
    CHECK_EQ(FnRemapParseModifierLayout(""), 0);
    CHECK_EQ(FnRemapParseModifierLayout("Native"), 0);
    CHECK_EQ(FnRemapParseModifierLayout("None"), 0);
    CHECK_EQ(FnRemapParseModifierLayout("0"), 0);
    CHECK_EQ(FnRemapParseModifierLayout("SwapCommandOption"), FnRemapSwapCommandOption);
    CHECK_EQ(FnRemapParseModifierLayout(" swapcommandoption "), FnRemapSwapCommandOption);
    CHECK_EQ(FnRemapParseModifierLayout("2"), FnRemapSwapCommandOption);
    CHECK_EQ(FnRemapParseModifierLayout("SwapCommandControl"), FnRemapSwapCommandControl);
    CHECK_EQ(FnRemapParseModifierLayout("1"), FnRemapSwapCommandControl);
    CHECK_EQ(FnRemapParseModifierLayout("SwapOptionCommand"), 0);
    CHECK_EQ(FnRemapParseModifierLayout("a-very-long-value-that-is-not-a-layout-name"), 0);
    CHECK_EQ(FnRemapModifierLayoutFromNumber(0), 0);
    CHECK_EQ(FnRemapModifierLayoutFromNumber(1), FnRemapSwapCommandControl);
    CHECK_EQ(FnRemapModifierLayoutFromNumber(2), FnRemapSwapCommandOption);
    CHECK_EQ(FnRemapModifierLayoutFromNumber(3), 0);
    CHECK(strcmp(FnRemapModifierLayoutName(FNREMAP_WITH_LAYOUT(FnRemapF24, FnRemapSwapCommandOption)), "SwapCommandOption") == 0);
    CHECK(strcmp(FnRemapModifierLayoutName(FNREMAP_WITH_LAYOUT(FnRemapF24, FnRemapSwapCommandControl)), "SwapCommandControl") == 0);
    CHECK(strcmp(FnRemapModifierLayoutName(FnRemapNone), "Native") == 0);
    /* The swap does not change the globe and lock parts, and the globe name ignores it. */
    CHECK_EQ(FNREMAP_FN_MODE(FNREMAP_WITH_LAYOUT(FNREMAP_MAKE_MODE(FnRemapNone, 1), FnRemapSwapCommandControl)), FnRemapNone);
    CHECK_EQ(FNREMAP_LOCK_DELETE(FNREMAP_WITH_LAYOUT(FNREMAP_MAKE_MODE(FnRemapNone, 1), FnRemapSwapCommandControl)), 0);
    CHECK_EQ(FNREMAP_MOD_LAYOUT(FNREMAP_WITH_LAYOUT(FNREMAP_WITH_LAYOUT(FnRemapF24, FnRemapSwapCommandControl), 0)), 0);
    CHECK(strcmp(FnRemapModeName(FNREMAP_WITH_LAYOUT(FnRemapF24, FnRemapSwapCommandOption)), "F24") == 0);
}

int main(void)
{
    RUN(Parse_MagicKeyboard0320_Layout);
    RUN(LeftCtrl_FnAlone_SetsLeftCtrl);
    RUN(LeftCtrl_FnPlusK_IsCtrlK);
    RUN(LeftCtrl_FnUp_ReportUnchanged);
    RUN(LeftCtrl_RealLeftCtrlHeld_OnlyFnCleared);
    RUN(LeftCtrl_OtherModifiersKept);
    RUN(LeftCtrl_ReleaseSequences_NoStuckCtrl);
    RUN(OtherReports_PassThroughByteForByte);
    RUN(ShortOrEmptyReports_Untouched);
    RUN(ModeNone_OnlyClearsFn);
    RUN(F24_FnAlone_AddsF24ToArray);
    RUN(F24_UsesFirstFreeSlot_AndKeepsKeys);
    RUN(F24_FullArrayOrRollover_OnlyFnCleared);
    RUN(F24_Release_RemovesF24);
    RUN(Property_OnlyMappedBitChanges);
    RUN(Parse_FF01FourByteUsage_PushPop_NoF24);
    RUN(Parse_NkroBitmapWithoutReportIds);
    RUN(Parse_FnInSeparateReport_NotRemapped);
    RUN(Parse_Malformed_Rejected);
    RUN(Fuzz_ParserAndApplyAreMemorySafe);
    RUN(ParseMode_Names);
    RUN(Ring_FifoOrder_DropOldest_Clear);
    RUN(Bluetooth_Parse_RealDescriptor_Layout);
    RUN(Bluetooth_ConstantFF00Byte_IsNotFn);
    RUN(Bluetooth_LeftCtrl_FnPlusK_AndRelease);
    RUN(Bluetooth_F24Mode_And_BatteryReport_Untouched);
    RUN(Ring_HoldsLongReports);
    RUN(Real_Descriptor_FnIsBit65_NotMenuOrEject);
    RUN(Guard_GlobeDownUp_CtrlUp);
    RUN(Guard_LostRelease_PollReleasesCtrl);
    RUN(Guard_LostReleases_PollSendsTrueState);
    RUN(Guard_StalePoll_NeverUndoesNewerReport);
    RUN(Guard_ReplayedGlobeReport_DoesNotKeepCtrlDown);
    RUN(Guard_PollDelays);
    RUN(Guard_UntrustedGetReport_PollingTurnsOff);
    RUN(Guard_LongHold_BadGetReport_NeverCutsCtrl);
    RUN(Guard_ArraySlotsMove_StillARelease);
    RUN(Guard_PollFailures);
    RUN(Guard_KeysUp_OnStopOrRemoval);
    RUN(Guard_ModeChange_ResendsLastReport);
    RUN(Guard_OtherReports_PassThrough_NotRemembered);
    RUN(Pipeline_LostReports_NeverLeaveCtrlDown);
    RUN(Kbdhid_Repro_FnBitLeftIn_CtrlNeverReleased);
    RUN(Kbdhid_GlobeRelease_AlwaysReleasesCtrl);
    RUN(Kbdhid_RandomSequences_WindowsMatchesKeyboard);
    RUN(ModeNone_GlobeDoesNothing_NoKeyStuck);
    RUN(Guard_KillSwitch_WhileGlobeAndKeyHeld);
    RUN(Trace_FnBitIdAndLengthOnly);
    RUN(Lock_Parse_UsbAndBluetoothLayouts);
    RUN(Lock_DeleteDownUp_CableAndBluetooth);
    RUN(Lock_Kbdhid_Repro_LockBitLeftIn_KeyStuck);
    RUN(Lock_BackspaceUntouched);
    RUN(Lock_GlobeAndFnUnchanged);
    RUN(Lock_FullArray_DeleteWaits);
    RUN(Lock_Guard_LostRelease_KillSwitch_KeysUp);
    RUN(Lock_RandomSequences_WindowsMatchesKeyboard);
    RUN(Lock_ParseLockMode_Names);
    RUN(Mods_Parse_UsbAndBluetoothLayouts);
    RUN(Mods_Swap_EveryModeAndModifierState);
    RUN(Mods_LoneOptionTap_IsRealLeftGui);
    RUN(Mods_GlobeAndLock_WithSwap);
    RUN(Mods_Guard_ChangeWhileHeld_LostRelease_KeysUp);
    RUN(Mods_RandomSequences_WindowsMatchesKeyboard);
    RUN(Mods_ParseModifierLayout_Names);

    printf("\n%d checks, %d failed\n", g_checks, g_failures);
    return g_failures == 0 ? 0 : 1;
}
