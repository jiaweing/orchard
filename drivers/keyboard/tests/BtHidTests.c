/*
 * Unit tests for drivers/keyboard/src/BtHid.c, the Bluetooth path of the Orchard keyboard driver
 * (1.5.0.0), together with FnRemap.c as the driver runs them. Plain C, no hardware:
 *     pwsh drivers/keyboard/build.ps1 -Test
 *
 * kSdpRecordA3203 is the Magic Keyboard A3203's HID service record as Windows cached it on the build PC
 * (BTHPORT\Parameters\Devices\<address>\CachedServices\00010000, 416 bytes). It holds the service name
 * strings and the HID attributes only; the Bluetooth address is not in it.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "../src/BtHid.h"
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

static const uint8_t kSdpRecordA3203[416] = {
    0x36, 0x01, 0x9D, 0x09, 0x00, 0x00, 0x0A, 0x00, 0x01, 0x00, 0x00, 0x09, 0x00, 0x01, 0x35, 0x03,
    0x19, 0x11, 0x24, 0x09, 0x00, 0x04, 0x35, 0x0D, 0x35, 0x06, 0x19, 0x01, 0x00, 0x09, 0x00, 0x11,
    0x35, 0x03, 0x19, 0x00, 0x11, 0x09, 0x00, 0x05, 0x35, 0x03, 0x19, 0x10, 0x02, 0x09, 0x00, 0x06,
    0x35, 0x09, 0x09, 0x65, 0x6E, 0x09, 0x00, 0x6A, 0x09, 0x01, 0x00, 0x09, 0x00, 0x09, 0x35, 0x08,
    0x35, 0x06, 0x19, 0x11, 0x24, 0x09, 0x01, 0x00, 0x09, 0x00, 0x0D, 0x35, 0x0F, 0x35, 0x0D, 0x35,
    0x06, 0x19, 0x01, 0x00, 0x09, 0x00, 0x13, 0x35, 0x03, 0x19, 0x00, 0x11, 0x09, 0x01, 0x00, 0x25,
    0x0E, 0x4D, 0x61, 0x67, 0x69, 0x63, 0x20, 0x4B, 0x65, 0x79, 0x62, 0x6F, 0x61, 0x72, 0x64, 0x09,
    0x01, 0x01, 0x25, 0x08, 0x4B, 0x65, 0x79, 0x62, 0x6F, 0x61, 0x72, 0x64, 0x09, 0x01, 0x02, 0x25,
    0x0A, 0x41, 0x70, 0x70, 0x6C, 0x65, 0x20, 0x49, 0x6E, 0x63, 0x2E, 0x09, 0x02, 0x00, 0x09, 0x03,
    0x14, 0x09, 0x02, 0x01, 0x09, 0x01, 0x11, 0x09, 0x02, 0x02, 0x08, 0x40, 0x09, 0x02, 0x03, 0x08,
    0x21, 0x09, 0x02, 0x04, 0x28, 0x01, 0x09, 0x02, 0x05, 0x28, 0x01, 0x09, 0x02, 0x06, 0x35, 0xC3,
    0x35, 0xC1, 0x08, 0x22, 0x25, 0xBD, 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x05, 0x07,
    0x15, 0x00, 0x25, 0x01, 0x19, 0xE0, 0x29, 0xE7, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02, 0x95, 0x05,
    0x75, 0x01, 0x05, 0x08, 0x19, 0x01, 0x29, 0x05, 0x91, 0x02, 0x95, 0x01, 0x75, 0x03, 0x91, 0x03,
    0x95, 0x08, 0x75, 0x01, 0x15, 0x00, 0x25, 0x01, 0x06, 0x00, 0xFF, 0x09, 0x03, 0x81, 0x03, 0x95,
    0x06, 0x75, 0x08, 0x15, 0x00, 0x25, 0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x81, 0x00, 0x95,
    0x01, 0x75, 0x01, 0x15, 0x00, 0x25, 0x01, 0x05, 0x0C, 0x09, 0x00, 0x81, 0x01, 0x95, 0x01, 0x75,
    0x01, 0x06, 0x01, 0xFF, 0x09, 0x03, 0x81, 0x02, 0x05, 0x0C, 0x09, 0x00, 0x95, 0x01, 0x75, 0x01,
    0x81, 0x01, 0x0A, 0x9E, 0x01, 0x95, 0x01, 0x75, 0x01, 0x81, 0x02, 0x95, 0x01, 0x75, 0x04, 0x81,
    0x03, 0x06, 0x02, 0xFF, 0x09, 0x55, 0x85, 0x55, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95,
    0x40, 0xB1, 0xA2, 0xC0, 0x06, 0x00, 0xFF, 0x09, 0x14, 0xA1, 0x01, 0x85, 0x90, 0x05, 0x84, 0x75,
    0x01, 0x95, 0x03, 0x15, 0x00, 0x25, 0x01, 0x09, 0x61, 0x05, 0x85, 0x09, 0x44, 0x09, 0x46, 0x81,
    0x02, 0x95, 0x05, 0x81, 0x01, 0x75, 0x08, 0x95, 0x01, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x09, 0x65,
    0x81, 0x02, 0xC0, 0x09, 0x02, 0x07, 0x35, 0x08, 0x35, 0x06, 0x09, 0x04, 0x09, 0x09, 0x01, 0x00,
    0x09, 0x02, 0x09, 0x28, 0x01, 0x09, 0x02, 0x0A, 0x28, 0x01, 0x09, 0x02, 0x0B, 0x09, 0x01, 0x00,
    0x09, 0x02, 0x0C, 0x09, 0x0F, 0xA0, 0x09, 0x02, 0x0D, 0x28, 0x01, 0x09, 0x02, 0x0E, 0x28, 0x01,
};

/* The second cached record of the same keyboard (PnP Information, no HID attributes). */
static const uint8_t kSdpPnpRecord[] = {
    0x35, 0x0E, 0x09, 0x00, 0x00, 0x0A, 0x00, 0x01, 0x00, 0x01, 0x09, 0x02, 0x01, 0x09, 0x00, 0x4C,
};

