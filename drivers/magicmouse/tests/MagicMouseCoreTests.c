/*
 * Unit tests for drivers/magicmouse/src/MagicMouseCore.c: the report parser, the gesture engine
 * (scrolling, acceleration, high resolution, inertia, natural direction, middle click, swipes), the HID
 * report descriptor and reports the driver presents, the output queue and the settings parser.
 * Plain C, no hardware. Build and run with
 *     pwsh drivers/magicmouse/build.ps1 -Test
 * (MSVC with AddressSanitizer). Argument 1 is the path of report-vectors.txt (shared with the C# tests).
 *
 * The device reports here are built by hand from the byte layout documented in Linux
 * drivers/hid/hid-magicmouse.c (see report-vectors.txt for the derivations). None was captured from a
 * real Magic Mouse.
 *
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "../src/MagicMouseCore.h"

static int g_failures = 0;
static long long g_checks = 0;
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
        long long _a = (long long)(a), _b = (long long)(b);                                             \
        g_checks++;                                                                                     \
        if (_a != _b) {                                                                                 \
            g_failures++;                                                                               \
            printf("  FAIL %s (line %d): %s == %s (%lld != %lld)\n", g_test, __LINE__, #a, #b, _a, _b); \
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

static const char* g_vectorPath = "report-vectors.txt";

/* Deterministic PRNG (xorshift32), so fuzz failures reproduce. */
static uint32_t g_rng = 0x12345678u;
static uint32_t Rand(void)
{
    g_rng ^= g_rng << 13;
    g_rng ^= g_rng >> 17;
    g_rng ^= g_rng << 5;
    return g_rng;
}
static int RandRange(int lo, int hi) { return lo + (int)(Rand() % (uint32_t)(hi - lo + 1)); }

/* --------------------------------------------------------------------------------------------- */
/* Encoding helpers (the inverse of the documented layout; checked against hand-built bytes)      */
/* --------------------------------------------------------------------------------------------- */

typedef struct T {
    int id, x, y, size, state;
} T;

static void EncodeTouch(uint8_t b[8], int id, int x, int y, int major, int minor, int size, int orientation, int state)
{
    unsigned ux = (unsigned)x & 0xFFF;
    unsigned uy = (unsigned)(-y) & 0xFFF;
    b[0] = (uint8_t)(ux & 0xFF);
    b[1] = (uint8_t)(((ux >> 8) & 0x0F) | ((uy & 0x0F) << 4));
    b[2] = (uint8_t)(uy >> 4);
    b[3] = (uint8_t)major;
    b[4] = (uint8_t)minor;
    b[5] = (uint8_t)(((id & 3) << 6) | (size & 0x3F));
    b[6] = (uint8_t)((((orientation + 32) & 0x3F) << 2) | ((id >> 2) & 3));
    b[7] = (uint8_t)state;
}

static size_t BuildMouse2(uint8_t* buf, int buttons, int dx, int dy, const T* touches, int count)
{
    int i;
    memset(buf, 0, MM_MOUSE2_HEADER_BYTES);
    buf[0] = MM_REPORT_ID_MOUSE2;
    buf[1] = (uint8_t)buttons;
    buf[2] = (uint8_t)(dx & 0xFF);
    buf[3] = (uint8_t)((dx >> 8) & 0xFF);
    buf[4] = (uint8_t)(dy & 0xFF);
    buf[5] = (uint8_t)((dy >> 8) & 0xFF);
    for (i = 0; i < count; i++) {
        EncodeTouch(buf + MM_MOUSE2_HEADER_BYTES + 8 * i, touches[i].id, touches[i].x, touches[i].y, 20, 16,
                    touches[i].size, 0, touches[i].state);
    }
    return MM_MOUSE2_HEADER_BYTES + 8 * (size_t)count;
}

/* --------------------------------------------------------------------------------------------- */
/* Shared vectors                                                                                */
/* --------------------------------------------------------------------------------------------- */

static int HexBytes(const char* text, uint8_t* out, size_t cap, size_t* len)
{
    size_t n = 0;
    const char* p = text;
    while (*p == ' ') p++;
    if (*p == '-') {
        *len = 0;
        return 1;
    }
    while (*p) {
        unsigned v;
        int used;
        while (*p == ' ') p++;
        if (!*p) break;
        if (sscanf(p, "%2x%n", &v, &used) != 1 || n >= cap) return 0;
        out[n++] = (uint8_t)v;
        p += used;
    }
    *len = n;
    return 1;
}

static long FieldValue(const char* expected, const char* key, int* found)
{
    char pattern[16];
    const char* p;
    snprintf(pattern, sizeof(pattern), " %s=", key);
    p = strstr(expected, pattern);
    if (p == NULL) {
        *found = 0;
        return 0;
    }
    *found = 1;
    return strtol(p + strlen(pattern), NULL, 0);
}

TEST(SharedVectors)
{
    FILE* f = fopen(g_vectorPath, "r");
    char line[2048];
    int vectors = 0;
    CHECK(f != NULL);
    if (f == NULL) {
        printf("  cannot open %s\n", g_vectorPath);
        return;
    }
    while (fgets(line, sizeof(line), f)) {
        char* bar1;
        char* bar2;
        char name[96];
        uint8_t bytes[256];
        size_t len = 0;
        MM_REPORT r;
        int ok;
        char expected[1024];
        int found;
        const char* tp;
        int ti;

        if (line[0] == '#' || line[0] == '\n' || line[0] == '\r') continue;
        bar1 = strchr(line, '|');
        bar2 = bar1 ? strchr(bar1 + 1, '|') : NULL;
        CHECK(bar1 != NULL && bar2 != NULL);
        if (!bar1 || !bar2) continue;
        *bar1 = 0;
        *bar2 = 0;
        snprintf(name, sizeof(name), "%s", line);
        snprintf(expected, sizeof(expected), " %s", bar2 + 1);
        expected[strcspn(expected, "\r\n")] = 0;
        CHECK(HexBytes(bar1 + 1, bytes, sizeof(bytes), &len));
        vectors++;

        ok = MmParseReport(len ? bytes : NULL, len, &r);
        if (strstr(expected, " reject")) {
            if (ok) printf("  vector %s should be rejected\n", name);
            CHECK(!ok);
            CHECK_EQ(r.TouchCount, 0);
            continue;
        }
        if (!ok) printf("  vector %s should parse\n", name);
        CHECK(ok);
        if (!ok) continue;
        CHECK_EQ(r.Generation, FieldValue(expected, "gen", &found));
        CHECK_EQ(r.Buttons, FieldValue(expected, "buttons", &found));
        CHECK_EQ(r.DeltaX, FieldValue(expected, "dx", &found));
        CHECK_EQ(r.DeltaY, FieldValue(expected, "dy", &found));
        CHECK_EQ(r.Timestamp, FieldValue(expected, "ts", &found));
        CHECK_EQ(r.Multitouch, FieldValue(expected, "mt", &found));
        CHECK_EQ(r.TouchCount, FieldValue(expected, "n", &found));
        tp = expected;
        ti = 0;
        while ((tp = strstr(tp, " t=")) != NULL) {
            int id, x, y, major, minor, size, orientation;
            unsigned state;
            CHECK(sscanf(tp + 3, "%d,%d,%d,%d,%d,%d,%d,%x", &id, &x, &y, &major, &minor, &size, &orientation, &state) == 8);
            CHECK(ti < r.TouchCount);
            if (ti < r.TouchCount) {
                const MM_TOUCH* t = &r.Touches[ti];
                CHECK_EQ(t->Id, id);
                CHECK_EQ(t->X, x);
                CHECK_EQ(t->Y, y);
                CHECK_EQ(t->TouchMajor, major);
                CHECK_EQ(t->TouchMinor, minor);
                CHECK_EQ(t->Size, size);
                CHECK_EQ(t->Orientation, orientation);
                CHECK_EQ(t->State, state);
            }
            ti++;
            tp += 3;
        }
    }
    fclose(f);
    CHECK(vectors >= 25);
}

