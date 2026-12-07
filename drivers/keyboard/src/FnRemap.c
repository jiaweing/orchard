/*
 * FnRemap: report descriptor parser and report rewriter. See FnRemap.h.
 *
 * Copyright (c) Orchard contributors. MIT licence (see LICENSE at the repository root).
 * Written from the USB Device Class Definition for HID 1.11 (sections 6.2.2 and 8) and the
 * HID Usage Tables (keyboard page 0x07). No code from other projects.
 */
#include "FnRemap.h"

#include <stdlib.h>
#include <string.h>

/* ---------------------------------------------------------------------------------------------
 * Bit helpers (HID reports are little-endian, bit 0 of byte 0 first)
 * ------------------------------------------------------------------------------------------- */

static uint32_t GetBits(const uint8_t* Data, uint32_t Bit, uint32_t Size)
{
    uint32_t value = 0;
    uint32_t i;
    for (i = 0; i < Size && i < 32; i++) {
        uint32_t b = Bit + i;
        if (Data[b >> 3] & (1u << (b & 7))) {
            value |= 1u << i;
        }
    }
    return value;
}

static void SetBits(uint8_t* Data, uint32_t Bit, uint32_t Size, uint32_t Value)
{
    uint32_t i;
    for (i = 0; i < Size && i < 32; i++) {
        uint32_t b = Bit + i;
        if (Value & (1u << i)) {
            Data[b >> 3] = (uint8_t)(Data[b >> 3] | (1u << (b & 7)));
        } else {
            Data[b >> 3] = (uint8_t)(Data[b >> 3] & ~(1u << (b & 7)));
        }
    }
}

/* ---------------------------------------------------------------------------------------------
 * Descriptor parser
 * ------------------------------------------------------------------------------------------- */

#define MAX_USAGES 64
#define MAX_PUSH 8
#define MAX_REPORT_IDS 256
/* Sanity limits: a real report count fits in 16 bits and no report is anywhere near 64 KB.
   Anything larger is a malformed descriptor (and would make the field loop run for ages). */
#define MAX_REPORT_COUNT 0xFFFFu
#define MAX_REPORT_BITS (65536u * 8u)

typedef struct GLOBALS {
    uint32_t UsagePage;
    int32_t  LogicalMin;
    int32_t  LogicalMax;
    uint32_t LogicalMaxRaw;
    uint32_t LogicalMaxSize;
    uint32_t ReportSize;
    uint32_t ReportCount;
    uint32_t ReportId;
} GLOBALS;

typedef struct USAGE_RANGE {
    uint32_t Min;
    uint32_t Max;
} USAGE_RANGE;

typedef struct LOCALS {
    USAGE_RANGE Usages[MAX_USAGES];
    uint32_t Count;
    uint32_t PendingMin;   /* Usage Minimum waiting for its Usage Maximum */
    uint8_t  HasPendingMin;
} LOCALS;

/* Per report ID: input bit offsets and the fields we care about. */
typedef struct REPORT_INFO {
    uint32_t InputBits;
    uint8_t  HasFn;
    uint8_t  HasLeftCtrl;
    uint8_t  FnSize;
    uint8_t  F24Kind;
    uint8_t  ArrayElementBits;
    uint8_t  ArrayCount;
    uint8_t  ArrayHasRollover;
    uint8_t  HasArray;
    uint8_t  HasLock;
    uint8_t  DeleteKind;
    uint32_t LockBit;
    uint32_t DeleteBit;
    uint32_t ArrayDeleteValue;
    uint32_t FnUsage;
    uint32_t FnBit;
    uint32_t LeftCtrlBit;
    uint32_t F24Bit;
    uint32_t ArrayBit;
    uint32_t ArrayF24Value;
    uint32_t ArrayEmptyValue;
    uint32_t ArrayRolloverValue;
    uint32_t ModifierMask;      /* 1.7.0.0: which of usages 0xE0..0xE7 (bit n = 0xE0 + n) have a 1-bit field */
    uint32_t ModifierBit[8];
} REPORT_INFO;

typedef struct PARSER {
    GLOBALS Global;
    GLOBALS Stack[MAX_PUSH];
    uint32_t StackDepth;
    LOCALS Local;
    uint8_t UsesReportIds;
    REPORT_INFO Reports[MAX_REPORT_IDS];
} PARSER;

static int IsFnUsage(uint32_t Usage)
{
    return Usage == FNREMAP_FN_USAGE_CUSTOM || Usage == FNREMAP_FN_USAGE_MSVENDOR ||
           Usage == FNREMAP_FN_USAGE_HPVENDOR2;
}

static uint32_t FullUsage(const PARSER* P, uint32_t Data, uint32_t Size)
{
    /* A 4-byte usage carries its own page; shorter ones use the current Usage Page. */
    if (Size == 4) {
        return Data;
    }
    return (P->Global.UsagePage << 16) | (Data & 0xFFFFu);
}

static void AddUsageRange(PARSER* P, uint32_t Min, uint32_t Max)
{
    if (P->Local.Count < MAX_USAGES) {
        P->Local.Usages[P->Local.Count].Min = Min;
        P->Local.Usages[P->Local.Count].Max = Max < Min ? Min : Max;
        P->Local.Count++;
    }
}

/* Usage for field number Index of a variable main item (ranges expand; the last usage repeats). */
static uint32_t UsageAt(const LOCALS* L, uint32_t Index)
{
    uint32_t i;
    uint32_t last = 0;
    for (i = 0; i < L->Count; i++) {
        uint32_t span = L->Usages[i].Max - L->Usages[i].Min + 1;
        if (Index < span) {
            return L->Usages[i].Min + Index;
        }
        Index -= span;
        last = L->Usages[i].Max;
    }
    return last;
}

static int32_t SignExtend(uint32_t Data, uint32_t Size)
{
    if (Size == 1) {
        return (int32_t)(int8_t)Data;
    }
    if (Size == 2) {
        return (int32_t)(int16_t)Data;
    }
    return (int32_t)Data;
}