#define KEYBOARD_REPORT_BYTES 10

static size_t BuildFromRecord(uint8_t* Out, size_t OutSize)
{
    const uint8_t* descriptor;
    uint8_t country;
    uint16_t bcd;
    size_t length = BtHidSdpFindDescriptor(kSdpRecordA3203, sizeof(kSdpRecordA3203), &descriptor, &country, &bcd);
    return length ? BtHidBuildDescriptor(descriptor, length, Out, OutSize) : 0;
}

/* --------------------------------------------------------------------------------------------- */

TEST(Transport_FromHardwareId)
{
    /* USB: the 1.4.0.0 path for every USB hardware ID. */
    CHECK_EQ(BtHidTransportFromHardwareId("USB\\VID_05AC&PID_0320&REV_0410&MI_01"), OrchardTransportUsb);
    CHECK_EQ(BtHidTransportFromHardwareId("USB\\VID_05AC&PID_0320&MI_01"), OrchardTransportUsb);
    CHECK_EQ(BtHidTransportFromHardwareId("usb\\vid_05ac&pid_0322&mi_01"), OrchardTransportUsb);
    /* Bluetooth: the keyboard collection, as Windows writes it (lower-case GUID, "Col01"). */
    CHECK_EQ(BtHidTransportFromHardwareId("HID\\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01"),
             OrchardTransportBluetooth);
    CHECK_EQ(BtHidTransportFromHardwareId("HID\\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0320&COL01"),
             OrchardTransportBluetooth);
    /* Never the driver's own child, another collection, or a USB HID collection. */
    CHECK_EQ(BtHidTransportFromHardwareId("HID\\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col01&Col01"),
             OrchardTransportUnknown);
    CHECK_EQ(BtHidTransportFromHardwareId("HID\\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320&Col02"),
             OrchardTransportUnknown);
    CHECK_EQ(BtHidTransportFromHardwareId("HID\\{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0320"),
             OrchardTransportUnknown);
    CHECK_EQ(BtHidTransportFromHardwareId("HID\\VID_05AC&PID_0320&MI_01&Col01"), OrchardTransportUnknown);
    CHECK_EQ(BtHidTransportFromHardwareId("HID\\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02046d_PID&b023&Col01"),
             OrchardTransportUnknown);
    CHECK_EQ(BtHidTransportFromHardwareId(""), OrchardTransportUnknown);
    CHECK_EQ(BtHidTransportFromHardwareId(NULL), OrchardTransportUnknown);
}

