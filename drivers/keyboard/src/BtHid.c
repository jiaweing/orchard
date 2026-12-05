/*
 * BtHid: Bluetooth helpers of the Orchard keyboard driver (see BtHid.h). Plain C99.
 * Written from the Bluetooth Core specification (SDP data elements), the Bluetooth HID profile
 * (attributes 0x0201, 0x0203, 0x0206) and the USB HID 1.11 specification (report descriptor items).
 * Copyright (c) Orchard contributors. MIT licence.
 */
#include "BtHid.h"

#include <string.h>

/* ------------------------------------------------------------------------------------------------ */
/* Hardware and instance IDs                                                                        */
/* ------------------------------------------------------------------------------------------------ */

static char Upper(char c) { return (c >= 'a' && c <= 'z') ? (char)(c - 'a' + 'A') : c; }

static int StartsWithI(const char* s, const char* prefix)
{
    for (; *prefix; s++, prefix++) {
        if (*s == 0 || Upper(*s) != Upper(*prefix)) {
            return 0;
        }
    }
    return 1;
}

static size_t CountI(const char* s, const char* what)
{
    size_t n = 0;
    for (; *s; s++) {
        if (StartsWithI(s, what)) {
            n++;
        }
    }
    return n;
}

ORCHARD_TRANSPORT BtHidTransportFromHardwareId(const char* HardwareId)
{
    size_t length;
    if (HardwareId == NULL) {
        return OrchardTransportUnknown;
    }
    if (StartsWithI(HardwareId, "USB\\")) {
        return OrchardTransportUsb;
    }
    length = strlen(HardwareId);
    if (StartsWithI(HardwareId, "HID\\{00001124-0000-1000-8000-00805F9B34FB}_") && length > 6 &&
        StartsWithI(HardwareId + length - 6, "&COL01") && CountI(HardwareId, "&COL") == 1) {
        return OrchardTransportBluetooth;
    }
    return OrchardTransportUnknown;
}

static int IsHex(char c) { return (c >= '0' && c <= '9') || (Upper(c) >= 'A' && Upper(c) <= 'F'); }

int BtHidAddressFromInstanceId(const char* InstanceId, char Address[13])
{
    const char* last;
    const char* token;
    const char* p;
    int i;

    Address[0] = 0;
    if (InstanceId == NULL) {
        return 0;
    }
    last = strrchr(InstanceId, '\\');
    last = last ? last + 1 : InstanceId;
    token = strrchr(last, '&');
    token = token ? token + 1 : last;
    for (i = 0, p = token; i < 12; i++, p++) {
        if (!IsHex(*p)) {
            return 0;
        }
    }
    if (*p != 0 && *p != '_') {
        return 0;
    }
    for (i = 0; i < 12; i++) {
        char c = token[i];
        Address[i] = (c >= 'A' && c <= 'F') ? (char)(c - 'A' + 'a') : c;
    }
    Address[12] = 0;
    return 1;
}

/* ------------------------------------------------------------------------------------------------ */
/* SDP data elements                                                                                */
/* ------------------------------------------------------------------------------------------------ */

enum { SdpNil = 0, SdpUint = 1, SdpInt = 2, SdpUuid = 3, SdpText = 4, SdpBool = 5, SdpSequence = 6,
       SdpAlternative = 7, SdpUrl = 8 };

typedef struct SDP_ELEMENT {
    uint8_t Type;
    const uint8_t* Data; /* the value (for sequences: the contained elements) */
    size_t Size;
    size_t Total;        /* header + value */
} SDP_ELEMENT;

