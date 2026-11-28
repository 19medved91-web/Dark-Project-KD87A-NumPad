#include "settings_journal.h"
#include "crc32.h"
#include "external_layout.h"
#include "nor_task.h"

enum {
    SECTOR_BYTES = 4096,
    SLOT_BYTES = 256,
    SLOTS = SECTOR_BYTES / SLOT_BYTES,
    CHUNK_BYTES = 32,
    OWNER_BYTES = 24,
    ACTIVE_OFFSET = 24,
    MARKER_BYTES = 8,
    RECORD_HEADER_BYTES = 16,
    RECORD_COMMIT_OFFSET = SLOT_BYTES - MARKER_BYTES,
    NO_SECTOR = 2,
};

#define OWNER_MAGIC UINT32_C(0x4F4A534D)  /* MSJO */
#define ACTIVE_MAGIC UINT32_C(0x414A534D) /* MSJA */
#define RECORD_MAGIC UINT32_C(0x3152534D) /* MSR1 */
#define COMMIT_MAGIC UINT32_C(0x4B4F534D) /* MSOK */

enum SectorState {
    SECTOR_FOREIGN,
    SECTOR_BLANK,
    SECTOR_OWNED,
    SECTOR_ACTIVE,
};

enum JournalPhase {
    J_IDLE,
    J_SCAN_HEADER,
    J_SCAN_BLANK,
    J_SCAN_RECORD,
    J_SCAN_EMPTY_SLOT,
    J_SCAN_COMMIT,
    J_SCAN_PAYLOAD,
    J_ERASE_TARGET,
    J_CLAIM,
    J_COPY_READ,
    J_PROGRAM_PAYLOAD,
    J_PROGRAM_HEADER,
    J_PROGRAM_COMMIT,
    J_ACTIVATE,
};

#if UINTPTR_MAX == UINT32_MAX
_Static_assert(sizeof(BetaSettingsJournal) <= BETA_SETTINGS_JOURNAL_CAPACITY, "settings journal SRAM budget");
#endif
_Static_assert(BETA_SETTINGS_JOURNAL_FIRST + SECTOR_BYTES == BETA_SETTINGS_JOURNAL_SECOND,
               "settings journal sectors must be adjacent");
_Static_assert(RECORD_HEADER_BYTES + BETA_SETTINGS_FN_BYTES <= RECORD_COMMIT_OFFSET &&
               RECORD_HEADER_BYTES + BETA_SETTINGS_RGB_POLICY_BYTES <= RECORD_COMMIT_OFFSET &&
               RECORD_HEADER_BYTES + BETA_SETTINGS_KEYMAP_BYTES <= RECORD_COMMIT_OFFSET,
               "settings record exceeds one NOR page");

static unsigned payload_bytes(unsigned kind)
{
    return kind == BETA_SETTINGS_FN ? BETA_SETTINGS_FN_BYTES :
           kind == BETA_SETTINGS_KEYMAP ? BETA_SETTINGS_KEYMAP_BYTES : BETA_SETTINGS_RGB_POLICY_BYTES;
}

static uint32_t get32(const uint8_t *data)
{
    return (uint32_t)data[0] | (uint32_t)data[1] << 8 |
           (uint32_t)data[2] << 16 | (uint32_t)data[3] << 24;
}

static void put32(uint8_t *data, uint32_t value)
{
    for (unsigned byte = 0; byte < 4; ++byte) {
        data[byte] = (uint8_t)value;
        value >>= 8;
    }
}

static bool marker_is(const uint8_t *data, uint32_t magic)
{
    return get32(data) == magic && get32(data + 4) == ~magic;
}

static void make_marker(uint8_t *data, uint32_t magic)
{
    put32(data, magic);
    put32(data + 4, ~magic);
}

static uint32_t sector_address(unsigned sector)
{
    return BETA_SETTINGS_JOURNAL_FIRST + sector * SECTOR_BYTES;
}

static uint32_t slot_address(const BetaSettingsJournal *journal)
{
    return sector_address(journal->target) + journal->slot * SLOT_BYTES;
}

static bool all_ff(const uint8_t *data)
{
    for (unsigned byte = 0; byte < CHUNK_BYTES; ++byte) {
        if (data[byte] != UINT8_MAX) {
            return false;
        }
    }
    return true;
}

static BetaSettingsJournalResult stop(BetaSettingsJournal *journal, BetaSettingsJournalResult result)
{
    journal->phase = J_IDLE;
    journal->payload = 0;
    if (result == BETA_SETTINGS_IO) {
        // A failed transaction may have changed flash. Rescan before more writes.
        journal->ready = false;
    }
    return result;
}

static BetaSettingsJournalResult io_result(BetaSettingsJournal *journal, BetaNorResult result)
{
    return result == BETA_NOR_BUSY ? BETA_SETTINGS_PENDING : stop(journal, BETA_SETTINGS_IO);
}