TEST(Address_FromInstanceId)
{
    char a[13];
    CHECK(BtHidAddressFromInstanceId("BTHENUM\\{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0320\\7&1B605E42&0&3809FB3B9161_C00000000", a));
    CHECK(strcmp(a, "3809fb3b9161") == 0);
    CHECK(BtHidAddressFromInstanceId("BTHENUM\\X\\8&2&0&a1b2c3d4e5f6", a));
    CHECK(strcmp(a, "a1b2c3d4e5f6") == 0);
    CHECK(!BtHidAddressFromInstanceId("BTHENUM\\X\\7&1B605E42&0&3809FB3B916_C00000000", a)); /* 11 digits */
    CHECK(!BtHidAddressFromInstanceId("BTHENUM\\X\\7&1B605E42&0&3809FB3B9161X", a));
    CHECK(!BtHidAddressFromInstanceId("BTHENUM\\X\\7&1B605E42&0&3809FB3G9161_C0", a));
    CHECK(!BtHidAddressFromInstanceId(NULL, a));
    CHECK(a[0] == 0);
}

TEST(Sdp_RealRecord_FindsDescriptor)
{
    const uint8_t* descriptor = NULL;
    uint8_t country = 0xEE;
    uint16_t bcd = 0;
    size_t length = BtHidSdpFindDescriptor(kSdpRecordA3203, sizeof(kSdpRecordA3203), &descriptor, &country, &bcd);
    CHECK_EQ(length, 189);
    CHECK(descriptor == kSdpRecordA3203 + 182);
    CHECK_EQ(country, 0x21);
    CHECK_EQ(bcd, 0x0111);
    CHECK(length >= BtHidBuiltinA3203Length && memcmp(descriptor, BtHidBuiltinA3203, BtHidBuiltinA3203Length) == 0);

    /* A record without HIDDescriptorList: nothing. */
    CHECK_EQ(BtHidSdpFindDescriptor(kSdpPnpRecord, sizeof(kSdpPnpRecord), &descriptor, &country, &bcd), 0);
    CHECK(descriptor == NULL);
    /* Truncated anywhere: nothing, and no read past the end (AddressSanitizer). */
    {
        size_t cut;
        for (cut = 0; cut < sizeof(kSdpRecordA3203); cut++) {
            uint8_t* copy = (uint8_t*)malloc(cut ? cut : 1);
            memcpy(copy, kSdpRecordA3203, cut);
            CHECK_EQ(BtHidSdpFindDescriptor(copy, cut, &descriptor, &country, &bcd), 0);
            free(copy);
        }
    }
}

TEST(Build_RealRecord_KeyboardPlusGuardCollection)
{
    uint8_t built[BTHID_MAX_DESCRIPTOR];
    FNREMAP_LAYOUT layout;
    size_t n = BuildFromRecord(built, sizeof(built));

    /* The keyboard collection byte for byte (it starts the device descriptor, so no globals in front)... */
    CHECK_EQ(n, BtHidBuiltinA3203Length + 23);
    CHECK(memcmp(built, BtHidBuiltinA3203, BtHidBuiltinA3203Length) == 0);
    /* ...then the vendor collection, feature report 0xFE only. The battery collection is not copied. */
    CHECK_EQ(BtHidGuardReportId(built, n), 0xFE);
    {
        size_t i;
        int battery = 0;
        for (i = 0; i + 1 < n; i++) {
            battery |= built[i] == 0x85 && built[i + 1] == 0x90;
        }
        CHECK(!battery);
    }

    CHECK(FnRemapParseDescriptor(built, n, &layout));
    CHECK(layout.Valid);
    CHECK(layout.UsesReportIds);
    CHECK_EQ(layout.ReportId, 1);
    CHECK_EQ(layout.FnUsage, FNREMAP_FN_USAGE_HPVENDOR2);
    CHECK_EQ(layout.FnBit, 65);
    CHECK_EQ(layout.LeftCtrlBit, 0);
    CHECK_EQ(layout.ReportBits, 72);
    /* The appended collection has no input report, so reads stay one keyboard report long. */
    CHECK_EQ(layout.MaxInputReportBytes, KEYBOARD_REPORT_BYTES);

    /* The built-in fallback gives the same result. */
    {
        uint8_t fallback[BTHID_MAX_DESCRIPTOR];
        size_t m = BtHidBuildDescriptor(BtHidBuiltinA3203, BtHidBuiltinA3203Length, fallback, sizeof(fallback));
        CHECK_EQ(m, n);
        CHECK(memcmp(fallback, built, n) == 0);
    }
}