static int SdpRead(const uint8_t* Buffer, size_t Length, size_t Pos, SDP_ELEMENT* E)
{
    uint8_t header;
    uint8_t index;
    size_t headerBytes = 1;
    size_t size;

    if (Pos >= Length) {
        return 0;
    }
    header = Buffer[Pos];
    E->Type = (uint8_t)(header >> 3);
    index = (uint8_t)(header & 7);
    if (E->Type > SdpUrl) {
        return 0;
    }
    if (E->Type == SdpNil) {
        size = 0;
    } else if (index <= 4) {
        size = (size_t)1 << index;
    } else {
        size_t lengthBytes = (size_t)1 << (index - 5); /* 1, 2 or 4 */
        size_t i;
        if (Pos + 1 + lengthBytes > Length) {
            return 0;
        }
        size = 0;
        for (i = 0; i < lengthBytes; i++) {
            size = (size << 8) | Buffer[Pos + 1 + i];
        }
        headerBytes += lengthBytes;
    }
    if (size > Length || Pos + headerBytes > Length - size) {
        return 0;
    }
    E->Data = Buffer + Pos + headerBytes;
    E->Size = size;
    E->Total = headerBytes + size;
    return 1;
}

static uint32_t SdpUnsigned(const SDP_ELEMENT* E)
{
    uint32_t v = 0;
    size_t i;
    for (i = 0; i < E->Size && i < 4; i++) {
        v = (v << 8) | E->Data[i];
    }
    return v;
}

/* HIDDescriptorList: sequence of sequences (uint8 descriptor type, text/bytes). Type 0x22 = report. */
static size_t SdpDescriptorList(const SDP_ELEMENT* List, const uint8_t** Descriptor)
{
    size_t pos = 0;
    SDP_ELEMENT entry;
    if (List->Type != SdpSequence) {
        return 0;
    }
    while (pos < List->Size && SdpRead(List->Data, List->Size, pos, &entry)) {
        SDP_ELEMENT type;
        SDP_ELEMENT bytes;
        pos += entry.Total;
        if (entry.Type != SdpSequence || !SdpRead(entry.Data, entry.Size, 0, &type) || type.Type != SdpUint ||
            !SdpRead(entry.Data, entry.Size, type.Total, &bytes)) {
            continue;
        }
        if (SdpUnsigned(&type) == 0x22 && (bytes.Type == SdpText || bytes.Type == SdpUrl) && bytes.Size > 0) {
            *Descriptor = bytes.Data;
            return bytes.Size;
        }
    }
    return 0;
}

size_t BtHidSdpFindDescriptor(const uint8_t* Record, size_t Length, const uint8_t** Descriptor, uint8_t* Country,
                              uint16_t* BcdHid)
{
    SDP_ELEMENT record;
    size_t pos = 0;
    size_t found = 0;

    *Descriptor = NULL;
    *Country = 0;
    *BcdHid = 0x0111;
    if (Record == NULL || !SdpRead(Record, Length, 0, &record) || record.Type != SdpSequence) {
        return 0;
    }
    while (pos < record.Size) {
        SDP_ELEMENT id;
        SDP_ELEMENT value;
        uint32_t attribute;
        if (!SdpRead(record.Data, record.Size, pos, &id) || id.Type != SdpUint || id.Size != 2 ||
            !SdpRead(record.Data, record.Size, pos + id.Total, &value)) {
            return 0;
        }
        pos += id.Total + value.Total;
        attribute = SdpUnsigned(&id);
        if (attribute == 0x0201 && value.Type == SdpUint && value.Size == 2) {
            *BcdHid = (uint16_t)SdpUnsigned(&value);
        } else if (attribute == 0x0203 && value.Type == SdpUint && value.Size == 1) {
            *Country = (uint8_t)SdpUnsigned(&value);
        } else if (attribute == 0x0206 && found == 0) {
            found = SdpDescriptorList(&value, Descriptor);
        }
    }
    if (found == 0) {
        *Descriptor = NULL;
    }
    return found;
}

/* ------------------------------------------------------------------------------------------------ */
/* Report descriptor                                                                                */
/* ------------------------------------------------------------------------------------------------ */

#define ITEM_MAIN 0
#define ITEM_GLOBAL 1
#define ITEM_LOCAL 2
#define GLOBAL_TAGS 12

/* The vendor collection appended after the keyboard (feature report only, never any input). */
static const uint8_t kGuardHead[] = { 0x06, 0x00, 0xFF, 0x09, 0xF0, 0xA1, 0x01, 0x85 };
static const uint8_t kGuardTail[] = { 0x09, 0xF0, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x01,
                                      0xB1, 0x02, 0xC0 };