void beta_settings_journal_begin(BetaSettingsJournal *journal)
{
    *journal = (BetaSettingsJournal){0};
    journal->phase = J_SCAN_HEADER;
    journal->active = NO_SECTOR;
}

void beta_settings_journal_begin_blank(BetaSettingsJournal *journal)
{
    *journal = (BetaSettingsJournal){0};
    journal->active = NO_SECTOR;
    journal->sector_state[0] = journal->sector_state[1] = SECTOR_BLANK;
    journal->next_slot[0] = journal->next_slot[1] = 1;
    journal->ready = true;
}

bool beta_settings_journal_latest(const BetaSettingsJournal *journal,
                                  BetaSettingsRecordKind kind, uint32_t *sequence,
                                  uint32_t *payload_address)
{
    if (!journal->ready || (unsigned)kind >= BETA_SETTINGS_KIND_COUNT ||
        journal->latest[kind].address == 0) {
        return false;
    }
    *sequence = journal->latest[kind].sequence;
    *payload_address = journal->latest[kind].address;
    return true;
}

static BetaSettingsJournalResult scan_complete(BetaSettingsJournal *journal)
{
    journal->ready = true;
    return stop(journal, BETA_SETTINGS_OK);
}

static BetaSettingsJournalResult scanned_sector(BetaSettingsJournal *journal,
                                                 enum SectorState state, uint32_t generation)
{
    journal->sector_state[journal->target] = (uint8_t)state;
    journal->generation[journal->target] = generation;
    journal->next_slot[journal->target] = 1;
    if (journal->target == 0) {
        journal->target = 1;
        journal->phase = J_SCAN_HEADER;
        return BETA_SETTINGS_PENDING;
    }
    const bool active0 = journal->sector_state[0] == SECTOR_ACTIVE;
    const bool active1 = journal->sector_state[1] == SECTOR_ACTIVE;
    if (!active0 && !active1) {
        return scan_complete(journal);
    }
    if (active0 && active1 && journal->generation[0] == journal->generation[1]) {
        return stop(journal, BETA_SETTINGS_IO);
    }
    journal->active = active1 && (!active0 || journal->generation[1] > journal->generation[0]) ? 1 : 0;
    journal->target = journal->active;
    journal->slot = 1;
    journal->phase = J_SCAN_RECORD;
    return BETA_SETTINGS_PENDING;
}

static BetaSettingsJournalResult scanned_slot(BetaSettingsJournal *journal, bool occupied)
{
    if (occupied) {
        journal->next_slot[journal->target] = journal->slot + 1;
    }
    if (++journal->slot == SLOTS) {
        return scan_complete(journal);
    }
    journal->phase = J_SCAN_RECORD;
    return BETA_SETTINGS_PENDING;
}

static unsigned record_chunk(const BetaSettingsJournal *journal)
{
    const unsigned remaining = payload_bytes(journal->kind) - journal->offset;
    return remaining < CHUNK_BYTES ? remaining : CHUNK_BYTES;
}

static void record_prefix(BetaSettingsJournal *journal)
{
    put32(journal->buffer, RECORD_MAGIC);
    put32(journal->buffer + 4, journal->sequence);
    put32(journal->buffer + 8, journal->kind | (payload_bytes(journal->kind) << 8));
}

static void begin_record(BetaSettingsJournal *journal)
{
    while (journal->copy_kind < BETA_SETTINGS_KIND_COUNT &&
           journal->latest[journal->copy_kind].address == 0) {
        ++journal->copy_kind;
    }
    const bool copy = journal->copy_kind < BETA_SETTINGS_KIND_COUNT;
    journal->kind = copy ? journal->copy_kind : journal->pending_kind;
    journal->sequence = copy ? journal->latest[journal->kind].sequence : journal->request.pending_sequence;
    journal->slot = journal->next_slot[journal->target]++;
    journal->offset = 0;
    record_prefix(journal);
    journal->crc = beta_crc32_update(UINT32_MAX, journal->buffer, 12);
    journal->phase = copy ? J_COPY_READ : J_PROGRAM_PAYLOAD;
}