/* Total number of usages the local items name (saturating). */
static uint32_t UsageSpan(const LOCALS* L)
{
    uint64_t total = 0;
    uint32_t i;
    for (i = 0; i < L->Count; i++) {
        total += (uint64_t)(L->Usages[i].Max - L->Usages[i].Min) + 1;
    }
    return total > 0xFFFFFFFFu ? 0xFFFFFFFFu : (uint32_t)total;
}

/* Returns 0 if the main item makes the report impossibly large (malformed descriptor). */
static int HandleInput(PARSER* P, uint32_t Flags)
{
    REPORT_INFO* r = &P->Reports[P->Global.ReportId & 0xFF];
    uint32_t size = P->Global.ReportSize;
    uint32_t count = P->Global.ReportCount;
    uint32_t start = r->InputBits;
    int isConstant = (Flags & 0x01) != 0;
    int isVariable = (Flags & 0x02) != 0;
    uint32_t i;

    /* size <= 32 is enforced by the caller, so size * count fits easily in 64 bits. */
    if (count > MAX_REPORT_COUNT || (uint64_t)start + (uint64_t)size * count > MAX_REPORT_BITS) {
        return 0;
    }

    if (!isConstant && size > 0 && count > 0 && P->Local.Count > 0) {
        if (isVariable) {
            /* Fields past the last named usage repeat that usage, and only the first match of
               each usage counts, so there is no need to walk them. */
            uint32_t span = UsageSpan(&P->Local);
            uint32_t fields = count < span ? count : span;
            for (i = 0; i < fields; i++) {
                uint32_t usage = UsageAt(&P->Local, i);
                uint32_t bit = start + i * size;
                if (usage >= FNREMAP_USAGE_LEFT_CTRL && usage <= FNREMAP_USAGE_LEFT_CTRL + 7 && size == 1 &&
                    (r->ModifierMask & (1u << (usage - FNREMAP_USAGE_LEFT_CTRL))) == 0) {
                    r->ModifierMask |= 1u << (usage - FNREMAP_USAGE_LEFT_CTRL);
                    r->ModifierBit[usage - FNREMAP_USAGE_LEFT_CTRL] = bit;
                }
                if (IsFnUsage(usage) && !r->HasFn && size <= 8) {
                    r->HasFn = 1;
                    r->FnUsage = usage;
                    r->FnBit = bit;
                    r->FnSize = (uint8_t)size;
                } else if (usage == FNREMAP_USAGE_LEFT_CTRL && size == 1 && !r->HasLeftCtrl) {
                    r->HasLeftCtrl = 1;
                    r->LeftCtrlBit = bit;
                } else if (usage == FNREMAP_USAGE_F24 && size == 1 && r->F24Kind == FnRemapF24Unavailable) {
                    r->F24Kind = FnRemapF24Bitmap;
                    r->F24Bit = bit;
                } else if (usage == FNREMAP_USAGE_DELETE && size == 1 && r->DeleteKind == FnRemapF24Unavailable) {
                    r->DeleteKind = FnRemapF24Bitmap;
                    r->DeleteBit = bit;
                } else if (usage == FNREMAP_USAGE_LOCK && size == 1 && !r->HasLock) {
                    r->HasLock = 1;
                    r->LockBit = bit;
                }
            }
        } else if (!r->HasArray && P->Local.Count == 1 && size <= 16 && count <= 255) {
            /* Key array: value v means usage UsageMin + (v - LogicalMin). Recorded whether or not it reaches
               F24 (1.6.0.0): the lock key's Delete needs it too, and the Bluetooth array stops at 0x65. */
            uint32_t umin = P->Local.Usages[0].Min;
            uint32_t umax = P->Local.Usages[0].Max;
            int64_t lmin = P->Global.LogicalMin;
            int64_t lmax = P->Global.LogicalMax;
            if (lmin >= 0 && lmax < lmin) {
                lmax = (int64_t)P->Global.LogicalMaxRaw; /* e.g. 25 FF meant 255, not -1 */
            }
            if ((umin >> 16) == 0x0007 && (umax >> 16) == 0x0007 && umax >= umin && lmin >= 0 && lmax >= lmin) {
                int64_t empty = lmin + (int64_t)(0x00070000u - umin);         /* usage 0x00 */
                int64_t rollover = lmin + (int64_t)(0x00070001u - umin);      /* usage 0x01 */
                int64_t maxValue = (size >= 32) ? 0x7FFFFFFF : (((int64_t)1 << size) - 1);
                r->HasArray = 1;
                r->ArrayBit = start;
                r->ArrayElementBits = (uint8_t)size;
                r->ArrayCount = (uint8_t)count;
                /* No key: usage 0 if it is in range, otherwise any value outside the logical range. */
                if (umin == 0x00070000u) {
                    r->ArrayEmptyValue = (uint32_t)empty;
                } else if (lmin > 0) {
                    r->ArrayEmptyValue = 0;
                } else {
                    r->ArrayEmptyValue = (uint32_t)(lmax + 1 <= maxValue ? lmax + 1 : 0);
                }
                r->ArrayHasRollover = (umin <= 0x00070001u && rollover >= lmin && rollover <= lmax) ? 1 : 0;
                r->ArrayRolloverValue = r->ArrayHasRollover ? (uint32_t)rollover : 0;
                if (r->F24Kind == FnRemapF24Unavailable && umin <= FNREMAP_USAGE_F24 && umax >= FNREMAP_USAGE_F24) {
                    int64_t f24 = lmin + (int64_t)(FNREMAP_USAGE_F24 - umin);
                    if (f24 <= lmax && f24 <= maxValue) {
                        r->F24Kind = FnRemapF24Array;
                        r->ArrayF24Value = (uint32_t)f24;
                    }
                }
                if (r->DeleteKind == FnRemapF24Unavailable && umin <= FNREMAP_USAGE_DELETE && umax >= FNREMAP_USAGE_DELETE) {
                    int64_t del = lmin + (int64_t)(FNREMAP_USAGE_DELETE - umin);
                    if (del <= lmax && del <= maxValue) {
                        r->DeleteKind = FnRemapF24Array;
                        r->ArrayDeleteValue = (uint32_t)del;
                    }
                }
            }
        }
    }

    r->InputBits = start + size * count;
    return 1;
}

