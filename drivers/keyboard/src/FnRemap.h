/*
 * FnRemap: the hardware-independent part of the Orchard keyboard driver.
 *
 * It reads a HID report descriptor, finds the Apple Fn/globe bit and the keyboard fields of the same
 * input report, and rewrites that report so Windows sees Fn as another key (Left Ctrl or F24).
 * Plain C99 with no Windows headers, so tests/FnRemapTests.c builds and runs it without hardware.
 *
 * Nothing here logs report contents. The rewriter (FnRemapApply) is a pure function of each report;
 * only the key-state guard below keeps the last keyboard report in memory, to resend or release it.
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

/*
 * What the Fn/globe key turns into. The registry value FnMapping selects it (see FnRemapParseMode).
 *
 * Driver 1.6.0.0: the same value also carries what the lock key does, as the flag FnRemapLockNone OR'd in
 * (registry value LockMapping, see FnRemapParseLockMode). Without the flag (the default) the lock key is
 * forward Delete. FNREMAP_FN_MODE() takes the globe part out of a mode.
 */
typedef enum FNREMAP_MODE {
    FnRemapLeftCtrl = 0, /* default: Fn sets the Left Ctrl modifier bit */
    FnRemapF24 = 1,      /* Fn reports keyboard usage 0x73 (F24), for Orchard's "treat F24 as Fn" layer */
    FnRemapNone = 2,     /* globe does nothing: no key added, only the Fn bit removed (see FnRemapApply) */
    FnRemapLockNone = 0x10, /* flag: the lock key does nothing (its bit is still removed) instead of Delete */
    /* Driver 1.7.0.0, registry value ModifierLayout: which modifier keys swap places (at most one of these). */
    FnRemapSwapCommandOption = 0x20, /* Command <-> Option: GUI and Alt swap, left with left, right with right */
    FnRemapSwapCommandControl = 0x40 /* Command <-> Control: GUI and Ctrl swap, left with left, right with right */
} FNREMAP_MODE;

#define FNREMAP_FN_MODE(Mode) ((FNREMAP_MODE)((int)(Mode) & 0x0F))
#define FNREMAP_LOCK_DELETE(Mode) ((((int)(Mode)) & (int)FnRemapLockNone) == 0)
/* Globe part and lock flag together, e.g. FNREMAP_MAKE_MODE(FnRemapF24, 1) for globe = F24, lock = nothing. */
#define FNREMAP_MAKE_MODE(FnMode, LockNone) ((FNREMAP_MODE)(((int)(FnMode) & 0x0F) | ((LockNone) ? (int)FnRemapLockNone : 0)))
/* The modifier swap of a mode (0, FnRemapSwapCommandOption or FnRemapSwapCommandControl), and a mode with one added. */
#define FNREMAP_MOD_LAYOUT(Mode) ((int)(Mode) & ((int)FnRemapSwapCommandOption | (int)FnRemapSwapCommandControl))
#define FNREMAP_WITH_LAYOUT(Mode, Layout) ((FNREMAP_MODE)(((int)(Mode) & ~((int)FnRemapSwapCommandOption | (int)FnRemapSwapCommandControl)) | \
                                                          ((int)(Layout) & ((int)FnRemapSwapCommandOption | (int)FnRemapSwapCommandControl))))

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

    /* Driver 1.6.0.0: the key array is recorded whether or not it reaches F24 (the Bluetooth descriptor's
       array stops at 0x65), and the lock key (Consumer 0x019E, AL Terminal Lock) in the same report. */
    uint8_t  HasArray;         /* ArrayBit, ArrayElementBits, ArrayCount, ArrayEmptyValue and rollover are set */
    uint8_t  HasLock;          /* the Fn report also carries the lock key as a 1-bit field */
    uint8_t  DeleteKind;       /* FNREMAP_F24_KIND, for keyboard usage 0x4C (Delete Forward) */
    uint32_t LockBit;
    uint32_t DeleteBit;        /* bitmap: bit of usage 0x4C */
    uint32_t ArrayDeleteValue; /* array: value that means Delete Forward */

    /* Driver 1.7.0.0: the eight modifier bits (keyboard usages 0xE0 Left Ctrl .. 0xE7 Right GUI) of the Fn
       report, each a 1-bit field. The modifier swap works only when all eight were found. */
    uint8_t  HasModifiers;
    uint32_t ModifierBit[8];
} FNREMAP_LAYOUT;

