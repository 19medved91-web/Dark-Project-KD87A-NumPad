#include "rgb_storage.h"
#include "crc32.h"
#include "external_layout.h"
#include "nor_task.h"
#include "rgb_engine.h"
#include "sram_layout.h"

enum {
    PAGE_BYTES = 1024,
    PROFILE_A = 0x37C00,
    PROFILE_BANK_BYTES = 3 * PAGE_BYTES,
    SELECT_A = 0x3C400,
    SELECT_B = SELECT_A + PAGE_BYTES,
    RECORD_HEADER_BYTES = 32,
    BODY_OFFSET = 8,
    WRITE_BYTES = 32,
    SECTOR_BYTES = 4096,
    INITIAL_EPOCH = 1,
    SELECT_VALID = 0x100,
    SELECT_ENABLED = 0x10,
    SELECT_WINDOWS = 0x20,
    MASTER_VALID = 0x8000,
    MASTER_BITS = 0xFE00,
};

#define PROFILE_MAGIC UINT32_C(0x3152474D)
#define SELECTION_MAGIC UINT32_C(0x3153474D)
#define PROFILE_CONTROLS UINT32_C(0x80000000)
#define PROFILE_CONTROL_MASK UINT32_C(0x001FFFFF)
#define PROFILE_CONTROL_FIELDS (PROFILE_CONTROL_MASK << 9)
typedef struct {
    uint32_t revision;
    uint32_t epoch;
    uint32_t selection_serial;
    uint32_t selection_value;
    uint32_t index;
    uint32_t crc;
} RecordBody;

typedef enum {
    STAGE_IDLE,
    STAGE_NOOP,
    STAGE_ERASE,
    STAGE_DATA,
    STAGE_BODY,
    STAGE_MARKER,
    STAGE_POLICY,
} WriteStage;

typedef struct {
    uint32_t profiles[BETA_RGB_PROFILE_COUNT];
    uint32_t legacy_epoch;
    uint32_t epoch;
    uint32_t selection_serial;
    uint32_t selection_value;
    uint32_t destination;
    const uint8_t *data;
    uint32_t crc;
    RecordBody record;
    uint16_t offset;
    WriteStage stage;
} Storage;

/* Explicitly initialized by startup. Owned only by USER firmware. */
#define storage (*(Storage *)(uintptr_t)BETA_RGB_STORAGE_ADDRESS)

_Static_assert(BETA_RGB_STORAGE_ADDRESS % _Alignof(Storage) == 0 &&
               BETA_RGB_STORAGE_ADDRESS + sizeof(Storage) <= BETA_RGB_FRAME_ADDRESS,
               "RGB storage is misaligned or overlaps the frame");
_Static_assert(sizeof(RecordBody) + BODY_OFFSET == RECORD_HEADER_BYTES, "RGB record alignment");
_Static_assert(RECORD_HEADER_BYTES + BETA_RGB_PROFILE_BYTES <= PROFILE_BANK_BYTES,
               "RGB record does not fit its bank");
_Static_assert(PROFILE_A + 2 * BETA_RGB_PROFILE_COUNT * PROFILE_BANK_BYTES == SELECT_A,
               "RGB profiles and selection overlap");
_Static_assert(RECORD_HEADER_BYTES == WRITE_BYTES && sizeof(RecordBody) == 24 &&
               BETA_RGB_PROFILE_BYTES % WRITE_BYTES == 0, "Unaligned NOR payload");
_Static_assert(BETA_SETTINGS_FIRST + 6u * SECTOR_BYTES == BETA_SETTINGS_JOURNAL_FIRST &&
               RECORD_HEADER_BYTES + BETA_RGB_PROFILE_BYTES <= SECTOR_BYTES, "Profile NOR overlap");

static uint32_t begin_crc(const RecordBody *record)
{
    return beta_crc32_update(UINT32_MAX, (const uint8_t *)record, sizeof(RecordBody) - sizeof(uint32_t));
}

static bool valid_selection(uint32_t serial, uint32_t value)
{
    if (serial == 0) {
        return value == 0;
    }
    if ((value & PROFILE_CONTROLS) != 0) {
        if ((value & ~(PROFILE_CONTROLS | PROFILE_CONTROL_FIELDS | SELECT_ENABLED | SELECT_WINDOWS | 3u)) != SELECT_VALID ||
            (value & 3u) >= BETA_RGB_PROFILE_COUNT) return false;
        const uint32_t controls = (value >> 9) & PROFILE_CONTROL_MASK;
        for (unsigned profile = 0; profile < BETA_RGB_PROFILE_COUNT; ++profile) {
            const unsigned entry = (controls >> (7u * profile)) & 127u;
            if ((entry & 7u) > 5 || ((entry >> 3) & 7u) < 1 || ((entry >> 3) & 7u) > 6) return false;
        }
        return ((value & SELECT_ENABLED) != 0) == ((controls & (64u << (7u * (value & 3u)))) != 0);
    }
    if ((value & ~(SELECT_ENABLED | SELECT_WINDOWS | MASTER_BITS | 3u)) != SELECT_VALID ||
        (value & 3u) >= BETA_RGB_PROFILE_COUNT) return false;
    if ((value & MASTER_VALID) == 0) return (value & MASTER_BITS) == 0;
    const unsigned brightness = (value >> 9) & 7u, speed = (value >> 12) & 7u;
    return brightness <= 5 && speed >= 1 && speed <= 6;
}