TEST(EncoderMatchesHandBuiltBytes)
{
    static const uint8_t touchA[8] = { 0x64, 0xC0, 0xE0, 0x20, 0x18, 0xCA, 0x80, 0x40 };
    static const uint8_t touchB[8] = { 0xB4, 0x1B, 0x80, 0x30, 0x28, 0xFF, 0x97, 0x30 };
    uint8_t b[8];
    EncodeTouch(b, 3, 100, 500, 32, 24, 10, 0, 0x40);
    CHECK(memcmp(b, touchA, 8) == 0);
    EncodeTouch(b, 15, -1100, 2047, 48, 40, 63, 5, 0x30);
    CHECK(memcmp(b, touchB, 8) == 0);
}

TEST(TouchRoundTripEveryField)
{
    int id, i;
    for (id = 0; id < 16; id++) {
        for (i = 0; i < 400; i++) {
            int x = RandRange(-2048, 2047), y = RandRange(-2047, 2048);
            int size = RandRange(0, 63), orientation = RandRange(-32, 31), state = RandRange(0, 255);
            int major = RandRange(0, 255), minor = RandRange(0, 255);
            uint8_t b[8];
            MM_TOUCH t;
            EncodeTouch(b, id, x, y, major, minor, size, orientation, state);
            MmDecodeTouch(b, &t);
            CHECK_EQ(t.Id, id);
            CHECK_EQ(t.X, x);
            CHECK_EQ(t.Y, y);
            CHECK_EQ(t.Size, size);
            CHECK_EQ(t.Orientation, orientation);
            CHECK_EQ(t.State, state & 0xF0);
            CHECK_EQ(t.TouchMajor, major);
            CHECK_EQ(t.TouchMinor, minor);
        }
    }
}

TEST(EnableReports)
{
    uint8_t b[4] = { 0 };
    CHECK_EQ(MmEnableMultitouchReport(MM_PID_MAGIC_MOUSE_2, b, sizeof(b)), 3);
    CHECK(b[0] == 0xF1 && b[1] == 0x02 && b[2] == 0x01);
    memset(b, 0, sizeof(b));
    CHECK_EQ(MmEnableMultitouchReport(MM_PID_MAGIC_MOUSE_USBC, b, sizeof(b)), 3);
    CHECK(b[0] == 0xF1 && b[1] == 0x02 && b[2] == 0x01);
    CHECK_EQ(MmEnableMultitouchReport(MM_PID_MAGIC_MOUSE_1, b, sizeof(b)), 2);
    CHECK(b[0] == 0xD7 && b[1] == 0x01);
    CHECK_EQ(MmEnableMultitouchReport(0x0265, b, sizeof(b)), 0); /* trackpad: not ours */
    CHECK_EQ(MmEnableMultitouchReport(MM_PID_MAGIC_MOUSE_2, b, 2), 0);
    CHECK_EQ(MmEnableMultitouchReport(MM_PID_MAGIC_MOUSE_1, b, 1), 0);
    CHECK_EQ(MmEnableMultitouchReport(MM_PID_MAGIC_MOUSE_2, NULL, 8), 0);
}

/* --------------------------------------------------------------------------------------------- */
/* Fuzzing                                                                                       */
/* --------------------------------------------------------------------------------------------- */

static void CheckReportInvariants(const uint8_t* data, size_t len, const MM_REPORT* r)
{
    int i;
    size_t body = len;
    if (len >= 2 && data[0] == MM_BT_INPUT_HEADER && (data[1] == 0x12 || data[1] == 0x29)) body--;
    CHECK(r->TouchCount <= MM_MAX_TOUCHES);
    CHECK(r->Buttons <= 3);
    if (r->Generation == MmGenerationMouse2) {
        CHECK(body == 8 || (body >= 14 && (body - 14) % 8 == 0));
        CHECK_EQ(r->TouchCount, body == 8 ? 0 : (body - 14) / 8);
        CHECK(r->DeltaX >= -32768 && r->DeltaX <= 32767);
    } else {
        CHECK_EQ(r->Generation, MmGenerationMouse1);
        CHECK(body >= 6 && (body - 6) % 8 == 0);
        CHECK(r->DeltaX >= -512 && r->DeltaX <= 511 && r->DeltaY >= -512 && r->DeltaY <= 511);
    }
    CHECK(r->Timestamp < (1u << 18));
    for (i = 0; i < r->TouchCount; i++) {
        const MM_TOUCH* t = &r->Touches[i];
        CHECK(t->Id >= 0 && t->Id <= 15);
        CHECK(t->X >= -2048 && t->X <= 2047);
        CHECK(t->Y >= -2047 && t->Y <= 2048);
        CHECK(t->Size <= 63);
        CHECK(t->Orientation >= -32 && t->Orientation <= 31);
        CHECK((t->State & 0x0F) == 0);
    }
}

static void CheckOutputs(const MM_MOUSE_OUT* out, int n)
{
    int i;
    CHECK(n >= 0 && n <= MM_MAX_OUTPUTS);
    for (i = 0; i < n && i < MM_MAX_OUTPUTS; i++) {
        CHECK((out[i].Buttons & ~0x1F) == 0);
        CHECK(out[i].Wheel >= -32767 && out[i].Wheel <= 32767);
        CHECK(out[i].Pan >= -32767 && out[i].Pan <= 32767);
    }
}

TEST(FuzzParserAndEngine)
{
    int iter;
    int accepted = 0;
    MM_ENGINE e;
    MM_SETTINGS s;
    uint64_t now = 1000000;
    MmSettingsDefaults(&s);
    MmEngineInit(&e, &s);
    MmEngineSetSelectors(&e, 1, 1);

    for (iter = 0; iter < 300000; iter++) {
        /* Buffer exactly as long as the report, so AddressSanitizer catches any over-read. */
        size_t len;
        uint8_t* data;
        MM_REPORT r;
        MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
        uint32_t next = 0;
        int n, kind = RandRange(0, 9);
        size_t i;

        if (kind < 4) {
            len = (size_t)RandRange(0, 200);                         /* random noise */
        } else if (kind < 8) {
            len = (size_t)(14 + 8 * RandRange(0, 16) + RandRange(-1, 1)); /* MM2-ish lengths */
        } else {
            len = (size_t)(6 + 8 * RandRange(0, 16) + RandRange(-1, 1));  /* MM1-ish lengths */
        }
        data = (uint8_t*)malloc(len ? len : 1);
        for (i = 0; i < len; i++) data[i] = (uint8_t)Rand();
        if (len > 0 && kind >= 4) data[0] = kind < 8 ? 0x12 : 0x29;
        if (len > 1 && RandRange(0, 9) == 0) { data[0] = 0xA1; data[1] = (Rand() & 1) ? 0x12 : 0x29; }
        /* Plausible touches for the engine: mostly START/DRAG states. */
        if (kind >= 4) {
            size_t hdr = data[0] == 0xA1 ? 15 : (kind < 8 ? 14 : 6);
            for (i = hdr + 7; i < len; i += 8) data[i] = (uint8_t)((Rand() & 1) ? 0x40 : 0x30);
        }

        if (MmParseReport(len ? data : NULL, len, &r)) {
            accepted++;
            CheckReportInvariants(data, len, &r);
            now += (uint64_t)RandRange(0, 30000);
            n = MmEngineReport(&e, &r, now, out, MM_MAX_OUTPUTS);
            CheckOutputs(out, n);
        } else {
            CHECK_EQ(r.TouchCount, 0);
        }
        if (RandRange(0, 3) == 0) {
            now += (uint64_t)RandRange(0, 20000);
            n = MmEngineTick(&e, now, out, MM_MAX_OUTPUTS, &next);
            CheckOutputs(out, n);
            CHECK(next == 0 || next == MM_INERTIA_TICK_US);
        }
        if (RandRange(0, 5000) == 0) {
            MmSettingsApply(&s, "NaturalScrolling", Rand() & 1);
            MmSettingsApply(&s, "MiddleClick", Rand() % 4);
            MmSettingsApply(&s, "ScrollSpeed", Rand() % 1000);
            MmSettingsApply(&s, "Inertia", Rand() & 1);
            MmEngineSetSettings(&e, &s);
        }
        free(data);
    }
    CHECK(accepted > 10000);
}