/* Usage pages Apple has used for Fn (Linux hid-apple.c apple_input_mapping()), always usage 0x0003. */
#define FNREMAP_FN_USAGE_CUSTOM    0x00FF0003u
#define FNREMAP_FN_USAGE_MSVENDOR  0xFF000003u
#define FNREMAP_FN_USAGE_HPVENDOR2 0xFF010003u

#define FNREMAP_USAGE_LEFT_CTRL 0x000700E0u
#define FNREMAP_USAGE_F24       0x00070073u
#define FNREMAP_USAGE_DELETE    0x0007004Cu /* Keyboard Delete Forward: Windows' VK_DELETE, not Backspace (0x2A) */
#define FNREMAP_USAGE_LOCK      0x000C019Eu /* Consumer AL Terminal Lock: the lock key top right on the A3203 */

/*
 * Parses a report descriptor. Returns 1 when the layout is usable for remapping (Layout->Valid),
 * 0 otherwise. MaxInputReportBytes is filled in either way, as long as the descriptor parses.
 * A malformed descriptor returns 0 with Valid = 0; the driver then passes every report through.
 */
int FnRemapParseDescriptor(const uint8_t* Descriptor, size_t Length, FNREMAP_LAYOUT* Layout);

/*
 * Rewrites one input report in place (Report includes the report ID byte when the device uses IDs).
 * Pure function of the report and the mode: Fn pressed CLEARS the Fn bit and adds the mapped key (none
 * for FnRemapNone), Fn released leaves the report as the keyboard sent it. Reports with another ID and
 * short reports are left alone. Returns 1 if the report changed.
 *
 * The Fn bit is cleared in every mode, None included (driver 1.4.0.0; 1.3.0.0 left it in for None).
 * Windows cannot use it in any mode, and every report that carries it freezes kbdhid's key state, so with
 * it left in, a key typed while globe is held stays down in Windows after it is released.
 *
 * Why the Fn bit is cleared (the stuck Ctrl of 4 and 5 December 2026). Windows' kbdhid turns each report
 * into a usage list (HidP_GetUsagesEx), diffs it against the list it kept from the last report, and
 * translates the breaks, then the makes, to scan codes (HidP_TranslateUsageAndPagesToI8042ScanCodes).
 * hidparse translates only usage pages 0x07 and 0x0C; any other page fails at once with
 * HIDP_STATUS_I8042_TRANS_UNKNOWN, after the usages before it (Left Ctrl comes first) were already
 * queued. On that failure kbdhid skips storing the new list as "previous". So with the Fn usage
 * (FF:0003) in the report, Windows got Ctrl down but kept "nothing held" as the previous state, and the
 * globe-up report (also "nothing held") looked like no change: no Ctrl break, ever. Keys pressed while
 * globe was held lost their breaks the same way (A and X on 4 December). Checked in kbdhid.sys and
 * hidparse.sys 10.0.26100.9818 with Microsoft's public symbols. Windows' own driver behaves the same,
 * but there a globe press alone queues nothing, so it goes unnoticed.
 *
 * The lock key (driver 1.6.0.0). On the A3203 it is Consumer 0x019E in the same report (data bit 67, wire
 * byte 9 mask 0x08, over the cable and over Bluetooth). hidparse translates only eight consumer usages
 * (0x18A and 0x221-0x22A, the mail and browser keys; table at .data+0x140 of hidparse.sys 10.0.26100.9974),
 * so 0x019E fails exactly like Fn: Windows makes no key of it, and a key typed while it is held stays
 * down. So its bit is cleared in every mode, and unless the mode has FnRemapLockNone, keyboard usage 0x4C
 * (Delete Forward, VK_DELETE) is added while it is held: into a free key-array slot (if all six are taken,
 * Delete waits for one, as F24 does) or the usage's bitmap bit. Backspace (0x2A) is never touched.
 *
 * The modifier swap (driver 1.7.0.0, FnRemapSwapCommandOption / FnRemapSwapCommandControl). Before anything
 * else, the physical modifier bits trade places: Command (GUI) with Option (Alt), or Command with Control,
 * left with left and right with right. Windows then gets real key presses of the swapped keys, so every
 * app (also those that ignore injected input) sees them, and a lone press and release of the key that is
 * now the Windows key opens Start. Globe's Left Ctrl is added after the swap, so globe stays Left Ctrl in
 * every layout. Each report is rewritten on its own, so a swap that changes while a modifier is held
 * moves that key to its new meaning with the next report (or the resend after the change), and nothing
 * stays held. The swap needs all eight modifier bits in the Fn report (Layout->HasModifiers).
 */