int FnRemapParseDescriptor(const uint8_t* Descriptor, size_t Length, FNREMAP_LAYOUT* Layout)
{
    /* The parser state is large (one entry per report ID), so it lives on the heap, not the stack. */
    PARSER* P;
    size_t pos = 0;
    uint32_t id;
    int ok = 1;

    if (Layout == NULL) {
        return 0;
    }
    memset(Layout, 0, sizeof(*Layout));
    if (Descriptor == NULL || Length == 0) {
        return 0;
    }
    P = (PARSER*)calloc(1, sizeof(PARSER));
    if (P == NULL) {
        return 0;
    }

    while (pos < Length) {
        uint8_t prefix = Descriptor[pos++];
        uint32_t size;
        uint32_t type;
        uint32_t tag;
        uint32_t data = 0;
        uint32_t i;

        if (prefix == 0xFE) {
            /* Long item: size byte, tag byte, data. None are defined; skip it. */
            if (pos + 2 > Length) {
                ok = 0;
                break;
            }
            size = Descriptor[pos];
            pos += 2;
            if (pos + size > Length) {
                ok = 0;
                break;
            }
            pos += size;
            continue;
        }

        size = prefix & 0x03;
        if (size == 3) {
            size = 4;
        }
        type = (prefix >> 2) & 0x03;
        tag = (prefix >> 4) & 0x0F;
        if (pos + size > Length) {
            ok = 0;
            break;
        }
        for (i = 0; i < size; i++) {
            data |= (uint32_t)Descriptor[pos + i] << (8 * i);
        }
        pos += size;

        if (type == 0) { /* Main */
            if (tag == 0x8 && !HandleInput(P, data)) {
                ok = 0;
            }
            /* Output (0x9), Feature (0xB), Collection (0xA), End Collection (0xC): nothing to record.
               Local items end with every main item. */
            memset(&P->Local, 0, sizeof(P->Local));
        } else if (type == 1) { /* Global */
            switch (tag) {
            case 0x0: P->Global.UsagePage = data & 0xFFFFu; break;
            case 0x1: P->Global.LogicalMin = SignExtend(data, size); break;
            case 0x2:
                P->Global.LogicalMax = SignExtend(data, size);
                P->Global.LogicalMaxRaw = data;
                P->Global.LogicalMaxSize = size;
                break;
            case 0x7: P->Global.ReportSize = data; break;
            case 0x8:
                if (data == 0 || data > 0xFF) {
                    ok = 0;
                } else {
                    P->Global.ReportId = data;
                    P->UsesReportIds = 1;
                }
                break;
            case 0x9: P->Global.ReportCount = data; break;
            case 0xA:
                if (P->StackDepth < MAX_PUSH) {
                    P->Stack[P->StackDepth++] = P->Global;
                } else {
                    ok = 0;
                }
                break;
            case 0xB:
                if (P->StackDepth > 0) {
                    P->Global = P->Stack[--P->StackDepth];
                } else {
                    ok = 0;
                }
                break;
            default: break; /* physical range, unit, unit exponent */
            }
        } else if (type == 2) { /* Local */
            switch (tag) {
            case 0x0: AddUsageRange(P, FullUsage(P, data, size), FullUsage(P, data, size)); break;
            case 0x1:
                P->Local.PendingMin = FullUsage(P, data, size);
                P->Local.HasPendingMin = 1;
                break;
            case 0x2:
                if (P->Local.HasPendingMin) {
                    AddUsageRange(P, P->Local.PendingMin, FullUsage(P, data, size));
                    P->Local.HasPendingMin = 0;
                }
                break;
            default: break; /* designators, strings, delimiters */
            }
        }
        if (!ok) {
            break;
        }
        if (P->Global.ReportSize > 32 && P->Global.ReportSize != 0) {
            /* No HID field is wider than 32 bits; treat as malformed. */
            ok = 0;
            break;
        }
    }

    if (!ok) {
        free(P);
        memset(Layout, 0, sizeof(*Layout));
        return 0;
    }

    Layout->UsesReportIds = P->UsesReportIds;
    for (id = 0; id < MAX_REPORT_IDS; id++) {
        const REPORT_INFO* r = &P->Reports[id];
        uint32_t bytes = (r->InputBits + 7) / 8 + (P->UsesReportIds ? 1u : 0u);
        if (r->InputBits > 0 && bytes > Layout->MaxInputReportBytes) {
            Layout->MaxInputReportBytes = bytes;
        }
    }
    for (id = 0; id < MAX_REPORT_IDS; id++) {
        const REPORT_INFO* r = &P->Reports[id];
        if (r->HasFn && r->HasLeftCtrl) {
            Layout->Valid = 1;
            Layout->ReportId = (uint8_t)id;
            Layout->ReportBits = r->InputBits;
            Layout->FnUsage = r->FnUsage;
            Layout->FnBit = r->FnBit;
            Layout->FnSize = r->FnSize;
            Layout->LeftCtrlBit = r->LeftCtrlBit;
            Layout->F24Kind = r->F24Kind;
            Layout->F24Bit = r->F24Bit;
            Layout->ArrayBit = r->ArrayBit;
            Layout->ArrayElementBits = r->ArrayElementBits;
            Layout->ArrayCount = r->ArrayCount;
            Layout->ArrayF24Value = r->ArrayF24Value;
            Layout->ArrayEmptyValue = r->ArrayEmptyValue;
            Layout->ArrayRolloverValue = r->ArrayRolloverValue;
            Layout->ArrayHasRollover = r->ArrayHasRollover;
            Layout->HasArray = r->HasArray;
            Layout->HasLock = r->HasLock;
            Layout->LockBit = r->LockBit;
            Layout->DeleteKind = r->DeleteKind;
            Layout->DeleteBit = r->DeleteBit;
            Layout->ArrayDeleteValue = r->ArrayDeleteValue;
            Layout->HasModifiers = r->ModifierMask == 0xFFu ? 1 : 0;
            if (Layout->HasModifiers) {
                memcpy(Layout->ModifierBit, r->ModifierBit, sizeof(Layout->ModifierBit));
            }
            break;
        }
    }
    free(P);
    return Layout->Valid;
}

/* ---------------------------------------------------------------------------------------------
 * Report rewriting
 * ------------------------------------------------------------------------------------------- */