/* Bit flips of valid reports: whatever the parser accepts must still satisfy the invariants. */
TEST(FuzzMutatedValidReports)
{
    int iter;
    for (iter = 0; iter < 100000; iter++) {
        uint8_t base[MM_MAX_REPORT_BYTES];
        T touches[MM_MAX_TOUCHES];
        int count = RandRange(0, MM_MAX_TOUCHES), i, flips = RandRange(1, 6);
        size_t len;
        uint8_t* data;
        MM_REPORT r;
        for (i = 0; i < count; i++) {
            touches[i].id = RandRange(0, 15);
            touches[i].x = RandRange(-1100, 1258);
            touches[i].y = RandRange(-1589, 2047);
            touches[i].size = RandRange(0, 63);
            touches[i].state = RandRange(0, 255);
        }
        len = BuildMouse2(base, RandRange(0, 255), RandRange(-32768, 32767), RandRange(-32768, 32767), touches, count);
        for (i = 0; i < flips; i++) base[RandRange(0, (int)len - 1)] ^= (uint8_t)(1u << RandRange(0, 7));
        if (RandRange(0, 3) == 0) len = (size_t)RandRange(0, (int)len); /* truncation */
        data = (uint8_t*)malloc(len ? len : 1);
        memcpy(data, base, len);
        if (MmParseReport(len ? data : NULL, len, &r)) CheckReportInvariants(data, len, &r);
        free(data);
    }
}

/* --------------------------------------------------------------------------------------------- */
/* HID descriptor                                                                                */
/* --------------------------------------------------------------------------------------------- */

typedef struct FIELD {
    int type; /* 8 input, 11 feature */
    int reportId, page, usage, bit, size, count, flags, physMin, physMax, logMin, logMax;
} FIELD;

/* A small HID report-descriptor walker, enough to check the layout the driver presents. */
static int WalkDescriptor(const uint8_t* d, size_t len, FIELD* fields, int cap, int* inputBits, int* featureBits)
{
    size_t p = 0;
    int depth = 0, nf = 0;
    int page = 0, size = 0, count = 0, reportId = 0, logMin = 0, logMax = 0, physMin = 0, physMax = 0;
    int usages[16], nUsages = 0, usageMin = -1, usageMax = -1;
    memset(inputBits, 0, sizeof(int) * 256);
    memset(featureBits, 0, sizeof(int) * 256);
    while (p < len) {
        uint8_t prefix = d[p];
        int bsize = prefix & 3;
        int type = (prefix >> 2) & 3;
        int tag = prefix >> 4;
        int32_t value = 0;
        uint32_t uvalue = 0;
        int i;
        if (bsize == 3) bsize = 4;
        if (prefix == 0xFE || p + 1 + (size_t)bsize > len) return -1; /* long items not used */
        for (i = 0; i < bsize; i++) uvalue |= (uint32_t)d[p + 1 + i] << (8 * i);
        value = bsize == 1 ? (int8_t)uvalue : bsize == 2 ? (int16_t)uvalue : (int32_t)uvalue;
        p += 1 + (size_t)bsize;
        if (type == 0) { /* main */
            if (tag == 0xA) {
                depth++;
            } else if (tag == 0xC) {
                if (--depth < 0) return -1;
            } else if (tag == 8 || tag == 11) {
                int k;
                int* bits = tag == 8 ? inputBits : featureBits;
                for (k = 0; k < count; k++) {
                    if (nf < cap && !(value & 1)) {
                        FIELD* f = &fields[nf++];
                        f->type = tag; f->reportId = reportId; f->page = page;
                        f->usage = (usageMin >= 0) ? usageMin + k : (k < nUsages ? usages[k] : (nUsages ? usages[nUsages - 1] : 0));
                        f->bit = bits[reportId] + k * size; f->size = size; f->count = 1; f->flags = value;
                        f->physMin = physMin; f->physMax = physMax; f->logMin = logMin; f->logMax = logMax;
                    }
                }
                bits[reportId] += size * count;
            }
            nUsages = 0; usageMin = usageMax = -1;
        } else if (type == 1) { /* global */
            switch (tag) {
            case 0: page = (int)uvalue; break;
            case 1: logMin = value; break;
            case 2: logMax = value; break;
            case 3: physMin = value; break;
            case 4: physMax = value; break;
            case 7: size = (int)uvalue; break;
            case 8: reportId = (int)uvalue; break;
            case 9: count = (int)uvalue; break;
            default: break;
            }
        } else if (type == 2) { /* local */
            if (tag == 0 && nUsages < 16) usages[nUsages++] = (int)uvalue;
            if (tag == 1) usageMin = (int)uvalue;
            if (tag == 2) usageMax = (int)uvalue;
        }
    }
    (void)usageMax;
    return depth == 0 ? nf : -1;
}

static const FIELD* FindField(const FIELD* f, int n, int type, int page, int usage)
{
    int i;
    for (i = 0; i < n; i++) {
        if (f[i].type == type && f[i].page == page && f[i].usage == usage) return &f[i];
    }
    return NULL;
}

static void CheckDescriptor(uint8_t resolution, int expectedPhysMax)
{
    uint8_t d[256];
    FIELD f[64];
    int inputBits[256], featureBits[256];
    size_t len = MmBuildReportDescriptor(resolution, d, sizeof(d));
    int n, b;
    const FIELD* x;
    CHECK(len > 0);
    n = WalkDescriptor(d, len, f, 64, inputBits, featureBits);
    CHECK(n > 0);
    if (n <= 0) return;
    CHECK_EQ(inputBits[MM_HID_INPUT_REPORT_ID], (MM_HID_INPUT_REPORT_BYTES - 1) * 8);
    CHECK_EQ(featureBits[MM_HID_FEATURE_REPORT_ID], (MM_HID_FEATURE_REPORT_BYTES - 1) * 8);
    CHECK_EQ(inputBits[MM_HID_FEATURE_REPORT_ID], 0);
    for (b = 1; b <= 5; b++) {
        x = FindField(f, n, 8, 0x09, b);
        CHECK(x != NULL && x->bit == b - 1 && x->size == 1 && x->reportId == 1);
    }
    x = FindField(f, n, 8, 0x01, 0x30);
    CHECK(x != NULL && x->bit == 8 && x->size == 16 && (x->flags & 4) && x->logMin == -32767 && x->logMax == 32767);
    x = FindField(f, n, 8, 0x01, 0x31);
    CHECK(x != NULL && x->bit == 24 && x->size == 16 && (x->flags & 4));
    x = FindField(f, n, 8, 0x01, 0x38);
    CHECK(x != NULL && x->bit == 40 && x->size == 16 && (x->flags & 4) && x->physMin == 0 && x->physMax == 0);
    x = FindField(f, n, 8, 0x0C, 0x238);
    CHECK(x != NULL && x->bit == 56 && x->size == 16 && (x->flags & 4) && x->physMin == 0 && x->physMax == 0);
    x = FindField(f, n, 11, 0x01, 0x48);
    CHECK(x != NULL && x->reportId == 2 && x->bit == 0 && x->size == 2 && x->logMin == 0 && x->logMax == 1 &&
          x->physMin == 1 && x->physMax == expectedPhysMax);
    if (x != NULL) {
        const FIELD* second = NULL;
        int i;
        for (i = 0; i < n; i++) if (&f[i] != x && f[i].type == 11 && f[i].usage == 0x48) second = &f[i];
        CHECK(second != NULL && second->bit == 2 && second->physMax == expectedPhysMax);
    }
}

TEST(DescriptorLayout)
{
    uint8_t small[8];
    CheckDescriptor(120, 120);
    CheckDescriptor(8, 8);
    CheckDescriptor(1, 1);
    CheckDescriptor(7, 6);   /* rounded down to a divisor of 120 */
    CheckDescriptor(0, 1);
    CheckDescriptor(255, 120);
    CHECK_EQ(MmBuildReportDescriptor(120, small, sizeof(small)), 0);
}