static uint32_t profile_controls(uint32_t value)
{
    if ((value & PROFILE_CONTROLS) != 0) return (value >> 9) & PROFILE_CONTROL_MASK;
    const unsigned brightness = (value & MASTER_VALID) != 0 ? (value >> 9) & 7u : 5u;
    const unsigned speed = (value & MASTER_VALID) != 0 ? (value >> 12) & 7u : 4u;
    const uint32_t entry = brightness | (speed << 3) | ((value & SELECT_ENABLED) != 0 ? 64u : 0u);
    return entry | (entry << 7) | (entry << 14);
}

static uint32_t profile_selection(unsigned index, uint32_t controls, bool windows)
{
    return PROFILE_CONTROLS | SELECT_VALID | index | (controls << 9) |
           ((controls & (64u << (7u * index))) != 0 ? SELECT_ENABLED : 0u) |
           (windows ? SELECT_WINDOWS : 0u);
}

static uint32_t bank(unsigned index, unsigned side)
{
    return PROFILE_A + (index * 2 + side) * PROFILE_BANK_BYTES;
}

static const RecordBody *body_at(uint32_t address)
{
    return (const RecordBody *)(uintptr_t)(address + BODY_OFFSET);
}

static const uint8_t *data_at(uint32_t address)
{
    return (const uint8_t *)(uintptr_t)(address + RECORD_HEADER_BYTES);
}

static bool marked(uint32_t address, uint32_t magic)
{
    const volatile uint32_t *marker = (const volatile uint32_t *)(uintptr_t)address;
    return marker[0] == magic && marker[1] == ~magic;
}

static const RecordBody *read_selection(uint32_t address)
{
    if (!marked(address, SELECTION_MAGIC)) {
        return 0;
    }
    const RecordBody *record = body_at(address);
    if (record->epoch == 0 || record->revision != 0 || record->index != 0 ||
        !valid_selection(record->selection_serial, record->selection_value) ||
        record->crc != ~begin_crc(record)) {
        return 0;
    }
    return record;
}

static uint32_t latest_selection(uint32_t page, uint32_t latest)
{
    for (uint32_t address = page; address < page + PAGE_BYTES; address += RECORD_HEADER_BYTES) {
        const RecordBody *record = read_selection(address);
        if (record == 0) {
            continue;
        }
        const RecordBody *previous = latest != 0 ? body_at(latest) : 0;
        if (previous == 0 || record->epoch > previous->epoch ||
            (record->epoch == previous->epoch && record->selection_serial > previous->selection_serial)) {
            latest = address;
        }
    }
    return latest;
}

static const RecordBody *read_profile(uint32_t address, unsigned index)
{
    if (!marked(address, PROFILE_MAGIC)) {
        return 0;
    }
    const RecordBody *record = body_at(address);
    if (record->epoch != storage.epoch || record->revision == 0 || record->index != index ||
        !valid_selection(record->selection_serial, record->selection_value) ||
        record->crc != ~beta_crc32_update(begin_crc(record), data_at(address), BETA_RGB_PROFILE_BYTES)) {
        return 0;
    }
    return record;
}

static void recover_selection(const RecordBody *record)
{
    if (record->selection_serial > storage.selection_serial) {
        storage.selection_serial = record->selection_serial;
        storage.selection_value = record->selection_value;
    }
}

static uint32_t nor_bank(unsigned index, unsigned copy)
{
    return BETA_SETTINGS_FIRST + (index * 2u + copy) * SECTOR_BYTES;
}

void beta_rgb_storage_init(void)
{
    storage.stage = STAGE_IDLE;
    storage.epoch = INITIAL_EPOCH;
    storage.selection_serial = 0;
    storage.selection_value = 0;
    const uint32_t legacy = latest_selection(SELECT_B, latest_selection(SELECT_A, 0));
    if (legacy != 0) {
        const RecordBody *record = body_at(legacy);
        storage.epoch = record->epoch;
        recover_selection(record);
    }
    storage.legacy_epoch = storage.epoch;
    uint32_t address, sequence, policy[3];
    if (beta_external_settings_ready() &&
        beta_settings_journal_latest(beta_external_journal(), BETA_SETTINGS_RGB_POLICY, &sequence, &address) &&
        beta_external_boot_read(address, (uint8_t *)policy, sizeof(policy)) &&
        policy[0] >= storage.legacy_epoch && valid_selection(policy[1], policy[2])) {
        storage.epoch = policy[0];
        storage.selection_serial = policy[1];
        storage.selection_value = policy[2];
    }
    for (unsigned index = 0; index < BETA_RGB_PROFILE_COUNT; ++index) storage.profiles[index] = 0;
}