static uint32_t ItemValue(const uint8_t* Data, size_t Size)
{
    uint32_t v = 0;
    size_t i;
    for (i = Size; i > 0; i--) {
        v = (v << 8) | Data[i - 1];
    }
    return v;
}

size_t BtHidBuildDescriptor(const uint8_t* Descriptor, size_t Length, uint8_t* Out, size_t OutSize)
{
    size_t pos = 0;
    int depth = 0;
    uint32_t usagePage = 0;
    uint32_t usage = 0;
    int haveUsage = 0;
    size_t segment = 0;              /* where the current top-level part started */
    size_t globalAt[GLOBAL_TAGS];    /* offset of the last item of each global tag, before `segment` */
    size_t globalSeen[GLOBAL_TAGS];  /* the same, up to the current position */
    int globalHave[GLOBAL_TAGS];
    int globalSeenHave[GLOBAL_TAGS];
    size_t start = 0;
    size_t end = 0;
    int inKeyboard = 0;
    size_t globalSnapshot[GLOBAL_TAGS];
    int globalSnapshotHave[GLOBAL_TAGS];
    size_t n = 0;
    size_t i;
    uint8_t used[256];
    uint8_t guardId = 0;

    if (Descriptor == NULL || Out == NULL || Length == 0) {
        return 0;
    }
    memset(globalHave, 0, sizeof(globalHave));
    memset(globalSeenHave, 0, sizeof(globalSeenHave));
    memset(globalSnapshotHave, 0, sizeof(globalSnapshotHave));
    memset(globalAt, 0, sizeof(globalAt));
    memset(globalSeen, 0, sizeof(globalSeen));
    memset(globalSnapshot, 0, sizeof(globalSnapshot));

    while (pos < Length) {
        uint8_t prefix = Descriptor[pos];
        size_t size = (prefix & 3) == 3 ? 4 : (size_t)(prefix & 3);
        uint8_t type = (uint8_t)((prefix >> 2) & 3);
        uint8_t tag = (uint8_t)(prefix >> 4);
        uint32_t value;

        if (prefix == 0xFE || type == 3 || pos + 1 + size > Length) {
            return 0; /* long or reserved item, or truncated */
        }
        value = ItemValue(Descriptor + pos + 1, size);

        if (type == ITEM_GLOBAL) {
            if (tag >= 10) {
                return 0; /* Push / Pop: not used by Apple keyboards, not supported */
            }
            if (tag == 0) {
                usagePage = value;
            }
            globalSeen[tag] = pos;
            globalSeenHave[tag] = 1;
        } else if (type == ITEM_LOCAL) {
            if (tag == 0) {
                usage = size == 4 ? value : ((usagePage << 16) | value);
                haveUsage = 1;
            }
        } else { /* main */
            if (tag == 0xA) {
                if (depth == 0 && !inKeyboard && end == 0 && value == 1 && haveUsage && usage == 0x00010006u) {
                    inKeyboard = 1;
                    start = segment;
                    memcpy(globalSnapshot, globalAt, sizeof(globalAt));
                    memcpy(globalSnapshotHave, globalHave, sizeof(globalHave));
                }
                depth++;
            } else if (tag == 0xC) {
                if (depth == 0) {
                    return 0;
                }
                depth--;
                if (depth == 0) {
                    if (inKeyboard) {
                        inKeyboard = 0;
                        end = pos + 1;
                    }
                    segment = pos + 1;
                    memcpy(globalAt, globalSeen, sizeof(globalAt));
                    memcpy(globalHave, globalSeenHave, sizeof(globalHave));
                }
            }
            haveUsage = 0;
            usage = 0;
        }
        pos += 1 + size;
    }
    if (depth != 0 || end == 0) {
        return 0;
    }

    /* Globals in force where the keyboard part starts, then the part itself. */
    for (i = 0; i < GLOBAL_TAGS; i++) {
        if (globalSnapshotHave[i]) {
            size_t at = globalSnapshot[i];
            size_t itemSize = 1 + ((Descriptor[at] & 3) == 3 ? 4 : (size_t)(Descriptor[at] & 3));
            if (n + itemSize > OutSize) {
                return 0;
            }
            memcpy(Out + n, Descriptor + at, itemSize);
            n += itemSize;
        }
    }
    if (end - start > OutSize - n) {
        return 0;
    }
    memcpy(Out + n, Descriptor + start, end - start);
    n += end - start;

    /* Report IDs the keyboard part uses; it must use them (the vendor collection needs one). */
    memset(used, 0, sizeof(used));
    for (pos = 0; pos < n;) {
        uint8_t prefix = Out[pos];
        size_t size = (prefix & 3) == 3 ? 4 : (size_t)(prefix & 3);
        if (pos + 1 + size > n) {
            return 0;
        }
        if (prefix == 0x85) {
            used[Out[pos + 1]] = 1;
        }
        pos += 1 + size;
    }
    {
        int any = 0;
        for (i = 1; i < 256; i++) {
            any |= used[i];
        }
        if (!any) {
            return 0;
        }
    }
    for (i = 0xFE; i >= 0xF0; i--) {
        if (!used[i]) {
            guardId = (uint8_t)i;
            break;
        }
    }
    if (guardId == 0 || n + sizeof(kGuardHead) + 1 + sizeof(kGuardTail) > OutSize) {
        return 0;
    }
    memcpy(Out + n, kGuardHead, sizeof(kGuardHead));
    n += sizeof(kGuardHead);
    Out[n++] = guardId;
    memcpy(Out + n, kGuardTail, sizeof(kGuardTail));
    n += sizeof(kGuardTail);
    return n;
}