TEST(InputAndFeatureReports)
{
    MM_MOUSE_OUT o = { 0x1F, -2, 300, -120, 32767 };
    uint8_t b[16];
    uint8_t w = 9, p = 9;
    CHECK_EQ(MmWriteInputReport(&o, b, sizeof(b)), 10);
    CHECK(b[0] == 1 && b[1] == 0x1F);
    CHECK(b[2] == 0xFE && b[3] == 0xFF);          /* X -2 */
    CHECK(b[4] == 0x2C && b[5] == 0x01);          /* Y 300 */
    CHECK(b[6] == 0x88 && b[7] == 0xFF);          /* wheel -120 */
    CHECK(b[8] == 0xFF && b[9] == 0x7F);          /* pan 32767 */
    o.Buttons = 0xFF;
    MmWriteInputReport(&o, b, sizeof(b));
    CHECK_EQ(b[1], 0x1F);
    CHECK_EQ(MmWriteInputReport(&o, b, 9), 0);

    CHECK_EQ(MmWriteFeatureReport(1, 0, b, sizeof(b)), 2);
    CHECK(b[0] == 2 && b[1] == 0x01);
    CHECK_EQ(MmWriteFeatureReport(1, 1, b, sizeof(b)), 2);
    CHECK_EQ(b[1], 0x05);
    CHECK(MmReadFeatureReport(b, 2, &w, &p) && w == 1 && p == 1);
    b[1] = 0x04;
    CHECK(MmReadFeatureReport(b, 2, &w, &p) && w == 0 && p == 1);
    b[1] = 0x00;
    CHECK(MmReadFeatureReport(b, 2, &w, &p) && w == 0 && p == 0);
    b[0] = 1;
    CHECK(!MmReadFeatureReport(b, 2, &w, &p));
    b[0] = 2;
    CHECK(!MmReadFeatureReport(b, 1, &w, &p));
}

/* --------------------------------------------------------------------------------------------- */
/* Settings                                                                                      */
/* --------------------------------------------------------------------------------------------- */

TEST(SettingsParse)
{
    MM_SETTINGS s;
    MmSettingsDefaults(&s);
    CHECK_EQ(s.ScrollSpeed, 100);
    CHECK(!s.NaturalScrolling && s.HorizontalScroll && s.Inertia && s.MiddleClick == MM_MIDDLE_TAP &&
          s.SwipeNavigation && s.HighResolution && s.WheelResolution == 120);
    CHECK(MmSettingsApply(&s, "scrollspeed", 250) && s.ScrollSpeed == 250);
    CHECK(MmSettingsApply(&s, "ScrollSpeed", 5) && s.ScrollSpeed == MM_SCROLL_SPEED_MIN);
    CHECK(MmSettingsApply(&s, "ScrollSpeed", 0xFFFFFFFFu) && s.ScrollSpeed == MM_SCROLL_SPEED_MAX);
    CHECK(MmSettingsApply(&s, "NATURALSCROLLING", 7) && s.NaturalScrolling == 1);
    CHECK(MmSettingsApply(&s, "HorizontalScroll", 0) && s.HorizontalScroll == 0);
    CHECK(MmSettingsApply(&s, "Inertia", 0) && s.Inertia == 0);
    CHECK(MmSettingsApply(&s, "MiddleClick", 2) && s.MiddleClick == MM_MIDDLE_CLICK);
    CHECK(MmSettingsApply(&s, "MiddleClick", 0) && s.MiddleClick == MM_MIDDLE_OFF);
    CHECK(MmSettingsApply(&s, "MiddleClick", 9) && s.MiddleClick == MM_MIDDLE_TAP);
    CHECK(MmSettingsApply(&s, "SwipeNavigation", 0) && s.SwipeNavigation == 0);
    CHECK(MmSettingsApply(&s, "HighResolution", 0) && s.HighResolution == 0);
    CHECK(MmSettingsApply(&s, "WheelResolution", 7) && s.WheelResolution == 6);
    CHECK(MmSettingsApply(&s, "WheelResolution", 0) && s.WheelResolution == 1);
    CHECK(MmSettingsApply(&s, "WheelResolution", 1000) && s.WheelResolution == 120);
    CHECK(MmSettingsApply(&s, "WheelResolution", 16) && s.WheelResolution == 15);
    CHECK(!MmSettingsApply(&s, "ScrollSpeedX", 1));
    CHECK(!MmSettingsApply(&s, "", 1));
    CHECK(!MmSettingsApply(&s, NULL, 1));
}

/* --------------------------------------------------------------------------------------------- */
/* Gesture engine scenarios                                                                      */
/* --------------------------------------------------------------------------------------------- */

typedef struct TOTALS {
    long long wheel, pan;
    int reports, middle, back, forward, left, right;
    uint8_t buttons; /* as Windows would track them */
} TOTALS;

static void Accumulate(TOTALS* t, const MM_MOUSE_OUT* out, int n)
{
    int i;
    CheckOutputs(out, n);
    for (i = 0; i < n; i++) {
        uint8_t pressed = (uint8_t)(out[i].Buttons & ~t->buttons);
        t->wheel += out[i].Wheel;
        t->pan += out[i].Pan;
        t->reports++;
        if (pressed & MM_BUTTON_MIDDLE) t->middle++;
        if (pressed & MM_BUTTON_BACK) t->back++;
        if (pressed & MM_BUTTON_FORWARD) t->forward++;
        if (pressed & MM_BUTTON_LEFT) t->left++;
        if (pressed & MM_BUTTON_RIGHT) t->right++;
        t->buttons = out[i].Buttons;
    }
}

typedef struct SIM {
    MM_ENGINE e;
    MM_SETTINGS s;
    uint64_t now;
    TOTALS tot;
} SIM;

static void SimInit(SIM* sim)
{
    memset(sim, 0, sizeof(*sim));
    MmSettingsDefaults(&sim->s);
    MmEngineInit(&sim->e, &sim->s);
    MmEngineSetSelectors(&sim->e, 1, 1);
    sim->now = 5000000;
}

static void SimApply(SIM* sim)
{
    MmEngineSetSettings(&sim->e, &sim->s);
}

/* One device report, 'stepUs' after the previous one. */
static void Step(SIM* sim, uint64_t stepUs, int buttons, int dx, int dy, const T* touches, int count)
{
    uint8_t buf[MM_MAX_REPORT_BYTES];
    MM_REPORT r;
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    size_t len = BuildMouse2(buf, buttons, dx, dy, touches, count);
    int ok, n;
    sim->now += stepUs;
    ok = MmParseReport(buf, len, &r);
    CHECK(ok);
    n = MmEngineReport(&sim->e, &r, sim->now, out, MM_MAX_OUTPUTS);
    Accumulate(&sim->tot, out, n);
}

static int Coast(SIM* sim, int maxTicks)
{
    int ticks = 0;
    uint32_t next = MM_INERTIA_TICK_US;
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    while (MmEngineNeedsTick(&sim->e) && ticks < maxTicks) {
        int n;
        sim->now += next ? next : MM_INERTIA_TICK_US;
        n = MmEngineTick(&sim->e, sim->now, out, MM_MAX_OUTPUTS, &next);
        Accumulate(&sim->tot, out, n);
        ticks++;
    }
    return ticks;
}

/* A one-finger stroke: lands at (x0,y0), moves to (x1,y1) in 'steps' reports of 'stepUs', optionally
   waits 'restUs' without moving, then lifts. */
static void Stroke(SIM* sim, int id, int x0, int y0, int x1, int y1, int steps, uint64_t stepUs, uint64_t restUs, int lift)
{
    T t = { id, x0, y0, 20, MM_TOUCH_STATE_START };
    int i;
    Step(sim, stepUs, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= steps; i++) {
        t.x = x0 + (x1 - x0) * i / steps;
        t.y = y0 + (y1 - y0) * i / steps;
        Step(sim, stepUs, 0, 0, 0, &t, 1);
    }
    while (restUs >= stepUs && restUs > 0) {
        Step(sim, stepUs, 0, 0, 0, &t, 1);
        restUs -= stepUs;
    }
    if (lift) Step(sim, stepUs, 0, 0, 0, NULL, 0);
}

TEST(ScrollDirectionAndNatural)
{
    SIM sim;
    SimInit(&sim);
    sim.s.Inertia = 0;
    SimApply(&sim);
    Stroke(&sim, 1, 0, -400, 0, 400, 40, 11000, 0, 1); /* finger drawn towards the user */
    CHECK(sim.tot.wheel < 0);                            /* scrolls down, like rolling a wheel back */
    CHECK_EQ(sim.tot.pan, 0);
    CHECK_EQ(sim.tot.middle + sim.tot.back + sim.tot.forward, 0);

    SimInit(&sim);
    sim.s.Inertia = 0;
    sim.s.NaturalScrolling = 1;
    SimApply(&sim);
    Stroke(&sim, 1, 0, -400, 0, 400, 40, 11000, 0, 1);
    CHECK(sim.tot.wheel > 0);                            /* natural: content follows the finger */

    SimInit(&sim);
    sim.s.Inertia = 0;
    SimApply(&sim);
    Stroke(&sim, 2, -500, 0, 700, 0, 40, 11000, 0, 1);   /* sideways to the right */
    CHECK(sim.tot.pan > 0);
    CHECK_EQ(sim.tot.wheel, 0);

    SimInit(&sim);
    sim.s.Inertia = 0;
    sim.s.NaturalScrolling = 1;
    SimApply(&sim);
    Stroke(&sim, 2, -500, 0, 700, 0, 40, 11000, 0, 1);
    CHECK(sim.tot.pan < 0);
}