int FnRemapApply(const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, uint8_t* Report, size_t Length);

/* 1 if this report has the Fn field set (used only by tests and diagnostics, never logged). */
int FnRemapIsFnDown(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length);

/* 1 if this report has the lock key's field set (tests and the guard; never logged). */
int FnRemapIsLockDown(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length);

/*
 * Mapping from the registry. Text (case-insensitive): "LeftCtrl" (also "Ctrl", "LeftControl"), "F24",
 * "None" (also "Off"). Numbers: "0", "1", "2". Anything else, or NULL, gives the default FnRemapLeftCtrl.
 */
FNREMAP_MODE FnRemapParseMode(const char* Text);
FNREMAP_MODE FnRemapModeFromNumber(uint32_t Value);
/* Name of the globe part of a mode ("LeftCtrl", "F24", "None"). */
const char* FnRemapModeName(FNREMAP_MODE Mode);

/*
 * LockMapping from the registry: returns 1 when the lock key should do nothing, 0 for Delete. Text
 * (case-insensitive): "Delete" (also "Del", "0"), "None" (also "Off", "Nothing", "1"). Anything else, or
 * NULL, gives Delete. Numbers: 1 = nothing, anything else Delete.
 */
int FnRemapParseLockMode(const char* Text);
int FnRemapLockModeFromNumber(uint32_t Value);

/*
 * ModifierLayout from the registry (driver 1.7.0.0), the names of Orchard's modifier layout setting: returns
 * 0 (no swap), FnRemapSwapCommandOption or FnRemapSwapCommandControl. Text (case-insensitive): "Native"
 * (also "None", "0"), "SwapCommandOption" ("2"), "SwapCommandControl" ("1"). Anything else, or NULL, gives
 * 0. Numbers: 1 = SwapCommandControl, 2 = SwapCommandOption, anything else no swap.
 */
int FnRemapParseModifierLayout(const char* Text);
int FnRemapModifierLayoutFromNumber(uint32_t Value);
/* "Native", "SwapCommandOption" or "SwapCommandControl" for the swap part of a mode. */
const char* FnRemapModifierLayoutName(FNREMAP_MODE Mode);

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

/*
 * Key-state guard. The keyboard sends a report only when something changes, and Windows' kbdhid keeps
 * the keys of the last report it got held (and auto-repeats them) until the next one. So if the one
 * report that says "globe released" never reaches Windows (a USB error and pipe reset, a reader
 * restart, a transfer lost while the device stops), the Left Ctrl the driver added stays down for good.
 * Windows' own driver ignores the Fn bit, so with it the same loss goes unnoticed.
 *
 * The guard closes that hole without changing any report that arrives normally:
 *   - while globe is held (the driver is adding its key), the driver asks the keyboard for its current
 *     key state (HID GET_REPORT, Input) every FNREMAP_GUARD_POLL_MS. A poll answer can only RELEASE keys
 *     (globe, a modifier, a key in the array) that the last interrupt report had down, never press one,
 *     and it goes up to Windows only when (a) an earlier poll of this keyboard has shown globe held, so
 *     GET_REPORT is known to reflect Fn, and (b) two polls in a row gave the same answer with no
 *     interrupt report in between (driver 1.4.0.0). Until then answers are only probes. So a keyboard
 *     whose GET_REPORT lags or returns zeros can never cut a real hold, however long it lasts; a release
 *     that really was lost is put right within about half a second. A poll result older than the newest
 *     interrupt report is thrown away, so it can never undo a newer state;
 *   - on stop, removal or a reader failure it sends one all-keys-up report;
 *   - when FnMapping changes it re-sends the last report with the new mapping (so FnMapping=None
 *     releases an added Ctrl at once).
 * Keyboards whose GET_REPORT fails or does not reflect Fn are detected and polling is turned off for them.
 * Like the rest of this file it stores report bytes only in memory and never logs them; the statistics
 * are counts of guard actions, not of key presses.
 */