typedef struct { uint32_t magic, complement; RecordBody body; } NorRecord;
_Static_assert(sizeof(NorRecord) == RECORD_HEADER_BYTES, "Wrong NOR record header");

static bool nor_header(uint32_t address, unsigned index, NorRecord *record)
{
    return beta_external_boot_read(address, (uint8_t *)record, sizeof(*record)) &&
           record->magic == PROFILE_MAGIC && record->complement == ~PROFILE_MAGIC &&
           record->body.epoch == storage.epoch && record->body.index == index &&
           record->body.revision != 0 &&
           valid_selection(record->body.selection_serial, record->body.selection_value);
}

bool beta_rgb_storage_profile(unsigned index, const uint8_t **data, uint32_t *revision)
{
    if (index >= BETA_RGB_PROFILE_COUNT) return false;
    if (beta_external_settings_ready()) {
        NorRecord headers[2];
        const bool a = nor_header(nor_bank(index, 0), index, &headers[0]);
        const bool b = nor_header(nor_bank(index, 1), index, &headers[1]);
        const unsigned best = b && (!a || headers[1].body.revision > headers[0].body.revision);
        const bool valid[2] = {a, b};
        for (unsigned attempt = 0; attempt < 2; ++attempt) {
            const unsigned copy = best ^ attempt;
            if (!valid[copy]) continue;
            const uint32_t address = nor_bank(index, copy);
            const RecordBody *record = &headers[copy].body;
            uint8_t *const scratch = beta_rgb_staging();
            if (!beta_external_boot_read(address + RECORD_HEADER_BYTES, scratch, BETA_RGB_PROFILE_BYTES) ||
                record->crc != ~beta_crc32_update(begin_crc(record), scratch, BETA_RGB_PROFILE_BYTES)) continue;
            storage.profiles[index] = address;
            recover_selection(record);
            *data = scratch;
            *revision = record->revision;
            return true;
        }
    }
    if (storage.epoch != storage.legacy_epoch) return false;
    const uint32_t first = bank(index, 0), second = bank(index, 1);
    const RecordBody *a = read_profile(first, index), *b = read_profile(second, index);
    if (a != 0) recover_selection(a);
    if (b != 0) recover_selection(b);
    const bool use_first = a != 0 && (b == 0 || a->revision >= b->revision);
    const RecordBody *record = use_first ? a : b;
    if (record == 0) return false;
    const uint32_t address = use_first ? first : second;
    storage.profiles[index] = address;
    *data = data_at(address);
    *revision = record->revision;
    return true;
}

bool beta_rgb_storage_selection(unsigned *index, bool *enabled)
{
    const uint32_t value = storage.selection_value;
    if (index != 0) *index = value & 3u;
    if (enabled != 0) *enabled = (value & SELECT_ENABLED) != 0;
    return (value & SELECT_VALID) != 0;
}

bool beta_rgb_storage_busy(void)
{
    return storage.stage != STAGE_IDLE;
}

bool beta_rgb_storage_windows(void)
{
    return (storage.selection_value & SELECT_WINDOWS) != 0;
}

uint32_t beta_rgb_storage_profile_controls(void) { return profile_controls(storage.selection_value); }

bool beta_rgb_storage_submit_profile(unsigned index, const uint8_t *data, uint32_t revision,
                                     bool select, bool enabled)
{
    if (!beta_external_settings_ready() || beta_rgb_storage_busy() ||
        index >= BETA_RGB_PROFILE_COUNT || data == 0 || revision == 0 ||
        beta_rgb_revision(index) != revision - 1u) return false;
    uint32_t serial = storage.selection_serial, value = storage.selection_value;
    uint32_t controls = profile_controls(value);
    if (select) {
        const uint32_t bit = 64u << (7u * index);
        controls = enabled ? controls | bit : controls & ~bit;
    }
    uint32_t next = select ? profile_selection(index, controls, (value & SELECT_WINDOWS) != 0) : value;
    next &= ~SELECT_WINDOWS;
    if (value != next) {
        if (serial == UINT32_MAX) return false;
        ++serial;
        value = next;
    }
    const uint32_t first = nor_bank(index, 0);
    storage.destination = storage.profiles[index] == first ? nor_bank(index, 1) : first;
    storage.data = data;
    storage.record = (RecordBody){revision, storage.epoch, serial, value, index, 0};
    storage.crc = begin_crc(&storage.record);
    storage.offset = 0;
    storage.stage = STAGE_ERASE;
    return true;
}