TEST(HorizontalCanBeTurnedOff)
{
    SIM sim;
    SimInit(&sim);
    sim.s.Inertia = 0;
    sim.s.HorizontalScroll = 0;
    SimApply(&sim);
    Stroke(&sim, 2, -500, 0, 700, 0, 40, 11000, 0, 1);
    CHECK_EQ(sim.tot.pan, 0);
    CHECK_EQ(sim.tot.wheel, 0);                          /* pure sideways motion: nothing */
}

TEST(AxisLockKeepsDiagonalVertical)
{
    SIM sim;
    SimInit(&sim);
    sim.s.Inertia = 0;
    SimApply(&sim);
    Stroke(&sim, 2, 0, 0, 300, 600, 40, 11000, 0, 1);     /* mostly towards the user */
    CHECK(sim.tot.wheel < 0);
    CHECK_EQ(sim.tot.pan, 0);
}

TEST(SmallMovementsDoNotScroll)
{
    SIM sim;
    SimInit(&sim);
    Stroke(&sim, 1, 0, 0, 0, MM_SCROLL_START_TRAVEL - 2, 10, 11000, 0, 1);
    CHECK_EQ(sim.tot.wheel, 0);
    CHECK_EQ(sim.tot.pan, 0);
    CHECK_EQ(sim.tot.reports, 0);                        /* nothing at all reached Windows */
}

TEST(AccelerationMakesFastStrokesGoFurther)
{
    SIM slow, fast;
    SimInit(&slow);
    slow.s.Inertia = 0;
    SimApply(&slow);
    SimInit(&fast);
    fast.s.Inertia = 0;
    SimApply(&fast);
    Stroke(&slow, 1, 0, -600, 0, 600, 150, 11000, 0, 1); /* 8 units per report: about 0.7 units/ms */
    Stroke(&fast, 1, 0, -600, 0, 600, 12, 11000, 0, 1);  /* 100 units per report: about 9 units/ms */
    CHECK(slow.tot.wheel < 0 && fast.tot.wheel < 0);
    CHECK(-fast.tot.wheel > -slow.tot.wheel * 2);
    /* Slow: about 1150 units at gain ~1.2 -> 1150 * 120 * 1.2 / 256 = ~650 wheel units (120 = 1 detent). */
    CHECK(-slow.tot.wheel > 450 && -slow.tot.wheel < 900);
    /* Fast: gain 4 -> about 1150 * 120 * 4 / 256 = ~2150 wheel units. */
    CHECK(-fast.tot.wheel > 1700 && -fast.tot.wheel < 2400);
}

TEST(ScrollSpeedScales)
{
    SIM a, b;
    SimInit(&a);
    a.s.Inertia = 0;
    SimApply(&a);
    SimInit(&b);
    b.s.Inertia = 0;
    b.s.ScrollSpeed = 200;
    SimApply(&b);
    Stroke(&a, 1, 0, -600, 0, 600, 150, 11000, 0, 1);
    Stroke(&b, 1, 0, -600, 0, 600, 150, 11000, 0, 1);
    CHECK(b.tot.wheel <= a.tot.wheel * 2 + 2 && b.tot.wheel >= a.tot.wheel * 2 - 2);
}

TEST(HighResolutionMultiplier)
{
    SIM hi, lo, off;
    SimInit(&hi);
    hi.s.Inertia = 0;
    SimApply(&hi);
    SimInit(&lo);
    lo.s.Inertia = 0;
    SimApply(&lo);
    MmEngineSetSelectors(&lo.e, 0, 0);                   /* Windows never enabled the multiplier */
    SimInit(&off);
    off.s.Inertia = 0;
    off.s.HighResolution = 0;
    SimApply(&off);
    CHECK_EQ(MmEngineWheelMultiplier(&hi.e), 120);
    CHECK_EQ(MmEngineWheelMultiplier(&lo.e), 1);
    CHECK_EQ(MmEngineWheelMultiplier(&off.e), 1);
    Stroke(&hi, 1, 0, -600, 0, 600, 60, 11000, 0, 1);
    Stroke(&lo, 1, 0, -600, 0, 600, 60, 11000, 0, 1);
    Stroke(&off, 1, 0, -600, 0, 600, 60, 11000, 0, 1);
    /* Same motion: whole detents at multiplier 1, 1/120 detents at 120; truncation loses < 1 detent. */
    CHECK(lo.tot.wheel < 0);
    CHECK(hi.tot.wheel <= lo.tot.wheel * 120);
    CHECK(hi.tot.wheel > (lo.tot.wheel - 1) * 120);
    CHECK_EQ(off.tot.wheel, lo.tot.wheel);
    /* High resolution sends many small steps instead of a few big ones. */
    CHECK(hi.tot.reports > lo.tot.reports * 2);

    SimInit(&hi);
    hi.s.Inertia = 0;
    hi.s.WheelResolution = 8;
    SimApply(&hi);
    CHECK_EQ(MmEngineWheelMultiplier(&hi.e), 8);
    Stroke(&hi, 1, 0, -600, 0, 600, 60, 11000, 0, 1);
    CHECK(hi.tot.wheel <= lo.tot.wheel * 8 && hi.tot.wheel > (lo.tot.wheel - 1) * 8);
}

TEST(NoScrollWhileTheMouseMoves)
{
    SIM sim;
    T t = { 1, 0, 0, 20, MM_TOUCH_STATE_START };
    int i;
    SimInit(&sim);
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= 30; i++) {
        t.y = i * 10;                                    /* finger drifts while the mouse is pushed */
        Step(&sim, 11000, 0, 5, -3, &t, 1);
    }
    CHECK_EQ(sim.tot.wheel, 0);
    /* Shortly after the mouse stops, still no scroll from the drift that already happened. */
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    CHECK_EQ(sim.tot.wheel, 0);
    /* Once it has been still for a while, real finger movement scrolls again. */
    for (i = 0; i < 20; i++) Step(&sim, 11000, 0, 0, 0, &t, 1);
    for (i = 1; i <= 20; i++) {
        t.y = 300 + i * 20;
        Step(&sim, 11000, 0, 0, 0, &t, 1);
    }
    CHECK(sim.tot.wheel < 0);
    CHECK_EQ(sim.tot.middle, 0);
}

TEST(PointerMotionAndButtonsPassThrough)
{
    SIM sim;
    MM_REPORT r;
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    uint8_t plain[8] = { 0x12, 0x01, 0x10, 0x00, 0xF0, 0xFF, 0, 0 };
    int n;
    SimInit(&sim);
    CHECK(MmParseReport(plain, sizeof(plain), &r));
    n = MmEngineReport(&sim.e, &r, 1000, out, MM_MAX_OUTPUTS);
    CHECK_EQ(n, 1);
    CHECK(out[0].Buttons == 1 && out[0].X == 16 && out[0].Y == -16 && out[0].Wheel == 0);
    n = MmEngineReport(&sim.e, &r, 2000, out, MM_MAX_OUTPUTS);
    CHECK_EQ(n, 1);                                      /* motion again */
    plain[2] = plain[4] = plain[5] = 0;
    CHECK(MmParseReport(plain, sizeof(plain), &r));
    n = MmEngineReport(&sim.e, &r, 3000, out, MM_MAX_OUTPUTS);
    CHECK_EQ(n, 0);                                      /* nothing changed: nothing sent */
    plain[1] = 0x02;
    CHECK(MmParseReport(plain, sizeof(plain), &r));
    n = MmEngineReport(&sim.e, &r, 4000, out, MM_MAX_OUTPUTS);
    CHECK(n == 1 && out[0].Buttons == MM_BUTTON_RIGHT);
    plain[1] = 0x00;
    CHECK(MmParseReport(plain, sizeof(plain), &r));
    n = MmEngineReport(&sim.e, &r, 5000, out, MM_MAX_OUTPUTS);
    CHECK(n == 1 && out[0].Buttons == 0);
    /* int16 extremes are clamped to the descriptor's logical range. */
    plain[2] = 0x00; plain[3] = 0x80;
    CHECK(MmParseReport(plain, sizeof(plain), &r));
    n = MmEngineReport(&sim.e, &r, 6000, out, MM_MAX_OUTPUTS);
    CHECK(n == 1 && out[0].X == -32767);
}