BetaSettingsJournalResult beta_settings_journal_submit(BetaSettingsJournal *journal,
    BetaSettingsRecordKind kind, uint32_t sequence, const uint8_t *payload)
{
    if (journal->phase != J_IDLE) {
        return BETA_SETTINGS_BUSY;
    }
    if (!journal->ready) {
        return BETA_SETTINGS_IO;
    }
    if ((unsigned)kind >= BETA_SETTINGS_KIND_COUNT || !payload ||
        sequence <= journal->latest[kind].sequence) {
        return BETA_SETTINGS_CONFLICT;
    }
    const unsigned active = journal->active;
    journal->rotation = active == NO_SECTOR || journal->next_slot[active] == SLOTS;
    if (journal->rotation) {
        const unsigned target = active == NO_SECTOR ?
            (journal->sector_state[0] == SECTOR_FOREIGN ? 1 : 0) : active ^ 1u;
        if (journal->sector_state[target] == SECTOR_FOREIGN) {
            return BETA_SETTINGS_FOREIGN;
        }
        const uint32_t latest_generation = journal->generation[0] > journal->generation[1] ?
            journal->generation[0] : journal->generation[1];
        if (latest_generation == UINT32_MAX) {
            return BETA_SETTINGS_CONFLICT;
        }
        journal->target = (uint8_t)target;
        journal->generation[target] = latest_generation + 1;
        journal->phase = journal->sector_state[target] == SECTOR_BLANK ? J_CLAIM : J_ERASE_TARGET;
        journal->copy_kind = 0;
    } else {
        journal->target = (uint8_t)active;
        journal->copy_kind = BETA_SETTINGS_KIND_COUNT;
    }
    journal->pending_kind = (uint8_t)kind;
    journal->request.pending_sequence = sequence;
    journal->payload = payload;
    if (!journal->rotation) {
        begin_record(journal);
    }
    return BETA_SETTINGS_PENDING;
}

static BetaSettingsJournalResult publish(BetaSettingsJournal *journal)
{
    if (journal->rotation) {
        uint32_t address = sector_address(journal->target) + SLOT_BYTES + RECORD_HEADER_BYTES;
        for (unsigned kind = 0; kind < BETA_SETTINGS_KIND_COUNT; ++kind) {
            if (journal->latest[kind].address != 0) {
                journal->latest[kind].address = address;
                address += SLOT_BYTES;
            }
        }
        journal->active = journal->target;
        journal->sector_state[journal->target] = SECTOR_ACTIVE;
    }
    journal->latest[journal->pending_kind] = (BetaSettingsRecord){
        slot_address(journal) + RECORD_HEADER_BYTES, journal->request.pending_sequence, ~journal->crc,
    };
    return stop(journal, BETA_SETTINGS_OK);
}