static bool start_policy(uint32_t epoch, uint32_t serial, uint32_t value)
{
    uint32_t sequence = 0, address;
    BetaSettingsJournal *journal = beta_external_journal();
    (void)beta_settings_journal_latest(journal, BETA_SETTINGS_RGB_POLICY, &sequence, &address);
    if (sequence == UINT32_MAX) return false;
    storage.record.epoch = epoch;
    storage.record.selection_serial = serial;
    storage.record.selection_value = value;
    if (beta_settings_journal_submit(journal, BETA_SETTINGS_RGB_POLICY, sequence + 1u,
                                     (const uint8_t *)&storage.record.epoch) != BETA_SETTINGS_PENDING) return false;
    storage.stage = STAGE_POLICY;
    return true;
}

bool beta_rgb_storage_submit_profiles(unsigned selected, uint32_t controls, bool windows)
{
    if (selected >= BETA_RGB_PROFILE_COUNT || (controls & ~PROFILE_CONTROL_MASK) != 0 ||
        !beta_external_settings_ready() || beta_rgb_storage_busy()) return false;
    const uint32_t value = profile_selection(selected, controls, windows);
    if (!valid_selection(1, value)) return false;
    if (value == storage.selection_value) {
        storage.stage = STAGE_NOOP;
        return true;
    }
    return storage.selection_serial != UINT32_MAX &&
           start_policy(storage.epoch, storage.selection_serial + 1u, value);
}

bool beta_rgb_storage_submit_factory(void)
{
    return beta_external_settings_ready() && !beta_rgb_storage_busy() && storage.epoch != UINT32_MAX &&
           start_policy(storage.epoch + 1u, 0, 0);
}

static beta_rgb_storage_result finish(bool ok)
{
    storage.stage = STAGE_IDLE;
    storage.data = 0;
    return ok ? BETA_RGB_STORAGE_OK : BETA_RGB_STORAGE_ERROR;
}

static void publish_policy(void)
{
    storage.selection_serial = storage.record.selection_serial;
    storage.selection_value = storage.record.selection_value;
}

beta_rgb_storage_result beta_rgb_storage_step(void)
{
    BetaNorResult result;
    switch (storage.stage) {
    case STAGE_IDLE:
        return BETA_RGB_STORAGE_IDLE;
    case STAGE_NOOP:
        return finish(true);
    case STAGE_ERASE:
        result = beta_nor_task_erase(storage.destination);
        if (result == BETA_NOR_OK) storage.stage = STAGE_DATA;
        break;
    case STAGE_DATA: {
        const uint8_t *src = storage.data + storage.offset;
        result = beta_nor_task_program(storage.destination + RECORD_HEADER_BYTES + storage.offset, src, WRITE_BYTES);
        if (result == BETA_NOR_OK) {
            storage.crc = beta_crc32_update(storage.crc, src, WRITE_BYTES);
            storage.offset += WRITE_BYTES;
            if (storage.offset == BETA_RGB_PROFILE_BYTES) {
                storage.record.crc = ~storage.crc;
                storage.stage = STAGE_BODY;
            }
        }
        break;
    }
    case STAGE_BODY:
        result = beta_nor_task_program(storage.destination + BODY_OFFSET,
                                      (const uint8_t *)&storage.record, sizeof(storage.record));
        if (result == BETA_NOR_OK) storage.stage = STAGE_MARKER;
        break;
    case STAGE_MARKER: {
        const uint32_t marker[2] = {PROFILE_MAGIC, ~PROFILE_MAGIC};
        result = beta_nor_task_program(storage.destination, (const uint8_t *)marker, sizeof(marker));
        if (result == BETA_NOR_OK) {
            storage.profiles[storage.record.index] = storage.destination;
            publish_policy();
            return finish(true);
        }
        break;
    }
    case STAGE_POLICY: {
        const BetaSettingsJournalResult status = beta_settings_journal_step(beta_external_journal());
        if (status == BETA_SETTINGS_PENDING || status == BETA_SETTINGS_BUSY) return BETA_RGB_STORAGE_PENDING;
        if (status != BETA_SETTINGS_OK) return finish(false);
        if (storage.epoch != storage.record.epoch) {
            storage.epoch = storage.record.epoch;
            for (unsigned i = 0; i < BETA_RGB_PROFILE_COUNT; ++i) storage.profiles[i] = 0;
        }
        publish_policy();
        return finish(true);
    }
    default:
        return finish(false);
    }
    return result == BETA_NOR_OK || result == BETA_NOR_BUSY ? BETA_RGB_STORAGE_PENDING : finish(false);
}