TEST(ClickStopsScrolling)
{
    SIM sim;
    T t = { 1, 0, -400, 20, MM_TOUCH_STATE_START };
    int i;
    long long before;
    SimInit(&sim);
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= 10; i++) {
        t.y = -400 + i * 30;
        Step(&sim, 11000, 0, 0, 0, &t, 1);
    }
    CHECK(sim.tot.wheel < 0);
    before = sim.tot.wheel;
    for (i = 1; i <= 10; i++) {                          /* pressing: the finger keeps sliding a bit */
        t.y += 30;
        Step(&sim, 11000, 1, 0, 0, &t, 1);
    }
    CHECK_EQ(sim.tot.wheel, before);
    CHECK_EQ(sim.tot.left, 1);
    Step(&sim, 11000, 0, 0, 0, NULL, 0);
    CHECK(!MmEngineNeedsTick(&sim.e));                   /* no coasting after a click */
    CHECK_EQ(sim.tot.middle, 0);
}

TEST(InertiaCoastsAndDecays)
{
    SIM sim;
    long long atLift;
    int ticks;
    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);   /* a fast flick, lifted while moving */
    CHECK(MmEngineNeedsTick(&sim.e));
    atLift = sim.tot.wheel;
    ticks = Coast(&sim, 2000);
    CHECK(ticks > 20 && ticks < 1000);                    /* coasts for a while, then stops by itself */
    CHECK(!MmEngineNeedsTick(&sim.e));
    CHECK(sim.tot.wheel < atLift);                        /* keeps going the same way (down) */
    /* Bounded: no more than the speed at lift times the time constant (generous factor 3). */
    CHECK(atLift - sim.tot.wheel < -atLift * 3);
}

TEST(InertiaStepsShrink)
{
    SIM sim;
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    uint32_t next = 0;
    long long first = 0, last = 0;
    int i, n;
    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);
    for (i = 0; i < 10; i++) {
        sim.now += 8000;
        n = MmEngineTick(&sim.e, sim.now, out, MM_MAX_OUTPUTS, &next);
        if (n > 0 && i == 0) first = out[0].Wheel;
        if (n > 0) last = out[0].Wheel;
        CHECK_EQ(next, MM_INERTIA_TICK_US);
    }
    CHECK(first < 0 && last < 0 && -last < -first);
}

TEST(InertiaOffOrSlowLiftDoesNotCoast)
{
    SIM sim;
    SimInit(&sim);
    sim.s.Inertia = 0;
    SimApply(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);
    CHECK(!MmEngineNeedsTick(&sim.e));

    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 100000, 1); /* stops for 100 ms, then lifts */
    CHECK(!MmEngineNeedsTick(&sim.e));

    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 150, 11000, 0, 1);  /* slow stroke: below the coasting speed */
    CHECK(!MmEngineNeedsTick(&sim.e));
}

TEST(InertiaStopsOnTouchMoveOrSettings)
{
    SIM sim;
    T t = { 4, 0, 0, 20, MM_TOUCH_STATE_START };
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    uint32_t next = 1;
    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);
    CHECK(MmEngineNeedsTick(&sim.e));
    Step(&sim, 8000, 0, 0, 0, &t, 1);                    /* a finger lands: catches the page */
    CHECK(!MmEngineNeedsTick(&sim.e));
    t.state = MM_TOUCH_STATE_DRAG;
    Step(&sim, 30000, 0, 0, 0, &t, 1);
    Step(&sim, 11000, 0, 0, 0, NULL, 0);
    CHECK_EQ(sim.tot.middle, 0);                         /* catching is not a tap */

    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);
    Step(&sim, 8000, 0, 10, 0, NULL, 0);                 /* the mouse moves */
    CHECK(!MmEngineNeedsTick(&sim.e));

    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);
    Step(&sim, 8000, 1, 0, 0, NULL, 0);                  /* a click */
    CHECK(!MmEngineNeedsTick(&sim.e));

    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);
    sim.s.Inertia = 0;
    SimApply(&sim);
    CHECK(!MmEngineNeedsTick(&sim.e));
    CHECK_EQ(MmEngineTick(&sim.e, sim.now + 8000, out, MM_MAX_OUTPUTS, &next), 0);
    CHECK_EQ(next, 0);
}

TEST(LateTimerIsBounded)
{
    SIM sim;
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    uint32_t next = 0;
    int n;
    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 1);
    n = MmEngineTick(&sim.e, sim.now + 5000000, out, MM_MAX_OUTPUTS, &next); /* 5 s late */
    CHECK(n <= 1);
    /* At most 100 ms worth of coasting at the lift speed (under 30 detents even for a hard flick). */
    if (n == 1) CHECK(out[0].Wheel > -120 * 30);
    n = MmEngineTick(&sim.e, sim.now, out, MM_MAX_OUTPUTS, &next);          /* clock going backwards */
    CHECK(n <= 1);
}

TEST(TapAtCentreIsMiddleClick)
{
    SIM sim;
    T t = { 6, 80, 200, 20, MM_TOUCH_STATE_START };
    SimInit(&sim);
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    t.x += 5;
    Step(&sim, 40000, 0, 0, 0, &t, 1);
    Step(&sim, 40000, 0, 0, 0, NULL, 0);
    CHECK_EQ(sim.tot.middle, 1);
    CHECK_EQ(sim.tot.buttons, 0);                        /* pressed and released */
    CHECK_EQ(sim.tot.wheel, 0);
    CHECK_EQ(sim.tot.left + sim.tot.right, 0);
}

static int TapResult(int x, int y, uint64_t holdUs, int travel, int middleMode)
{
    SIM sim;
    T t;
    SimInit(&sim);
    sim.s.MiddleClick = (uint8_t)middleMode;
    SimApply(&sim);
    t.id = 2; t.x = x; t.y = y; t.size = 20; t.state = MM_TOUCH_STATE_START;
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    t.y += travel;
    Step(&sim, holdUs, 0, 0, 0, &t, 1);
    Step(&sim, 5000, 0, 0, 0, NULL, 0);
    return sim.tot.middle;
}

TEST(TapRules)
{
    CHECK_EQ(TapResult(80, 0, 80000, 0, MM_MIDDLE_TAP), 1);
    CHECK_EQ(TapResult(80 + MM_TAP_HALF_WIDTH + 50, 0, 80000, 0, MM_MIDDLE_TAP), 0); /* off centre */
    CHECK_EQ(TapResult(80, 0, 400000, 0, MM_MIDDLE_TAP), 0);                         /* a rest, not a tap */
    CHECK_EQ(TapResult(80, 0, 80000, MM_TAP_MAX_TRAVEL + 20, MM_MIDDLE_TAP), 0);     /* moved */
    CHECK_EQ(TapResult(80, MM_TAP_MAX_Y + 100, 80000, 0, MM_MIDDLE_TAP), 0);         /* palm end */
    CHECK_EQ(TapResult(80, 0, 80000, 0, MM_MIDDLE_OFF), 0);
    CHECK_EQ(TapResult(80, 0, 80000, 0, MM_MIDDLE_CLICK), 0);                        /* other mode */
}