static uint8_t* ReportData(const FNREMAP_LAYOUT* Layout, uint8_t* Report, size_t Length)
{
    size_t header = Layout->UsesReportIds ? 1 : 0;
    if (!Layout->Valid || Report == NULL || Length < header) {
        return NULL;
    }
    if (header && Report[0] != Layout->ReportId) {
        return NULL;
    }
    if (Length < header + (Layout->ReportBits + 7) / 8) {
        return NULL; /* short report: never guess */
    }
    return Report + header;
}

int FnRemapIsFnDown(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length)
{
    uint8_t* data;
    if (Layout == NULL) {
        return 0;
    }
    data = ReportData(Layout, (uint8_t*)Report, Length);
    if (data == NULL) {
        return 0;
    }
    return GetBits(data, Layout->FnBit, Layout->FnSize) != 0;
}

int FnRemapIsLockDown(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length)
{
    uint8_t* data;
    if (Layout == NULL || !Layout->HasLock) {
        return 0;
    }
    data = ReportData(Layout, (uint8_t*)Report, Length);
    if (data == NULL) {
        return 0;
    }
    return GetBits(data, Layout->LockBit, 1) != 0;
}

/* Adds a keyboard usage to the report: its bitmap bit, or a free key-array slot (Kind is FNREMAP_F24_KIND).
   A full array or rollover leaves the report as it is: the key waits until a slot frees up. */
static void AddKey(const FNREMAP_LAYOUT* Layout, uint8_t* Data, uint8_t Kind, uint32_t Bit, uint32_t ArrayValue)
{
    uint32_t i;
    if (Kind == FnRemapF24Bitmap) {
        SetBits(Data, Bit, 1, 1);
        return;
    }
    if (Kind == FnRemapF24Array && Layout->HasArray) {
        uint32_t bits = Layout->ArrayElementBits;
        uint32_t freeSlot = 0xFFFFFFFFu;
        for (i = 0; i < Layout->ArrayCount; i++) {
            uint32_t v = GetBits(Data, Layout->ArrayBit + i * bits, bits);
            if (v == ArrayValue) {
                return; /* already there */
            }
            if (Layout->ArrayHasRollover && v == Layout->ArrayRolloverValue) {
                return; /* too many keys: the keyboard reports rollover, keep it */
            }
            if (v == Layout->ArrayEmptyValue && freeSlot == 0xFFFFFFFFu) {
                freeSlot = i;
            }
        }
        if (freeSlot != 0xFFFFFFFFu) {
            SetBits(Data, Layout->ArrayBit + freeSlot * bits, bits, ArrayValue);
        }
    }
    /* no field for this usage: the key does nothing, as with Windows' own driver */
}

/* Modifier usage offsets from 0xE0 (HID Usage Tables, keyboard page). */
#define MOD_LEFT_CTRL 0
#define MOD_LEFT_ALT 2
#define MOD_LEFT_GUI 3
#define MOD_RIGHT_CTRL 4
#define MOD_RIGHT_ALT 6
#define MOD_RIGHT_GUI 7

static int SwapPair(const FNREMAP_LAYOUT* Layout, uint8_t* Data, int A, int B)
{
    uint32_t a = GetBits(Data, Layout->ModifierBit[A], 1);
    uint32_t b = GetBits(Data, Layout->ModifierBit[B], 1);
    if (a == b) {
        return 0;
    }
    SetBits(Data, Layout->ModifierBit[A], 1, b);
    SetBits(Data, Layout->ModifierBit[B], 1, a);
    return 1;
}

/* Swaps Command (GUI) with Option (Alt) or with Control, left with left and right with right. Returns 1 if
   a bit changed. Does nothing without all eight modifier fields. */
static int SwapModifiers(const FNREMAP_LAYOUT* Layout, uint8_t* Data, int Swap)
{
    int changed = 0;
    if (!Layout->HasModifiers) {
        return 0;
    }
    if (Swap == (int)FnRemapSwapCommandOption) {
        changed |= SwapPair(Layout, Data, MOD_LEFT_GUI, MOD_LEFT_ALT);
        changed |= SwapPair(Layout, Data, MOD_RIGHT_GUI, MOD_RIGHT_ALT);
    } else if (Swap == (int)FnRemapSwapCommandControl) {
        changed |= SwapPair(Layout, Data, MOD_LEFT_GUI, MOD_LEFT_CTRL);
        changed |= SwapPair(Layout, Data, MOD_RIGHT_GUI, MOD_RIGHT_CTRL);
    }
    return changed;
}

int FnRemapApply(const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, uint8_t* Report, size_t Length)
{
    uint8_t* data;
    FNREMAP_MODE fnMode = FNREMAP_FN_MODE(Mode);
    int changed = 0;

    if (Layout == NULL) {
        return 0;
    }
    data = ReportData(Layout, Report, Length);
    if (data == NULL) {
        return 0;
    }

    /* The modifier swap (1.7.0.0) comes first, on the keys as pressed; globe's Left Ctrl below is added after
       it, so globe is Left Ctrl in every layout. */
    if (SwapModifiers(Layout, data, FNREMAP_MOD_LAYOUT(Mode))) {
        changed = 1;
    }

    /* The lock key (1.6.0.0): its consumer usage never goes up either (hidparse cannot translate 0x019E,
       see FnRemap.h), and unless the mode says otherwise it is forward Delete while it is held. */
    if (Layout->HasLock && GetBits(data, Layout->LockBit, 1) != 0) {
        SetBits(data, Layout->LockBit, 1, 0);
        if (FNREMAP_LOCK_DELETE(Mode)) {
            AddKey(Layout, data, Layout->DeleteKind, Layout->DeleteBit, Layout->ArrayDeleteValue);
        }
        changed = 1;
    }

    if (GetBits(data, Layout->FnBit, Layout->FnSize) == 0) {
        return changed; /* Fn up: the report goes up as the keyboard sent it, apart from the swap and the lock key */
    }

    /* The Fn bit itself never goes up, in any mode (see FnRemap.h, "Why the Fn bit is cleared"): kbdhid
       cannot translate the vendor usage, and a report that carries it makes kbdhid keep its old key
       state, so the releases in the next report are lost. */
    SetBits(data, Layout->FnBit, Layout->FnSize, 0);

    if (fnMode == FnRemapLeftCtrl) {
        SetBits(data, Layout->LeftCtrlBit, 1, 1); /* no-op when the real Left Ctrl is down as well */
    } else if (fnMode == FnRemapF24) {
        /* without an F24 field globe does nothing, as with Windows' own driver */
        AddKey(Layout, data, Layout->F24Kind, Layout->F24Bit, Layout->ArrayF24Value);
    }
    /* FnRemapNone: globe does nothing */
    return 1;
}