#define FNREMAP_GUARD_REPORT_BYTES 64
/* Until a poll has shown Fn set while globe was held, polls run FNREMAP_GUARD_FIRST_POLL_MS after the
   press: nobody releases a key that fast, so a "globe up" answer then means GET_REPORT does not show Fn
   (or the press report was stale). That answer is NOT sent up (1.3.0.0 sent it, which released Ctrl
   20 ms into a real hold); it counts as a strike, and FNREMAP_GUARD_MAX_STRIKES strikes turn polling off
   for good. */
#define FNREMAP_GUARD_FIRST_POLL_MS 20
#define FNREMAP_GUARD_POLL_MS 250
#define FNREMAP_GUARD_MAX_POLL_FAILURES 3
#define FNREMAP_GUARD_MAX_STRIKES 2

typedef enum FNREMAP_TRUST {
    FnRemapTrustUnknown = 0, /* no poll has run while globe was held yet */
    FnRemapTrustYes = 1,     /* a poll saw Fn set while globe was held: GET_REPORT reflects Fn */
    FnRemapTrustNo = 2       /* GET_REPORT fails or never shows Fn: polling is off */
} FNREMAP_TRUST;

typedef struct FNREMAP_GUARD_STATS {
    uint32_t Polls;
    uint32_t PollFailures;
    uint32_t PollStale;       /* a newer interrupt report arrived during the poll; result dropped */
    uint32_t Corrections;     /* two polls agreed on a release Windows had not been sent (a lost release) */
    uint32_t KeysUpSent;      /* all-keys-up reports sent (stop, removal, reader failure) */
    uint32_t Remaps;          /* last report re-sent after FnMapping changed */
    uint32_t PollIgnored;     /* answers not acted on: keyboard not trusted yet, or they would press a key */
} FNREMAP_GUARD_STATS;

typedef struct FNREMAP_GUARD {
    uint32_t Sequence;        /* keyboard reports seen on the interrupt pipe */
    uint32_t PollSequence;    /* Sequence when the running poll started */
    uint8_t  Polling;
    uint8_t  HaveLast;        /* a keyboard report has been sent up since start */
    uint8_t  LastFnDown;      /* the last keyboard report had globe or (1.6.0.0) the lock key held, and the
                                 mode adds a key for it (Ctrl, F24 or Delete): the guard polls meanwhile */
    uint8_t  LastAnyDown;     /* ... had any key, modifier or button set */
    uint8_t  Trust;           /* FNREMAP_TRUST */
    uint8_t  PollFailures;    /* consecutive */
    uint8_t  Strikes;         /* polls that said "globe up" before Trust was known */
    uint8_t  HavePending;     /* a trusted poll asked for a release; the next poll must agree */
    uint16_t LastLength;
    uint32_t PendingSequence; /* Sequence when that answer came */
    uint8_t  LastRaw[FNREMAP_GUARD_REPORT_BYTES];  /* as the keyboard sent it */
    uint8_t  LastSent[FNREMAP_GUARD_REPORT_BYTES]; /* as it went up to Windows */
    uint8_t  PendingRaw[FNREMAP_GUARD_REPORT_BYTES]; /* the answer waiting for confirmation */
    FNREMAP_GUARD_STATS Stats;
} FNREMAP_GUARD;

void FnRemapGuardInit(FNREMAP_GUARD* Guard);

/* Length of the keyboard report (with its ID byte), or 0 when the layout is unusable for the guard. */
size_t FnRemapKeyboardReportBytes(const FNREMAP_LAYOUT* Layout);

/*
 * Every report from the interrupt pipe goes through here instead of FnRemapApply. Rewrites the report in
 * place (exactly like FnRemapApply) and, for the keyboard report, remembers it. Returns the delay in ms
 * before the next poll should run, or 0 when no poll is needed.
 */
uint32_t FnRemapGuardOnReport(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode,
                              uint8_t* Report, size_t Length);

/* 1 if a poll should run now (globe held, mapping active, keyboard trusted or not yet known). */
int FnRemapGuardWantsPoll(const FNREMAP_GUARD* Guard, FNREMAP_MODE Mode);

/* Marks a poll as started. Call under the same lock as FnRemapGuardOnReport. */
void FnRemapGuardBeginPoll(FNREMAP_GUARD* Guard);