TEST(TapNeedsOneFingerAndNoClickOrMotion)
{
    SIM sim;
    T two[2] = { { 1, 0, 0, 20, MM_TOUCH_STATE_START }, { 2, 300, 100, 20, MM_TOUCH_STATE_START } };
    T t = { 3, 80, 0, 20, MM_TOUCH_STATE_START };

    /* Another finger resting in the active area: the lift is not a tap. */
    SimInit(&sim);
    Step(&sim, 11000, 0, 0, 0, two, 2);
    two[0].state = two[1].state = MM_TOUCH_STATE_DRAG;
    Step(&sim, 50000, 0, 0, 0, two, 2);
    Step(&sim, 20000, 0, 0, 0, &two[1], 1);              /* finger 1 lifts, finger 2 stays */
    CHECK_EQ(sim.tot.middle, 0);

    /* A grip finger outside the active area does not spoil the tap. */
    SimInit(&sim);
    two[0].x = -1050; two[0].state = MM_TOUCH_STATE_START;
    two[1].x = 80; two[1].state = MM_TOUCH_STATE_START;
    Step(&sim, 11000, 0, 0, 0, two, 2);
    two[0].state = two[1].state = MM_TOUCH_STATE_DRAG;
    Step(&sim, 50000, 0, 0, 0, two, 2);
    Step(&sim, 20000, 0, 0, 0, &two[0], 1);
    CHECK_EQ(sim.tot.middle, 1);

    /* A physical click during the touch: a left click only. */
    SimInit(&sim);
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    Step(&sim, 30000, 1, 0, 0, &t, 1);
    Step(&sim, 30000, 0, 0, 0, &t, 1);
    Step(&sim, 20000, 0, 0, 0, NULL, 0);
    CHECK_EQ(sim.tot.middle, 0);
    CHECK_EQ(sim.tot.left, 1);

    /* The mouse moving during the touch. */
    SimInit(&sim);
    t.state = MM_TOUCH_STATE_START;
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    Step(&sim, 30000, 0, 6, 0, &t, 1);
    Step(&sim, 20000, 0, 0, 0, NULL, 0);
    CHECK_EQ(sim.tot.middle, 0);

    /* Lifting through the "lifting" states (0x50-0x70) still ends the tap normally. */
    SimInit(&sim);
    t.state = MM_TOUCH_STATE_START;
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = 0x60;
    Step(&sim, 40000, 0, 0, 0, &t, 1);
    Step(&sim, 10000, 0, 0, 0, NULL, 0);
    CHECK_EQ(sim.tot.middle, 1);
}

TEST(MiddleByClickAtCentre)
{
    SIM sim;
    T t = { 1, 50, 0, 20, MM_TOUCH_STATE_DRAG };
    SimInit(&sim);
    sim.s.MiddleClick = MM_MIDDLE_CLICK;
    SimApply(&sim);
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    Step(&sim, 11000, 1, 0, 0, &t, 1);                   /* the mouse reports a left press */
    CHECK_EQ(sim.tot.buttons, MM_BUTTON_MIDDLE);
    Step(&sim, 11000, 1, 0, 0, &t, 1);
    CHECK_EQ(sim.tot.buttons, MM_BUTTON_MIDDLE);         /* held as middle */
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    CHECK_EQ(sim.tot.buttons, 0);
    CHECK_EQ(sim.tot.middle, 1);
    CHECK_EQ(sim.tot.left, 0);

    /* Off centre: stays a left click. */
    t.x = -600;
    Step(&sim, 11000, 1, 0, 0, &t, 1);
    CHECK_EQ(sim.tot.buttons, MM_BUTTON_LEFT);
    Step(&sim, 11000, 0, 0, 0, &t, 1);

    /* Two firm fingers: the mouse's own decision stands. */
    {
        T two[2] = { { 1, 50, 0, 20, MM_TOUCH_STATE_DRAG }, { 2, 400, 100, 20, MM_TOUCH_STATE_DRAG } };
        Step(&sim, 11000, 2, 0, 0, two, 2);
        CHECK_EQ(sim.tot.buttons, MM_BUTTON_RIGHT);
        Step(&sim, 11000, 0, 0, 0, two, 2);
    }
    CHECK_EQ(sim.tot.middle, 1);
}

static void SwipeTwo(SIM* sim, int dx, int dy, int steps, uint64_t stepUs)
{
    T f[2] = { { 1, -200, 0, 20, MM_TOUCH_STATE_START }, { 2, 200, 100, 20, MM_TOUCH_STATE_START } };
    int i;
    Step(sim, stepUs, 0, 0, 0, f, 2);
    f[0].state = f[1].state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= steps; i++) {
        f[0].x = -200 + dx * i / steps; f[0].y = 0 + dy * i / steps;
        f[1].x = 200 + dx * i / steps;  f[1].y = 100 + dy * i / steps;
        Step(sim, stepUs, 0, 0, 0, f, 2);
    }
    Step(sim, stepUs, 0, 0, 0, NULL, 0);
}

TEST(TwoFingerSwipeIsBackForward)
{
    SIM sim;
    SimInit(&sim);
    SwipeTwo(&sim, 500, 20, 15, 11000);                  /* right: Back */
    CHECK_EQ(sim.tot.back, 1);
    CHECK_EQ(sim.tot.forward, 0);
    CHECK_EQ(sim.tot.wheel, 0);
    CHECK_EQ(sim.tot.pan, 0);                            /* two fingers do not scroll */
    CHECK_EQ(sim.tot.buttons, 0);

    SwipeTwo(&sim, -500, -20, 15, 11000);                /* left: Forward */
    CHECK_EQ(sim.tot.forward, 1);
    CHECK_EQ(sim.tot.back, 1);
    CHECK_EQ(sim.tot.middle, 0);

    SimInit(&sim);
    SwipeTwo(&sim, 1500, 0, 40, 11000);                  /* one long swipe fires once */
    CHECK_EQ(sim.tot.back, 1);
}

TEST(SwipeRules)
{
    SIM sim;
    SimInit(&sim);
    SwipeTwo(&sim, 40, 600, 15, 11000);                  /* vertical: nothing */
    CHECK_EQ(sim.tot.back + sim.tot.forward, 0);

    SimInit(&sim);
    SwipeTwo(&sim, MM_SWIPE_TRAVEL - 60, 0, 15, 11000);  /* too short */
    CHECK_EQ(sim.tot.back + sim.tot.forward, 0);

    SimInit(&sim);
    SwipeTwo(&sim, 500, 0, 15, 100000);                  /* 1.5 s: too slow */
    CHECK_EQ(sim.tot.back + sim.tot.forward, 0);

    SimInit(&sim);
    sim.s.SwipeNavigation = 0;
    SimApply(&sim);
    SwipeTwo(&sim, 500, 0, 15, 11000);
    CHECK_EQ(sim.tot.back + sim.tot.forward, 0);

    /* Fingers moving apart (opposite directions): nothing. */
    {
        T f[2] = { { 1, -100, 0, 20, MM_TOUCH_STATE_START }, { 2, 100, 0, 20, MM_TOUCH_STATE_START } };
        int i;
        SimInit(&sim);
        Step(&sim, 11000, 0, 0, 0, f, 2);
        f[0].state = f[1].state = MM_TOUCH_STATE_DRAG;
        for (i = 1; i <= 15; i++) {
            f[0].x = -100 - 30 * i;
            f[1].x = 100 + 30 * i;
            Step(&sim, 11000, 0, 0, 0, f, 2);
        }
        Step(&sim, 11000, 0, 0, 0, NULL, 0);
        CHECK_EQ(sim.tot.back + sim.tot.forward, 0);
    }
}

TEST(PalmsAndGripFingersNeverScroll)
{
    SIM sim;
    T t = { 1, 0, -400, MM_PALM_SIZE, MM_TOUCH_STATE_START };
    int i;
    SimInit(&sim);
    Step(&sim, 11000, 0, 0, 0, &t, 1);
    t.state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= 30; i++) {
        t.y = -400 + 30 * i;
        Step(&sim, 11000, 0, 0, 0, &t, 1);
    }
    Step(&sim, 11000, 0, 0, 0, NULL, 0);
    CHECK_EQ(sim.tot.wheel, 0);

    SimInit(&sim);
    Stroke(&sim, 1, -1050, -400, -1050, 500, 30, 11000, 0, 1); /* thumb on the left side */
    CHECK_EQ(sim.tot.wheel, 0);
    SimInit(&sim);
    Stroke(&sim, 1, 0, 1700, 0, 1900, 30, 11000, 0, 1);        /* far palm end */
    CHECK_EQ(sim.tot.wheel, 0);
}