/* ---------------------------------------------------------------------------------------------
 * Mapping names
 * ------------------------------------------------------------------------------------------- */

static int EqualsNoCase(const char* A, const char* B)
{
    while (*A && *B) {
        char a = *A++;
        char b = *B++;
        if (a >= 'A' && a <= 'Z') {
            a = (char)(a - 'A' + 'a');
        }
        if (b >= 'A' && b <= 'Z') {
            b = (char)(b - 'A' + 'a');
        }
        if (a != b) {
            return 0;
        }
    }
    return *A == 0 && *B == 0;
}

FNREMAP_MODE FnRemapModeFromNumber(uint32_t Value)
{
    switch (Value) {
    case 1: return FnRemapF24;
    case 2: return FnRemapNone;
    default: return FnRemapLeftCtrl;
    }
}

FNREMAP_MODE FnRemapParseMode(const char* Text)
{
    char trimmed[32];
    size_t n = 0;
    if (Text == NULL) {
        return FnRemapLeftCtrl;
    }
    while (*Text == ' ' || *Text == '\t') {
        Text++;
    }
    while (Text[n] && n < sizeof(trimmed) - 1) {
        trimmed[n] = Text[n];
        n++;
    }
    if (Text[n] != 0) {
        return FnRemapLeftCtrl; /* longer than any valid name */
    }
    while (n > 0 && (trimmed[n - 1] == ' ' || trimmed[n - 1] == '\t')) {
        n--;
    }
    trimmed[n] = 0;

    if (EqualsNoCase(trimmed, "F24") || EqualsNoCase(trimmed, "1")) {
        return FnRemapF24;
    }
    if (EqualsNoCase(trimmed, "None") || EqualsNoCase(trimmed, "Off") || EqualsNoCase(trimmed, "2")) {
        return FnRemapNone;
    }
    return FnRemapLeftCtrl; /* "LeftCtrl", "Ctrl", "LeftControl", "0", empty, or unknown */
}

const char* FnRemapModeName(FNREMAP_MODE Mode)
{
    switch (FNREMAP_FN_MODE(Mode)) {
    case FnRemapF24: return "F24";
    case FnRemapNone: return "None";
    default: return "LeftCtrl";
    }
}

int FnRemapLockModeFromNumber(uint32_t Value)
{
    return Value == 1 ? 1 : 0;
}

int FnRemapParseLockMode(const char* Text)
{
    char trimmed[32];
    size_t n = 0;
    if (Text == NULL) {
        return 0;
    }
    while (*Text == ' ' || *Text == '\t') {
        Text++;
    }
    while (Text[n] && n < sizeof(trimmed) - 1) {
        trimmed[n] = Text[n];
        n++;
    }
    if (Text[n] != 0) {
        return 0; /* longer than any valid name: Delete */
    }
    while (n > 0 && (trimmed[n - 1] == ' ' || trimmed[n - 1] == '\t')) {
        n--;
    }
    trimmed[n] = 0;
    if (EqualsNoCase(trimmed, "None") || EqualsNoCase(trimmed, "Off") || EqualsNoCase(trimmed, "Nothing") ||
        EqualsNoCase(trimmed, "1")) {
        return 1;
    }
    return 0; /* "Delete", "Del", "0", empty, or unknown */
}

int FnRemapModifierLayoutFromNumber(uint32_t Value)
{
    switch (Value) {
    case 1: return (int)FnRemapSwapCommandControl;
    case 2: return (int)FnRemapSwapCommandOption;
    default: return 0;
    }
}

int FnRemapParseModifierLayout(const char* Text)
{
    char trimmed[32];
    size_t n = 0;
    if (Text == NULL) {
        return 0;
    }
    while (*Text == ' ' || *Text == '\t') {
        Text++;
    }
    while (Text[n] && n < sizeof(trimmed) - 1) {
        trimmed[n] = Text[n];
        n++;
    }
    if (Text[n] != 0) {
        return 0; /* longer than any valid name: no swap */
    }
    while (n > 0 && (trimmed[n - 1] == ' ' || trimmed[n - 1] == '\t')) {
        n--;
    }
    trimmed[n] = 0;
    if (EqualsNoCase(trimmed, "SwapCommandOption") || EqualsNoCase(trimmed, "2")) {
        return (int)FnRemapSwapCommandOption;
    }
    if (EqualsNoCase(trimmed, "SwapCommandControl") || EqualsNoCase(trimmed, "1")) {
        return (int)FnRemapSwapCommandControl;
    }
    return 0; /* "Native", "None", "0", empty, or unknown */
}

const char* FnRemapModifierLayoutName(FNREMAP_MODE Mode)
{
    switch (FNREMAP_MOD_LAYOUT(Mode)) {
    case FnRemapSwapCommandOption: return "SwapCommandOption";
    case FnRemapSwapCommandControl: return "SwapCommandControl";
    default: return "Native";
    }
}

/* ---------------------------------------------------------------------------------------------
 * Report FIFO
 * ------------------------------------------------------------------------------------------- */

void FnRemapRingInit(FNREMAP_RING* Ring)
{
    memset(Ring, 0, sizeof(*Ring));
}

void FnRemapRingClear(FNREMAP_RING* Ring)
{
    uint32_t dropped = Ring->Dropped;
    memset(Ring, 0, sizeof(*Ring)); /* also wipes the stored report bytes */
    Ring->Dropped = dropped;
}

