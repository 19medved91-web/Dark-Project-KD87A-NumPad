#ifndef BETA_SETTINGS_JOURNAL_H
#define BETA_SETTINGS_JOURNAL_H

#include <stdbool.h>
#include <stdint.h>
#include "sram_layout.h"

#define BETA_SETTINGS_JOURNAL_FIRST UINT32_C(0xFF3000)
#define BETA_SETTINGS_JOURNAL_SECOND UINT32_C(0xFF4000)
#define BETA_SETTINGS_JOURNAL_MAGIC UINT32_C(0x314A534D) /* MSJ1 */
#define BETA_SETTINGS_JOURNAL_ADDRESS BETA_KEYMAP_JOURNAL_ADDRESS
#define BETA_SETTINGS_JOURNAL_CAPACITY (BETA_KEYMAP_JOURNAL_END - BETA_KEYMAP_JOURNAL_ADDRESS)
#define BETA_SETTINGS_FN_BYTES 184u
#define BETA_SETTINGS_RGB_POLICY_BYTES 12u
#define BETA_SETTINGS_KEYMAP_BYTES 96u

typedef enum {
    BETA_SETTINGS_FN,
    BETA_SETTINGS_RGB_POLICY,
    BETA_SETTINGS_KEYMAP,
    BETA_SETTINGS_KIND_COUNT,
} BetaSettingsRecordKind;

typedef enum {
    BETA_SETTINGS_IDLE,
    BETA_SETTINGS_PENDING,
    BETA_SETTINGS_OK,
    BETA_SETTINGS_BUSY,
    BETA_SETTINGS_IO,
    BETA_SETTINGS_FOREIGN,
    BETA_SETTINGS_CONFLICT,
} BetaSettingsJournalResult;

typedef struct {
    uint32_t address, sequence, crc;
} BetaSettingsRecord;

typedef struct {
    BetaSettingsRecord latest[BETA_SETTINGS_KIND_COUNT];
    uint32_t generation[2];
    uint32_t sequence, crc;
    const uint8_t *payload;
    union {
        uint32_t pending_sequence;
        uint32_t scan_crc;
    } request;
    uint16_t scan_offset;
    uint8_t phase, active, target, slot, offset;
    uint8_t sector_state[2], next_slot[2];
    uint8_t kind, pending_kind, copy_kind;
    bool ready, rotation;
    uint8_t buffer[32];
} BetaSettingsJournal;

/* Start a read-only scan. The caller serializes all NOR users. */
void beta_settings_journal_begin(BetaSettingsJournal *journal);
/* Both sectors have just been verified erased by the partition scan. */
void beta_settings_journal_begin_blank(BetaSettingsJournal *journal);
BetaSettingsJournalResult beta_settings_journal_step(BetaSettingsJournal *journal);
bool beta_settings_journal_latest(const BetaSettingsJournal *journal,
                                  BetaSettingsRecordKind kind, uint32_t *sequence,
                                  uint32_t *payload_address);

/* The payload remains immutable and readable until step returns a terminal result. */
BetaSettingsJournalResult beta_settings_journal_submit(BetaSettingsJournal *journal,
    BetaSettingsRecordKind kind, uint32_t sequence, const uint8_t *payload);

#endif
