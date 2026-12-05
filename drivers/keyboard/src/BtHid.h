/*
 * BtHid: the hardware-independent part of the driver's Bluetooth path (driver 1.5.0.0).
 *
 * Over Bluetooth the driver does not talk to the keyboard itself. It sits on the keyboard's own HID
 * collection (HID\{00001124-...}_VID&0001004C_PID&0320&Col01, made by Windows' HidBth and HIDClass) in
 * place of kbdhid, reads that collection's reports, rewrites the Fn/globe bit with FnRemap.c and hands
 * them to a HIDClass of its own (mshidumdf), on which Windows' kbdhid then runs as usual:
 *
 *   kbdclass / kbdhid -> HIDClass + mshidumdf -> WUDFRd + OrchardKeyboard.dll (Bluetooth mode)
 *     -> HIDClass collection PDO (Col01) -> HIDClass + HidBth -> BthEnum
 *
 * So it needs a report descriptor for the keyboard collection alone. This file gets it from the
 * keyboard's Bluetooth SDP record (HIDDescriptorList, attribute 0x0206), the same bytes HidBth uses and
 * Windows caches under BTHPORT\Parameters\Devices\<address>\CachedServices, cuts out the keyboard's
 * top-level collection, and appends one small vendor collection. That second collection is there so
 * HIDClass names the new keyboard ...&Col01&Col01 rather than reusing the parent's own hardware ID,
 * which the driver's INF matches: without it the driver could be offered to its own child.
 *
 * Plain C99 with no Windows headers, so tests/BtHidTests.c builds and runs it without hardware.
 * Copyright (c) Orchard contributors. MIT licence.
 */
#ifndef ORCHARD_BTHID_H
#define ORCHARD_BTHID_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef enum ORCHARD_TRANSPORT {
    OrchardTransportUnknown = 0,
    OrchardTransportUsb = 1,       /* USB\VID_05AC&PID_032x&MI_01: the 1.4.0.0 path, unchanged */
    OrchardTransportBluetooth = 2  /* HID\{00001124-...}_VID&0001004C_PID&032x&Col01 */
} ORCHARD_TRANSPORT;

/*
 * Which path a device takes, from its first hardware ID (ASCII, case-insensitive). Bluetooth only for
 * the keyboard collection itself, ending in exactly one "&Col01": the driver's own child
 * (...&Col01&Col01) and anything else give Unknown, and the driver then refuses to start.
 */
ORCHARD_TRANSPORT BtHidTransportFromHardwareId(const char* HardwareId);

/*
 * The Bluetooth address (12 hex digits, written lower-case and NUL-terminated to Address[13]) from the
 * instance ID of the Bluetooth HID device, e.g.
 * BTHENUM\{00001124-...}_VID&0001004C_PID&0320\7&1B605E42&0&3809FB3B9161_C00000000. Returns 1 on success.
 */
int BtHidAddressFromInstanceId(const char* InstanceId, char Address[13]);

/*
 * Finds the report descriptor in one SDP service record (a data element sequence of attribute ID and
 * value pairs). Returns its length and sets *Descriptor to it (inside Record), or 0 when the record has
 * no HIDDescriptorList or is malformed. *Country gets HIDCountryCode (attribute 0x0203) when present,
 * else 0; *BcdHid gets HIDParserVersion (0x0201) when present, else 0x0111.
 */
size_t BtHidSdpFindDescriptor(const uint8_t* Record, size_t Length, const uint8_t** Descriptor, uint8_t* Country,
                              uint16_t* BcdHid);

/* Longest descriptor BtHidBuildDescriptor writes. */
#define BTHID_MAX_DESCRIPTOR 4096

/*
 * Builds the descriptor the driver reports: the keyboard top-level collection (Usage Page 1, Usage 6)
 * of the device descriptor, self-contained (global items in force where it starts are repeated in
 * front of it), then the vendor collection described above with a report ID the keyboard does not
 * use. Returns the length written, or 0 when there is no keyboard collection, the descriptor uses
 * Push/Pop or long items, is malformed, or does not fit.
 */
size_t BtHidBuildDescriptor(const uint8_t* Descriptor, size_t Length, uint8_t* Out, size_t OutSize);

/* Report ID of the appended vendor collection in a descriptor BtHidBuildDescriptor made (0 if none).
   Its feature report is answered by the driver itself and never reaches the keyboard. */
uint8_t BtHidGuardReportId(const uint8_t* Built, size_t Length);

/* The A3203 (PID 0x0320) keyboard collection, from its SDP record: used only when the cached record
   cannot be read. */
extern const uint8_t BtHidBuiltinA3203[];
extern const size_t BtHidBuiltinA3203Length;

#ifdef __cplusplus
}
#endif

#endif /* ORCHARD_BTHID_H */