int FnRemapRingPush(FNREMAP_RING* Ring, const uint8_t* Report, size_t Length)
{
    int kept = 1;
    uint32_t slot;
    if (Length > FNREMAP_RING_SLOT_BYTES) {
        Length = FNREMAP_RING_SLOT_BYTES;
    }
    if (Ring->Count == FNREMAP_RING_SLOTS) {
        Ring->Head = (Ring->Head + 1) % FNREMAP_RING_SLOTS;
        Ring->Count--;
        Ring->Dropped++;
        kept = 0;
    }
    slot = (Ring->Head + Ring->Count) % FNREMAP_RING_SLOTS;
    memcpy(Ring->Data[slot], Report, Length);
    Ring->Length[slot] = (uint16_t)Length;
    Ring->Count++;
    return kept;
}

size_t FnRemapRingPop(FNREMAP_RING* Ring, uint8_t* Buffer, size_t BufferLength)
{
    size_t length;
    uint32_t slot;
    if (Ring->Count == 0) {
        return 0;
    }
    slot = Ring->Head;
    length = Ring->Length[slot];
    if (length > BufferLength) {
        length = BufferLength;
    }
    memcpy(Buffer, Ring->Data[slot], length);
    memset(Ring->Data[slot], 0, sizeof(Ring->Data[slot]));
    Ring->Length[slot] = 0;
    Ring->Head = (Ring->Head + 1) % FNREMAP_RING_SLOTS;
    Ring->Count--;
    return length;
}

/* ---------------------------------------------------------------------------------------------
 * Key-state guard
 * ------------------------------------------------------------------------------------------- */

void FnRemapGuardInit(FNREMAP_GUARD* Guard)
{
    memset(Guard, 0, sizeof(*Guard));
}

size_t FnRemapKeyboardReportBytes(const FNREMAP_LAYOUT* Layout)
{
    size_t bytes;
    if (Layout == NULL || !Layout->Valid) {
        return 0;
    }
    bytes = (Layout->ReportBits + 7) / 8 + (Layout->UsesReportIds ? 1u : 0u);
    return (bytes == 0 || bytes > FNREMAP_GUARD_REPORT_BYTES) ? 0 : bytes;
}

static int IsKeyboardReport(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length)
{
    return FnRemapKeyboardReportBytes(Layout) != 0 && ReportData(Layout, (uint8_t*)Report, Length) != NULL;
}

static int AnyDataBitSet(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Bytes)
{
    size_t i;
    for (i = Layout->UsesReportIds ? 1u : 0u; i < Bytes; i++) {
        if (Report[i] != 0) {
            return 1;
        }
    }
    return 0;
}

/* Which held keys Mode adds a key for in Raw: 1 = globe (unless FnMapping=None), 2 = (1.6.0.0) the lock key
   (unless LockMapping=None, and only if the report has a place for Delete). The guard polls while any is. */
#define HELD_GLOBE 1
#define HELD_LOCK 2
static int AddsKey(const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, const uint8_t* Raw, size_t Bytes)
{
    int held = 0;
    if (FNREMAP_FN_MODE(Mode) != FnRemapNone && FnRemapIsFnDown(Layout, Raw, Bytes)) {
        held |= HELD_GLOBE;
    }
    if (FNREMAP_LOCK_DELETE(Mode) && Layout->DeleteKind != FnRemapF24Unavailable &&
        FnRemapIsLockDown(Layout, Raw, Bytes)) {
        held |= HELD_LOCK;
    }
    return held;
}

/* 1 if Mode still adds a key for what was held (Held from AddsKey, possibly under an older mode). */
static int StillAdds(uint8_t Held, FNREMAP_MODE Mode)
{
    return ((Held & HELD_GLOBE) && FNREMAP_FN_MODE(Mode) != FnRemapNone) ||
           ((Held & HELD_LOCK) && FNREMAP_LOCK_DELETE(Mode));
}

/* Raw and Sent may not point into the guard itself. */
static void Remember(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, const uint8_t* Raw,
                     const uint8_t* Sent, size_t Bytes)
{
    memcpy(Guard->LastRaw, Raw, Bytes);
    memcpy(Guard->LastSent, Sent, Bytes);
    Guard->LastLength = (uint16_t)Bytes;
    Guard->HaveLast = 1;
    Guard->LastFnDown = (uint8_t)AddsKey(Layout, Mode, Raw, Bytes);
    Guard->LastAnyDown = (uint8_t)AnyDataBitSet(Layout, Sent, Bytes);
    Guard->HavePending = 0; /* a new state went up: an answer waiting for confirmation is out of date */
}

static int InKeyArray(const FNREMAP_LAYOUT* Layout, uint32_t Bit)
{
    return Layout->HasArray && Bit >= Layout->ArrayBit &&
           Bit < Layout->ArrayBit + (uint32_t)Layout->ArrayElementBits * Layout->ArrayCount;
}

/* 1 if Polled only lets go of things Last had down: every bit set in Polled is set in Last (outside the
   key array), and every key in Polled's array is in Last's array (keys may move to other slots). An
   answer that would press anything, or that reports rollover, is not a release. Reports include the ID. */
static int OnlyReleases(const FNREMAP_LAYOUT* Layout, const uint8_t* Last, const uint8_t* Polled)
{
    const uint8_t* last = Last + (Layout->UsesReportIds ? 1 : 0);
    const uint8_t* polled = Polled + (Layout->UsesReportIds ? 1 : 0);
    uint32_t bit, i, j;

    for (bit = 0; bit < Layout->ReportBits; bit++) {
        if (InKeyArray(Layout, bit)) {
            continue;
        }
        if (GetBits(polled, bit, 1) && !GetBits(last, bit, 1)) {
            return 0;
        }
    }
    if (Layout->HasArray) {
        uint32_t size = Layout->ArrayElementBits;
        for (i = 0; i < Layout->ArrayCount; i++) {
            uint32_t v = GetBits(polled, Layout->ArrayBit + i * size, size);
            int found = 0;
            if (v == Layout->ArrayEmptyValue) {
                continue;
            }
            if (Layout->ArrayHasRollover && v == Layout->ArrayRolloverValue) {
                return 0;
            }
            for (j = 0; j < Layout->ArrayCount && !found; j++) {
                found = GetBits(last, Layout->ArrayBit + j * size, size) == v;
            }
            if (!found) {
                return 0;
            }
        }
    }
    return 1;
}