BetaSettingsJournalResult beta_settings_journal_step(BetaSettingsJournal *journal)
{
    uint8_t *const buffer = journal->buffer;
    const uint32_t sector = sector_address(journal->target);
    const uint32_t slot = slot_address(journal);
    BetaNorResult result;
    switch (journal->phase) {
    case J_IDLE:
        return BETA_SETTINGS_IDLE;
    case J_SCAN_HEADER: {
        result = beta_external_read_chunk(sector, buffer, CHUNK_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        const uint32_t generation = get32(buffer + 4);
        if (get32(buffer) == BETA_SETTINGS_JOURNAL_MAGIC && generation != 0 &&
            get32(buffer + 8) == sector && get32(buffer + 12) == ~beta_crc32_update(UINT32_MAX, buffer, 12) &&
            marker_is(buffer + 16, OWNER_MAGIC)) {
            return scanned_sector(journal, marker_is(buffer + ACTIVE_OFFSET, ACTIVE_MAGIC) ?
                                  SECTOR_ACTIVE : SECTOR_OWNED, generation);
        }
        if (!all_ff(buffer)) {
            return scanned_sector(journal, SECTOR_FOREIGN, 0);
        }
        journal->scan_offset = CHUNK_BYTES;
        journal->phase = J_SCAN_BLANK;
        break;
    }
    case J_SCAN_BLANK:
        result = beta_external_read_chunk(sector + journal->scan_offset, buffer, CHUNK_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        if (!all_ff(buffer)) {
            return scanned_sector(journal, SECTOR_FOREIGN, 0);
        }
        journal->scan_offset += CHUNK_BYTES;
        if (journal->scan_offset == SECTOR_BYTES) {
            return scanned_sector(journal, SECTOR_BLANK, 0);
        }
        break;
    case J_SCAN_RECORD: {
        result = beta_external_read_chunk(slot, buffer, CHUNK_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        if (all_ff(buffer)) {
            // Payload is programmed before its header. Check the rest of this slot.
            journal->scan_offset = CHUNK_BYTES;
            journal->phase = J_SCAN_EMPTY_SLOT;
            break;
        }
        const unsigned kind = buffer[8];
        const uint32_t sequence = get32(buffer + 4);
        if (get32(buffer) != RECORD_MAGIC || sequence == 0 || kind >= BETA_SETTINGS_KIND_COUNT ||
            get32(buffer + 8) != (kind | (payload_bytes(kind) << 8))) {
            return scanned_slot(journal, true);
        }
        journal->kind = (uint8_t)kind;
        journal->sequence = sequence;
        journal->request.scan_crc = get32(buffer + 12);
        journal->crc = beta_crc32_update(UINT32_MAX, buffer, 12);
        journal->offset = 0;
        journal->phase = J_SCAN_COMMIT;
        break;
    }
    case J_SCAN_EMPTY_SLOT:
        result = beta_external_read_chunk(slot + journal->scan_offset, buffer, CHUNK_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        if (!all_ff(buffer)) {
            return scanned_slot(journal, true);
        }
        journal->scan_offset += CHUNK_BYTES;
        if (journal->scan_offset == SLOT_BYTES) {
            return scanned_slot(journal, false);
        }
        break;
    case J_SCAN_COMMIT:
        result = beta_external_read_chunk(slot + RECORD_COMMIT_OFFSET, buffer, MARKER_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        if (!marker_is(buffer, COMMIT_MAGIC)) {
            return scanned_slot(journal, true);
        }
        journal->phase = J_SCAN_PAYLOAD;
        break;
    case J_SCAN_PAYLOAD: {
        const unsigned chunk = record_chunk(journal);
        result = beta_external_read_chunk(slot + RECORD_HEADER_BYTES + journal->offset, buffer, chunk);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        journal->crc = beta_crc32_update(journal->crc, buffer, chunk);
        journal->offset += chunk;
        if (journal->offset == payload_bytes(journal->kind)) {
            BetaSettingsRecord *const latest = &journal->latest[journal->kind];
            if (~journal->crc == journal->request.scan_crc && journal->sequence > latest->sequence) {
                *latest = (BetaSettingsRecord){slot + RECORD_HEADER_BYTES, journal->sequence, journal->request.scan_crc};
            }
            return scanned_slot(journal, true);
        }
        break;
    }
    case J_ERASE_TARGET:
        result = beta_nor_task_erase(sector);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        // The NOR task reports OK only after complete 4 KiB FF verification.
        journal->phase = J_CLAIM;
        break;
    case J_CLAIM:
        put32(buffer, BETA_SETTINGS_JOURNAL_MAGIC);
        put32(buffer + 4, journal->generation[journal->target]);
        put32(buffer + 8, sector);
        put32(buffer + 12, ~beta_crc32_update(UINT32_MAX, buffer, 12));
        make_marker(buffer + 16, OWNER_MAGIC);
        result = beta_nor_task_program(sector, buffer, OWNER_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        journal->sector_state[journal->target] = SECTOR_OWNED;
        journal->next_slot[journal->target] = 1;
        begin_record(journal);
        break;
    case J_COPY_READ:
        result = beta_external_read_chunk(journal->latest[journal->kind].address + journal->offset,
                                          buffer, record_chunk(journal));
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        journal->phase = J_PROGRAM_PAYLOAD;
        break;
    case J_PROGRAM_PAYLOAD: {
        const unsigned chunk = record_chunk(journal);
        const bool copy = journal->copy_kind < BETA_SETTINGS_KIND_COUNT;
        const uint8_t *const data = copy ? buffer : journal->payload + journal->offset;
        result = beta_nor_task_program(slot + RECORD_HEADER_BYTES + journal->offset, data, chunk);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        journal->crc = beta_crc32_update(journal->crc, data, chunk);
        journal->offset += chunk;
        if (journal->offset == payload_bytes(journal->kind)) {
            if (copy && ~journal->crc != journal->latest[journal->kind].crc) {
                return stop(journal, BETA_SETTINGS_IO);
            }
            journal->phase = J_PROGRAM_HEADER;
        } else if (copy) {
            journal->phase = J_COPY_READ;
        }
        break;
    }
    case J_PROGRAM_HEADER:
        record_prefix(journal);
        put32(buffer + 12, ~journal->crc);
        result = beta_nor_task_program(slot, buffer, RECORD_HEADER_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        journal->phase = J_PROGRAM_COMMIT;
        break;
    case J_PROGRAM_COMMIT:
        make_marker(buffer, COMMIT_MAGIC);
        result = beta_nor_task_program(slot + RECORD_COMMIT_OFFSET, buffer, MARKER_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        if (journal->copy_kind < BETA_SETTINGS_KIND_COUNT) {
            ++journal->copy_kind;
            begin_record(journal);
        } else if (journal->rotation) {
            journal->phase = J_ACTIVATE;
        } else {
            return publish(journal);
        }
        break;
    case J_ACTIVATE:
        make_marker(buffer, ACTIVE_MAGIC);
        result = beta_nor_task_program(sector + ACTIVE_OFFSET, buffer, MARKER_BYTES);
        if (result != BETA_NOR_OK) {
            return io_result(journal, result);
        }
        return publish(journal);
    default:
        return stop(journal, BETA_SETTINGS_IO);
    }
    return BETA_SETTINGS_PENDING;
}