uint8_t BtHidGuardReportId(const uint8_t* Built, size_t Length)
{
    size_t total = sizeof(kGuardHead) + 1 + sizeof(kGuardTail);
    if (Built == NULL || Length < total) {
        return 0;
    }
    Built += Length - total;
    if (memcmp(Built, kGuardHead, sizeof(kGuardHead)) != 0 ||
        memcmp(Built + sizeof(kGuardHead) + 1, kGuardTail, sizeof(kGuardTail)) != 0) {
        return 0;
    }
    return Built[sizeof(kGuardHead)];
}

/* From the A3203's SDP record (HIDDescriptorList), keyboard collection only: report 1 (modifiers, a
   constant byte, six keys, Fn = page 0xFF01 usage 3 at wire byte 9 mask 0x02, AL 0x19E), the LED output
   report and feature report 0x55. */
const uint8_t BtHidBuiltinA3203[] = {
    0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x05, 0x07, 0x15, 0x00, 0x25, 0x01, 0x19, 0xE0,
    0x29, 0xE7, 0x75, 0x01, 0x95, 0x08, 0x81, 0x02, 0x95, 0x05, 0x75, 0x01, 0x05, 0x08, 0x19, 0x01,
    0x29, 0x05, 0x91, 0x02, 0x95, 0x01, 0x75, 0x03, 0x91, 0x03, 0x95, 0x08, 0x75, 0x01, 0x15, 0x00,
    0x25, 0x01, 0x06, 0x00, 0xFF, 0x09, 0x03, 0x81, 0x03, 0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x25,
    0x65, 0x05, 0x07, 0x19, 0x00, 0x29, 0x65, 0x81, 0x00, 0x95, 0x01, 0x75, 0x01, 0x15, 0x00, 0x25,
    0x01, 0x05, 0x0C, 0x09, 0x00, 0x81, 0x01, 0x95, 0x01, 0x75, 0x01, 0x06, 0x01, 0xFF, 0x09, 0x03,
    0x81, 0x02, 0x05, 0x0C, 0x09, 0x00, 0x95, 0x01, 0x75, 0x01, 0x81, 0x01, 0x0A, 0x9E, 0x01, 0x95,
    0x01, 0x75, 0x01, 0x81, 0x02, 0x95, 0x01, 0x75, 0x04, 0x81, 0x03, 0x06, 0x02, 0xFF, 0x09, 0x55,
    0x85, 0x55, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x40, 0xB1, 0xA2, 0xC0,
};
const size_t BtHidBuiltinA3203Length = sizeof(BtHidBuiltinA3203);