int FnRemapGuardWantsPoll(const FNREMAP_GUARD* Guard, FNREMAP_MODE Mode)
{
    return Guard != NULL && Guard->HaveLast && StillAdds(Guard->LastFnDown, Mode) &&
           Guard->Trust != FnRemapTrustNo;
}

uint32_t FnRemapGuardOnReport(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode,
                              uint8_t* Report, size_t Length)
{
    uint8_t raw[FNREMAP_GUARD_REPORT_BYTES];
    size_t bytes = FnRemapKeyboardReportBytes(Layout);

    if (Guard == NULL || bytes == 0 || !IsKeyboardReport(Layout, Report, Length)) {
        FnRemapApply(Layout, Mode, Report, Length); /* other reports: unchanged, as before */
        return 0;
    }
    memcpy(raw, Report, bytes);
    FnRemapApply(Layout, Mode, Report, Length);

    Guard->Sequence++;
    Remember(Guard, Layout, Mode, raw, Report, bytes);
    memset(raw, 0, sizeof(raw));

    if (!FnRemapGuardWantsPoll(Guard, Mode)) {
        return 0;
    }
    return Guard->Trust == FnRemapTrustUnknown ? FNREMAP_GUARD_FIRST_POLL_MS : FNREMAP_GUARD_POLL_MS;
}

void FnRemapGuardBeginPoll(FNREMAP_GUARD* Guard)
{
    Guard->Polling = 1;
    Guard->PollSequence = Guard->Sequence;
    Guard->Stats.Polls++;
}

size_t FnRemapGuardOnPoll(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, int Ok,
                          const uint8_t* Polled, size_t PolledLength, uint8_t* Out, size_t OutSize,
                          uint32_t* NextPollMs)
{
    uint8_t raw[FNREMAP_GUARD_REPORT_BYTES];
    size_t bytes = FnRemapKeyboardReportBytes(Layout);
    size_t sent = 0;
    int fnDown;

    if (NextPollMs != NULL) {
        *NextPollMs = 0;
    }
    if (Guard == NULL) {
        return 0;
    }
    Guard->Polling = 0;
    if (bytes == 0) {
        return 0;
    }

    if (!Ok || Polled == NULL || !IsKeyboardReport(Layout, Polled, PolledLength)) {
        Guard->Stats.PollFailures++;
        if (Guard->PollFailures < 0xFF) {
            Guard->PollFailures++;
        }
        if (Guard->PollFailures >= FNREMAP_GUARD_MAX_POLL_FAILURES && Guard->Trust != FnRemapTrustYes) {
            Guard->Trust = FnRemapTrustNo; /* GET_REPORT does not work on this keyboard */
        }
    } else if (Guard->Sequence != Guard->PollSequence) {
        Guard->PollFailures = 0;
        Guard->Stats.PollStale++; /* a newer interrupt report (or keys-up) already went up; it wins */
    } else {
        Guard->PollFailures = 0;
        if (Guard->HaveLast && StillAdds(Guard->LastFnDown, Mode)) {
            memcpy(raw, Polled, bytes);
            fnDown = AddsKey(Layout, Mode, raw, bytes); /* globe or the lock key, whichever adds a key */
            if (fnDown && Guard->Trust == FnRemapTrustUnknown) {
                Guard->Trust = FnRemapTrustYes;
            }
            if (memcmp(raw, Guard->LastRaw, bytes) == 0) {
                Guard->HavePending = 0; /* the keyboard agrees with what Windows was told */
            } else if (Guard->Trust != FnRemapTrustYes) {
                /* Not known yet whether GET_REPORT reflects globe on this keyboard: only a probe, never
                   acted on, so it cannot release Ctrl in the middle of a real hold. */
                Guard->HavePending = 0;
                Guard->Stats.PollIgnored++;
                if (!fnDown && ++Guard->Strikes >= FNREMAP_GUARD_MAX_STRIKES) {
                    Guard->Trust = FnRemapTrustNo; /* GET_REPORT never shows Fn on this keyboard */
                }
            } else if (!OnlyReleases(Layout, Guard->LastRaw, raw)) {
                /* It would press something the interrupt pipe never reported: never invent a key. */
                Guard->HavePending = 0;
                Guard->Stats.PollIgnored++;
            } else if (!Guard->HavePending || Guard->PendingSequence != Guard->Sequence ||
                       memcmp(raw, Guard->PendingRaw, bytes) != 0) {
                /* A release Windows was not told about. Believe it only if the next poll says the same. */
                memcpy(Guard->PendingRaw, raw, bytes);
                Guard->PendingSequence = Guard->Sequence;
                Guard->HavePending = 1;
            } else if (OutSize >= bytes) {
                /* The same release twice in a row, no report in between: the report that said so was lost. */
                memcpy(Out, raw, bytes);
                FnRemapApply(Layout, Mode, Out, bytes);
                Remember(Guard, Layout, Mode, raw, Out, bytes);
                Guard->Sequence++; /* newer than any poll still running */
                Guard->Stats.Corrections++;
                sent = bytes;
            }
            memset(raw, 0, sizeof(raw));
        }
    }

    if (NextPollMs != NULL && FnRemapGuardWantsPoll(Guard, Mode)) {
        *NextPollMs = FNREMAP_GUARD_POLL_MS;
    }
    return sent;
}

size_t FnRemapGuardKeysUp(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, int Force, uint8_t* Out,
                          size_t OutSize)
{
    size_t bytes = FnRemapKeyboardReportBytes(Layout);
    uint32_t i;

    if (Guard == NULL || bytes == 0 || Out == NULL || OutSize < bytes || !Guard->HaveLast) {
        return 0;
    }
    if (!Force && !Guard->LastAnyDown) {
        return 0;
    }
    memset(Out, 0, bytes);
    if (Layout->UsesReportIds) {
        Out[0] = Layout->ReportId;
    }
    if (Layout->HasArray && Layout->ArrayEmptyValue != 0) {
        uint8_t* data = Out + (Layout->UsesReportIds ? 1 : 0);
        for (i = 0; i < Layout->ArrayCount; i++) {
            SetBits(data, Layout->ArrayBit + i * Layout->ArrayElementBits, Layout->ArrayElementBits,
                    Layout->ArrayEmptyValue);
        }
    }
    Remember(Guard, Layout, FNREMAP_MAKE_MODE(FnRemapNone, 1), Out, Out, bytes);
    Guard->LastAnyDown = 0;
    Guard->Sequence++; /* newer than any poll still running */
    Guard->Stats.KeysUpSent++;
    return bytes;
}