TEST(ScrollWithGripFingerResting)
{
    SIM sim;
    T f[2] = { { 1, -1050, 0, 20, MM_TOUCH_STATE_START }, { 2, 100, -300, 20, MM_TOUCH_STATE_START } };
    int i;
    SimInit(&sim);
    sim.s.Inertia = 0;
    SimApply(&sim);
    Step(&sim, 11000, 0, 0, 0, f, 2);
    f[0].state = f[1].state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= 30; i++) {
        f[1].y = -300 + 25 * i;
        Step(&sim, 11000, 0, 0, 0, f, 2);
    }
    CHECK(sim.tot.wheel < 0);
}

TEST(SecondFingerDoesNotStealScroll)
{
    SIM sim;
    T f[2] = { { 1, 0, -400, 20, MM_TOUCH_STATE_START }, { 2, 400, 0, 20, MM_TOUCH_STATE_START } };
    int i;
    long long mid;
    SimInit(&sim);
    sim.s.Inertia = 0;
    SimApply(&sim);
    Step(&sim, 11000, 0, 0, 0, f, 1);
    f[0].state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= 10; i++) {
        f[0].y = -400 + 30 * i;
        Step(&sim, 11000, 0, 0, 0, f, 1);
    }
    mid = sim.tot.wheel;
    CHECK(mid < 0);
    Step(&sim, 11000, 0, 0, 0, f, 2);                    /* a second finger lands and rests */
    f[1].state = MM_TOUCH_STATE_DRAG;
    for (i = 1; i <= 10; i++) {
        f[0].y += 30;
        Step(&sim, 11000, 0, 0, 0, f, 2);
    }
    CHECK(sim.tot.wheel < mid);                          /* still scrolling with the first finger */
    CHECK_EQ(sim.tot.back + sim.tot.forward + sim.tot.middle, 0);
}

TEST(DuplicateIdsAndJitterAreHarmless)
{
    SIM sim;
    T f[3] = { { 5, 0, 0, 20, MM_TOUCH_STATE_START }, { 5, 600, 600, 20, MM_TOUCH_STATE_START }, { 21, 10, 10, 20, MM_TOUCH_STATE_START } };
    int i;
    SimInit(&sim);
    for (i = 0; i < 50; i++) {
        f[0].x = (i & 1) ? 3 : -3;                       /* tiny jitter around a resting finger */
        Step(&sim, 11000, 0, 0, 0, f, 2);
        f[0].state = f[1].state = MM_TOUCH_STATE_DRAG;
    }
    CHECK_EQ(sim.tot.wheel, 0);
    CHECK_EQ(sim.tot.pan, 0);
}

TEST(ResetForgetsEverything)
{
    SIM sim;
    SimInit(&sim);
    Stroke(&sim, 1, 0, -600, 0, 600, 12, 11000, 0, 0);   /* scrolling, finger still down */
    CHECK(sim.e.Scroll != MmScrollIdle);
    MmEngineReset(&sim.e);
    CHECK(sim.e.Scroll == MmScrollIdle && !MmEngineNeedsTick(&sim.e));
    CHECK_EQ(MmEngineWheelMultiplier(&sim.e), 120);      /* Windows' multiplier choice survives */
    CHECK_EQ(sim.e.Settings.ScrollSpeed, 100);
}

TEST(EngineRejectsBadArguments)
{
    MM_ENGINE e;
    MM_REPORT r;
    MM_MOUSE_OUT out[MM_MAX_OUTPUTS];
    uint32_t next = 5;
    MmEngineInit(&e, NULL);
    memset(&r, 0, sizeof(r));
    CHECK_EQ(MmEngineReport(NULL, &r, 0, out, 4), 0);
    CHECK_EQ(MmEngineReport(&e, NULL, 0, out, 4), 0);
    CHECK_EQ(MmEngineReport(&e, &r, 0, NULL, 4), 0);
    CHECK_EQ(MmEngineReport(&e, &r, 0, out, 0), 0);
    CHECK_EQ(MmEngineTick(&e, 0, out, 4, &next), 0);
    CHECK_EQ(next, 0);
    CHECK_EQ(MmParseReport((const uint8_t*)"\x12", 1, NULL), 0);
}

/* --------------------------------------------------------------------------------------------- */
/* Output queue                                                                                  */
/* --------------------------------------------------------------------------------------------- */

TEST(QueueOrderMergeAndDrop)
{
    MM_OUT_QUEUE q;
    MM_MOUSE_OUT o, got;
    int i;
    MmQueueInit(&q);
    CHECK(!MmQueuePop(&q, &got));
    for (i = 0; i < MM_QUEUE_SLOTS; i++) {
        memset(&o, 0, sizeof(o));
        o.X = (int16_t)i;
        MmQueuePush(&q, &o);
    }
    CHECK_EQ(q.Count, MM_QUEUE_SLOTS);
    memset(&o, 0, sizeof(o));
    o.X = 100;
    o.Wheel = -7;
    MmQueuePush(&q, &o);                                 /* full, same buttons: merged into the newest */
    CHECK_EQ(q.Count, MM_QUEUE_SLOTS);
    CHECK_EQ(q.Merged, 1);
    for (i = 0; i < MM_QUEUE_SLOTS; i++) {
        CHECK(MmQueuePop(&q, &got));
        CHECK_EQ(got.X, i == MM_QUEUE_SLOTS - 1 ? MM_QUEUE_SLOTS - 1 + 100 : i);
    }
    CHECK_EQ(got.Wheel, -7);
    CHECK(!MmQueuePop(&q, &got));

    for (i = 0; i < MM_QUEUE_SLOTS; i++) {
        memset(&o, 0, sizeof(o));
        o.X = (int16_t)i;
        MmQueuePush(&q, &o);
    }
    o.Buttons = 1;                                       /* full, different buttons: oldest dropped */
    o.X = 0;
    MmQueuePush(&q, &o);
    CHECK(MmQueuePop(&q, &got));
    CHECK_EQ(got.X, 1);
    while (MmQueuePop(&q, &got)) { }
    CHECK_EQ(got.Buttons, 1);

    for (i = 0; i < MM_QUEUE_SLOTS; i++) {
        memset(&o, 0, sizeof(o));
        o.X = 30000;
        MmQueuePush(&q, &o);
    }
    MmQueuePush(&q, &o);                                 /* would overflow int16: drop instead */
    CHECK_EQ(q.Count, MM_QUEUE_SLOTS);
    while (MmQueuePop(&q, &got)) CHECK_EQ(got.X, 30000);
}

int main(int argc, char** argv)
{
    if (argc > 1) g_vectorPath = argv[1];
    RUN(SharedVectors);
    RUN(EncoderMatchesHandBuiltBytes);
    RUN(TouchRoundTripEveryField);
    RUN(EnableReports);
    RUN(FuzzParserAndEngine);
    RUN(FuzzMutatedValidReports);
    RUN(DescriptorLayout);
    RUN(InputAndFeatureReports);
    RUN(SettingsParse);
    RUN(ScrollDirectionAndNatural);
    RUN(HorizontalCanBeTurnedOff);
    RUN(AxisLockKeepsDiagonalVertical);
    RUN(SmallMovementsDoNotScroll);
    RUN(AccelerationMakesFastStrokesGoFurther);
    RUN(ScrollSpeedScales);
    RUN(HighResolutionMultiplier);
    RUN(NoScrollWhileTheMouseMoves);
    RUN(PointerMotionAndButtonsPassThrough);
    RUN(ClickStopsScrolling);
    RUN(InertiaCoastsAndDecays);
    RUN(InertiaStepsShrink);
    RUN(InertiaOffOrSlowLiftDoesNotCoast);
    RUN(InertiaStopsOnTouchMoveOrSettings);
    RUN(LateTimerIsBounded);
    RUN(TapAtCentreIsMiddleClick);
    RUN(TapRules);
    RUN(TapNeedsOneFingerAndNoClickOrMotion);
    RUN(MiddleByClickAtCentre);
    RUN(TwoFingerSwipeIsBackForward);
    RUN(SwipeRules);
    RUN(PalmsAndGripFingersNeverScroll);
    RUN(ScrollWithGripFingerResting);
    RUN(SecondFingerDoesNotStealScroll);
    RUN(DuplicateIdsAndJitterAreHarmless);
    RUN(ResetForgetsEverything);
    RUN(EngineRejectsBadArguments);
    RUN(QueueOrderMergeAndDrop);
    printf("\n%lld checks, %d failure(s)\n", g_checks, g_failures);
    return g_failures == 0 ? 0 : 1;
}