/*
 * Result of a poll (Ok = 0 if GET_REPORT failed). Returns the length of a report to send up, written to
 * Out (rewritten for Mode), or 0 when nothing needs to be sent (see the rules above: trusted keyboard,
 * releases only, the same answer twice). Then returns, through NextPollMs, the delay before the next
 * poll (0 = stop polling).
 */
size_t FnRemapGuardOnPoll(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, int Ok,
                          const uint8_t* Polled, size_t PolledLength, uint8_t* Out, size_t OutSize,
                          uint32_t* NextPollMs);

/*
 * All-keys-up keyboard report (report ID, then zeros), written to Out. Force = 1 (stop, removal) sends it
 * whenever any keyboard report was sent since start; Force = 0 (reader failure) only when the last one
 * had something held. Returns its length, or 0 when nothing needs to be sent.
 */
size_t FnRemapGuardKeysUp(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, int Force, uint8_t* Out,
                          size_t OutSize);

/* FnMapping changed: the last keyboard report rewritten for the new mode, if that differs from what was
   sent. Returns its length (written to Out) or 0. */
size_t FnRemapGuardRemap(FNREMAP_GUARD* Guard, const FNREMAP_LAYOUT* Layout, FNREMAP_MODE Mode, uint8_t* Out,
                         size_t OutSize);

/*
 * Opt-in report trace for live troubleshooting (registry DWORD DiagTrace=1 under Parameters; the
 * installer's -Diagnostics switch sets it and prints the result). Per event it keeps ONLY: the time,
 * where the report came from, its report ID, its length, the Fn bit as it arrived and the Fn bit as it
 * went up to Windows. Never key codes, modifiers or any other bit of the report.
 */
#define FNREMAP_TRACE_ENTRIES 48

typedef enum FNREMAP_TRACE_SOURCE {
    FnRemapTraceInterrupt = 0, /* report from the keyboard's interrupt pipe */
    FnRemapTracePoll = 1,      /* GET_REPORT answer of the guard (FnOut: what was sent up, if anything) */
    FnRemapTracePollFailed = 2,
    FnRemapTraceKeysUp = 3,    /* all-keys-up report (stop, removal, reader failure) */
    FnRemapTraceRemap = 4      /* resend after FnMapping changed */
} FNREMAP_TRACE_SOURCE;

#define FNREMAP_TRACE_NONE 2   /* Fn state for "not the Fn report" or "nothing sent" */

typedef struct FNREMAP_TRACE_ENTRY {
    uint32_t Ms;
    uint8_t  Source;
    uint8_t  ReportId;
    uint16_t Length;
    uint8_t  FnIn;   /* 0, 1 or FNREMAP_TRACE_NONE */
    uint8_t  FnOut;  /* 0, 1 or FNREMAP_TRACE_NONE */
    uint8_t  Mode;   /* FNREMAP_MODE in force */
} FNREMAP_TRACE_ENTRY;

typedef struct FNREMAP_TRACE {
    uint32_t Total;  /* events since start (the ring keeps the last FNREMAP_TRACE_ENTRIES) */
    FNREMAP_TRACE_ENTRY Entry[FNREMAP_TRACE_ENTRIES];
} FNREMAP_TRACE;

/* Fn bit of a report: 0 or 1, or FNREMAP_TRACE_NONE when it is not (a whole) Fn report. */
int FnRemapTraceFn(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length);
/* Report ID byte of a report (0 when the device uses no IDs or the report is empty). */
uint8_t FnRemapTraceReportId(const FNREMAP_LAYOUT* Layout, const uint8_t* Report, size_t Length);
void FnRemapTraceAdd(FNREMAP_TRACE* Trace, uint32_t Ms, FNREMAP_TRACE_SOURCE Source, uint8_t ReportId, size_t Length,
                     int FnIn, int FnOut, FNREMAP_MODE Mode);
/* "events=N; <ms> <source> id=<id> len=<n> fn=<in>><out> <mode>; ..." oldest first, NUL-terminated.
   Returns the length written (0 if Size is 0). */
size_t FnRemapTraceFormat(const FNREMAP_TRACE* Trace, char* Buffer, size_t Size);

#ifdef __cplusplus
}
#endif

#endif /* ORCHARD_FNREMAP_H */