size_t FnRemapGuardRemap(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, uint8_t* Out,
                         size_t OutSize)
{
    uint8_t raw[FNREMAP_GUARD_REPORT_BYTES];
    size_t bytes = FnRemapKeyboardReportBytes(Layout);

    if (Guard == NULL || bytes == 0 || Out == NULL || OutSize < bytes || !Guard->HaveLast) {
        return 0;
    }
    memcpy(raw, Guard->LastRaw, bytes);
    memcpy(Out, raw, bytes);
    /* Also for the kill switch (None): FnRemapApply drops the Fn bit, so kbdhid takes the new state at once. */
    FnRemapApply(Layout, Mode, Out, bytes);
    if (memcmp(Out, Guard->LastSent, bytes) == 0) {
        Guard->LastFnDown = (uint8_t)AddsKey(Layout, Mode, raw, bytes);
        memset(raw, 0, sizeof(raw));
        return 0;
    }
    Remember(Guard, Layout, Mode, raw, Out, bytes);
    Guard->Sequence++;
    Guard->Stats.Remaps++;
    memset(raw, 0, sizeof(raw));
    return bytes;
}

/* ---------------------------------------------------------------------------------------------
 * Opt-in report trace (report ID, length and the Fn bit only)
 * ------------------------------------------------------------------------------------------- */

int FnRemapTraceFn(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length)
{
    uint8_t* data;
    if (Layout == NULL) {
        return FNREMAP_TRACE_NONE;
    }
    data = ReportData(Layout, (uint8_t*)Report, Length);
    if (data == NULL) {
        return FNREMAP_TRACE_NONE;
    }
    return GetBits(data, Layout->FnBit, Layout->FnSize) != 0 ? 1 : 0;
}

uint8_t FnRemapTraceReportId(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length)
{
    if (Layout == NULL || !Layout->UsesReportIds || Report == NULL || Length == 0) {
        return 0;
    }
    return Report[0];
}

void FnRemapTraceAdd(FNREMAP_TRACE* Trace, uint32_t Ms, FNREMAP_TRACE_SOURCE Source, uint8_t ReportId, size_t Length,
                     int FnIn, int FnOut, FNREMAP_MODE Mode)
{
    FNREMAP_TRACE_ENTRY* e;
    if (Trace == NULL) {
        return;
    }
    e = &Trace->Entry[Trace->Total % FNREMAP_TRACE_ENTRIES];
    e->Ms = Ms;
    e->Source = (uint8_t)Source;
    e->ReportId = ReportId;
    e->Length = (uint16_t)(Length > 0xFFFF ? 0xFFFF : Length);
    e->FnIn = (uint8_t)(FnIn == 0 || FnIn == 1 ? FnIn : FNREMAP_TRACE_NONE);
    e->FnOut = (uint8_t)(FnOut == 0 || FnOut == 1 ? FnOut : FNREMAP_TRACE_NONE);
    e->Mode = (uint8_t)Mode;
    Trace->Total++;
}

typedef struct TEXT_OUT {
    char*  Buffer;
    size_t Size;
    size_t Used;
} TEXT_OUT;

static void PutText(TEXT_OUT* t, const char* s)
{
    while (*s && t->Used + 1 < t->Size) {
        t->Buffer[t->Used++] = *s++;
    }
    t->Buffer[t->Used] = 0;
}

static void PutNumber(TEXT_OUT* t, uint32_t v, int hex2)
{
    char digits[12];
    int n = 0;
    if (hex2) {
        static const char hex[] = "0123456789ABCDEF";
        digits[0] = hex[(v >> 4) & 0xF];
        digits[1] = hex[v & 0xF];
        digits[2] = 0;
        PutText(t, digits);
        return;
    }
    do {
        digits[n++] = (char)('0' + v % 10);
        v /= 10;
    } while (v != 0 && n < 11);
    while (n > 0) {
        char one[2];
        one[0] = digits[--n];
        one[1] = 0;
        PutText(t, one);
    }
}

static const char* FnText(uint8_t fn) { return fn == 0 ? "0" : (fn == 1 ? "1" : "-"); }

size_t FnRemapTraceFormat(const FNREMAP_TRACE* Trace, char* Buffer, size_t Size)
{
    static const char* const sources[] = { "int", "poll", "pollfail", "keysup", "remap" };
    TEXT_OUT t;
    uint32_t count, first, i;
    if (Buffer == NULL || Size == 0) {
        return 0;
    }
    t.Buffer = Buffer;
    t.Size = Size;
    t.Used = 0;
    Buffer[0] = 0;
    if (Trace == NULL) {
        return 0;
    }
    count = Trace->Total < FNREMAP_TRACE_ENTRIES ? Trace->Total : FNREMAP_TRACE_ENTRIES;
    first = Trace->Total - count;
    PutText(&t, "events=");
    PutNumber(&t, Trace->Total, 0);
    for (i = 0; i < count; i++) {
        const FNREMAP_TRACE_ENTRY* e = &Trace->Entry[(first + i) % FNREMAP_TRACE_ENTRIES];
        PutText(&t, "; ");
        PutNumber(&t, e->Ms, 0);
        PutText(&t, " ");
        PutText(&t, e->Source < sizeof(sources) / sizeof(sources[0]) ? sources[e->Source] : "?");
        PutText(&t, " id=");
        PutNumber(&t, e->ReportId, 1);
        PutText(&t, " len=");
        PutNumber(&t, e->Length, 0);
        PutText(&t, " fn=");
        PutText(&t, FnText(e->FnIn));
        PutText(&t, ">");
        PutText(&t, FnText(e->FnOut));
        PutText(&t, " ");
        PutText(&t, FnRemapModeName((FNREMAP_MODE)e->Mode));
    }
    return t.Used;
}