TEST(Build_SameLayoutAsTheWholeDeviceDescriptor)
{
    const uint8_t* descriptor;
    uint8_t country;
    uint16_t bcd;
    FNREMAP_LAYOUT whole, cut;
    uint8_t built[BTHID_MAX_DESCRIPTOR];
    size_t length = BtHidSdpFindDescriptor(kSdpRecordA3203, sizeof(kSdpRecordA3203), &descriptor, &country, &bcd);
    size_t n = BtHidBuildDescriptor(descriptor, length, built, sizeof(built));
    CHECK(FnRemapParseDescriptor(descriptor, length, &whole));
    CHECK(FnRemapParseDescriptor(built, n, &cut));
    CHECK_EQ(cut.Valid, whole.Valid);
    CHECK_EQ(cut.ReportId, whole.ReportId);
    CHECK_EQ(cut.FnBit, whole.FnBit);
    CHECK_EQ(cut.FnUsage, whole.FnUsage);
    CHECK_EQ(cut.LeftCtrlBit, whole.LeftCtrlBit);
    CHECK_EQ(cut.ReportBits, whole.ReportBits);
    CHECK_EQ(cut.F24Kind, whole.F24Kind);
    CHECK_EQ(cut.ArrayBit, whole.ArrayBit);
    CHECK_EQ(cut.ArrayCount, whole.ArrayCount);
}

/* Keyboard as the second collection, relying on Logical Minimum/Maximum, Report Size and Report Count
   set by the first one: the built descriptor repeats them in front. */
TEST(Build_KeyboardSecond_CarriesGlobals)
{
    static const uint8_t kTwo[] = {
        0x06, 0x00, 0xFF, 0x09, 0x14, 0xA1, 0x01, 0x85, 0x90, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08,
        0x09, 0x61, 0x81, 0x02, 0xC0,
        /* keyboard: no Logical Min/Max, no size/count before the modifiers */
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x81, 0x02,
        0x75, 0x08, 0x95, 0x01, 0x81, 0x03,
        0x95, 0x06, 0x26, 0xFF, 0x00, 0x19, 0x00, 0x29, 0xFF, 0x81, 0x00,
        0x75, 0x01, 0x95, 0x01, 0x25, 0x01, 0x06, 0x01, 0xFF, 0x09, 0x03, 0x81, 0x02, 0x95, 0x07, 0x81, 0x03,
        0xC0,
    };
    uint8_t built[BTHID_MAX_DESCRIPTOR];
    FNREMAP_LAYOUT whole, cut;
    size_t n = BtHidBuildDescriptor(kTwo, sizeof(kTwo), built, sizeof(built));
    CHECK(n > 0);
    CHECK(FnRemapParseDescriptor(kTwo, sizeof(kTwo), &whole));
    CHECK(FnRemapParseDescriptor(built, n, &cut));
    CHECK(whole.Valid && cut.Valid);
    CHECK_EQ(cut.FnBit, whole.FnBit);
    CHECK_EQ(cut.LeftCtrlBit, whole.LeftCtrlBit);
    CHECK_EQ(cut.ReportBits, whole.ReportBits);
    CHECK_EQ(cut.MaxInputReportBytes, 10);
    /* 0x90 is used by the first collection only, so it does not stop 0xFE being picked. */
    CHECK_EQ(BtHidGuardReportId(built, n), 0xFE);
    /* Starts with the carried globals: Usage Page FF00, Logical Min 0, Logical Max 1, Report Size 1,
       Report ID 0x90, Report Count 8. */
    CHECK(built[0] == 0x06 && built[1] == 0x00 && built[2] == 0xFF);
}

TEST(Build_PicksAFreeReportId)
{
    /* A keyboard collection that already uses 0xFE and 0xFD. */
    static const uint8_t kIds[] = {
        0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00,
        0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02, 0x85, 0xFE, 0x95, 0x08, 0x81, 0x03, 0x85, 0xFD,
        0x81, 0x03, 0xC0,
    };
    uint8_t built[BTHID_MAX_DESCRIPTOR];
    size_t n = BtHidBuildDescriptor(kIds, sizeof(kIds), built, sizeof(built));
    CHECK(n > 0);
    CHECK_EQ(BtHidGuardReportId(built, n), 0xFC);
}

TEST(Build_Rejects)
{
    uint8_t built[BTHID_MAX_DESCRIPTOR];
    static const uint8_t kConsumerOnly[] = { 0x05, 0x0C, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x02, 0x15, 0x00, 0x25, 0x01,
                                             0x75, 0x01, 0x95, 0x08, 0x09, 0xCD, 0x81, 0x02, 0xC0 };
    static const uint8_t kNoIds[] = { 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15,
                                      0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02, 0xC0 };
    static const uint8_t kPush[] = { 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0xA4, 0x75, 0x01, 0xB4, 0xC0 };
    static const uint8_t kUnbalanced[] = { 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x75, 0x01 };
    static const uint8_t kExtraEnd[] = { 0xC0, 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0xC0 };
    static const uint8_t kLongItem[] = { 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0xFE, 0x00, 0x00, 0xC0 };
    static const uint8_t kTruncated[] = { 0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85 };
    CHECK_EQ(BtHidBuildDescriptor(kConsumerOnly, sizeof(kConsumerOnly), built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(kNoIds, sizeof(kNoIds), built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(kPush, sizeof(kPush), built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(kUnbalanced, sizeof(kUnbalanced), built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(kExtraEnd, sizeof(kExtraEnd), built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(kLongItem, sizeof(kLongItem), built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(kTruncated, sizeof(kTruncated), built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(NULL, 10, built, sizeof(built)), 0);
    CHECK_EQ(BtHidBuildDescriptor(BtHidBuiltinA3203, BtHidBuiltinA3203Length, built, BtHidBuiltinA3203Length), 0);
    CHECK_EQ(BtHidBuildDescriptor(BtHidBuiltinA3203, BtHidBuiltinA3203Length, built, 10), 0);
    CHECK_EQ(BtHidGuardReportId(BtHidBuiltinA3203, BtHidBuiltinA3203Length), 0);
    CHECK_EQ(BtHidGuardReportId(NULL, 0), 0);
}

static uint32_t g_seed = 0x0B1E7007u;
static uint32_t Next(void)
{
    g_seed = g_seed * 1664525u + 1013904223u;
    return g_seed >> 8;
}

TEST(Fuzz_SdpAndBuilderAreMemorySafe)
{
    int round;
    for (round = 0; round < 40000; round++) {
        size_t length;
        uint8_t* data;
        const uint8_t* descriptor;
        uint8_t country;
        uint16_t bcd;
        uint8_t* out;
        size_t outSize = Next() % 400;
        size_t i;
        if (round % 2 == 0) {
            /* the real record with a few bytes changed and a random cut */
            length = 1 + Next() % sizeof(kSdpRecordA3203);
            data = (uint8_t*)malloc(length);
            memcpy(data, kSdpRecordA3203, length);
            for (i = 0; i < 1 + Next() % 4; i++) {
                data[Next() % length] = (uint8_t)Next();
            }
        } else {
            length = 1 + Next() % 300;
            data = (uint8_t*)malloc(length);
            for (i = 0; i < length; i++) {
                data[i] = (uint8_t)Next();
            }
        }
        out = (uint8_t*)malloc(outSize ? outSize : 1);
        {
            size_t d = BtHidSdpFindDescriptor(data, length, &descriptor, &country, &bcd);
            if (d) {
                CHECK(descriptor >= data && descriptor + d <= data + length);
                (void)BtHidBuildDescriptor(descriptor, d, out, outSize);
            }
        }
        {
            size_t n = BtHidBuildDescriptor(data, length, out, outSize);
            CHECK(n <= outSize);
            if (n) {
                FNREMAP_LAYOUT layout;
                (void)FnRemapParseDescriptor(out, n, &layout);
                (void)BtHidGuardReportId(out, n);
            }
        }
        free(out);
        free(data);
    }
}

/* The driver's Bluetooth read path: report from the keyboard collection -> guard/FnRemap -> up. */
static void Report(uint8_t* r, uint8_t modifiers, uint8_t key, int fn)
{
    memset(r, 0, KEYBOARD_REPORT_BYTES);
    r[0] = 0x01;
    r[1] = modifiers;
    r[3] = key;
    r[9] = fn ? 0x02 : 0x00;
}

TEST(Pipeline_Bluetooth_GlobeIsLeftCtrl_BothWays)
{
    uint8_t built[BTHID_MAX_DESCRIPTOR];
    FNREMAP_LAYOUT layout;
    FNREMAP_GUARD guard;
    uint8_t r[KEYBOARD_REPORT_BYTES];
    size_t n = BuildFromRecord(built, sizeof(built));
    CHECK(FnRemapParseDescriptor(built, n, &layout));
    FnRemapGuardInit(&guard);

    /* globe down */
    Report(r, 0, 0, 1);
    (void)FnRemapGuardOnReport(&guard, &layout, FnRemapLeftCtrl, r, sizeof(r));
    CHECK_EQ(r[1], 0x01);  /* Left Ctrl */
    CHECK_EQ(r[9], 0x00);  /* the Fn bit never reaches kbdhid */
    /* globe + K (0x0E), held */
    Report(r, 0, 0x0E, 1);
    (void)FnRemapGuardOnReport(&guard, &layout, FnRemapLeftCtrl, r, sizeof(r));
    CHECK(r[1] == 0x01 && r[3] == 0x0E && r[9] == 0);
    /* K up, globe still held */
    Report(r, 0, 0, 1);
    (void)FnRemapGuardOnReport(&guard, &layout, FnRemapLeftCtrl, r, sizeof(r));
    CHECK(r[1] == 0x01 && r[3] == 0 && r[9] == 0);
    /* globe up: Ctrl up */
    Report(r, 0, 0, 0);
    (void)FnRemapGuardOnReport(&guard, &layout, FnRemapLeftCtrl, r, sizeof(r));
    CHECK(r[1] == 0 && r[9] == 0);

    /* Option (Left Alt 0x04) and the real Left Ctrl pass through untouched. */
    Report(r, 0x05, 0x04, 0);
    (void)FnRemapGuardOnReport(&guard, &layout, FnRemapLeftCtrl, r, sizeof(r));
    CHECK(r[1] == 0x05 && r[3] == 0x04);

    /* None: globe does nothing, but the Fn bit is still removed. */
    Report(r, 0, 0, 1);
    (void)FnRemapGuardOnReport(&guard, &layout, FnRemapNone, r, sizeof(r));
    CHECK(r[1] == 0 && r[9] == 0);
}

TEST(Pipeline_Bluetooth_LongHold_ManyKeys_AlwaysReleases)
{
    uint8_t built[BTHID_MAX_DESCRIPTOR];
    FNREMAP_LAYOUT layout;
    FNREMAP_GUARD guard;
    uint8_t r[KEYBOARD_REPORT_BYTES];
    int i;
    size_t n = BuildFromRecord(built, sizeof(built));
    CHECK(FnRemapParseDescriptor(built, n, &layout));
    FnRemapGuardInit(&guard);
    for (i = 0; i < 2000; i++) {
        int globe = (Next() % 5) != 0;
        uint8_t key = (uint8_t)(Next() % 3 == 0 ? 0 : 0x04 + Next() % 30);
        Report(r, 0, key, globe);
        (void)FnRemapGuardOnReport(&guard, &layout, FnRemapLeftCtrl, r, sizeof(r));
        CHECK_EQ(r[9], 0);
        CHECK_EQ(r[1] & 0x01, globe ? 1 : 0);
        CHECK_EQ(r[3], key);
    }
    Report(r, 0, 0, 0);
    (void)FnRemapGuardOnReport(&guard, &layout, FnRemapLeftCtrl, r, sizeof(r));
    CHECK(r[1] == 0 && r[3] == 0);
}

int main(void)
{
    RUN(Transport_FromHardwareId);
    RUN(Address_FromInstanceId);
    RUN(Sdp_RealRecord_FindsDescriptor);
    RUN(Build_RealRecord_KeyboardPlusGuardCollection);
    RUN(Build_SameLayoutAsTheWholeDeviceDescriptor);
    RUN(Build_KeyboardSecond_CarriesGlobals);
    RUN(Build_PicksAFreeReportId);
    RUN(Build_Rejects);
    RUN(Fuzz_SdpAndBuilderAreMemorySafe);
    RUN(Pipeline_Bluetooth_GlobeIsLeftCtrl_BothWays);
    RUN(Pipeline_Bluetooth_LongHold_ManyKeys_AlwaysReleases);

    printf("\n%d checks, %d failed\n", g_checks, g_failures);
    return g_failures == 0 ? 0 : 1;
}
