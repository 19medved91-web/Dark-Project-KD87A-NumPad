#include "fn_bindings.h"
#include "crc32.h"
#include "external_layout.h"
#include "sram_layout.h"

enum {
    PAGE_BYTES = 1024,
    PAGE_A = 0x3F400,
    PAGE_B = 0x3F800,
    META_OFFSET = 8,
    OBJECT_OFFSET = 16,
    PROGRAM_BYTES = 8,
    RECORD_BYTES = OBJECT_OFFSET + FN_OBJECT_BYTES,
    RECORDS_PER_PAGE = PAGE_BYTES / RECORD_BYTES,
};

#define FN_MAGIC UINT32_C(0x314E464D)
#define ACTIVE_RECORD (*(volatile uint32_t *)0x200027D4u)
#define NEEDS_REWRITE (*(volatile uint8_t *)0x200027D8u)
#define MIGRATED_OBJECT ((uint8_t *)(uintptr_t)BETA_FN_MIGRATION_ADDRESS)
#define FN_RECOVERY_COMMAND_MASK (FN_COMMAND_MASK | UINT32_C(0x27BFF1))

typedef struct {
    const uint8_t *pending;
    uint32_t pending_revision, external_revision;
} FnStorage;

#define storage (*(FnStorage *)(uintptr_t)BETA_FN_STORAGE_STATE_ADDRESS)

static const uint8_t default_object[FN_OBJECT_BYTES] = {
    1, 0, FN_SLOTS, 0, 0x02, 0x00, 0x44, 0x4B
};

_Static_assert(RECORD_BYTES == 200 && RECORDS_PER_PAGE == 5 && RECORD_BYTES % PROGRAM_BYTES == 0 &&
               FN_OBJECT_BYTES % PROGRAM_BYTES == 0, "Fn record layout must fit aligned FMC pairs");
_Static_assert(PAGE_A + PAGE_BYTES == PAGE_B, "Fn record pages must be adjacent");
_Static_assert(PAGE_B + PAGE_BYTES == 0x3FC00, "Fn pages must precede the USER marker page");
_Static_assert(BETA_FN_MIGRATION_ADDRESS + FN_OBJECT_BYTES <= BETA_RGB_STORAGE_ADDRESS,
               "Fn migration buffer overlaps RGB storage");
_Static_assert(BETA_FN_STORAGE_STATE_ADDRESS % _Alignof(FnStorage) == 0 &&
               BETA_FN_STORAGE_STATE_ADDRESS + sizeof(FnStorage) <= BETA_GAME_RUNTIME_ADDRESS,
               "Fn storage state overlaps the RGB engine");

static bool object_valid(const uint8_t *object, uint32_t mask)
{
    for (unsigned i = 0; i < 8; ++i) {
        if (object[i] != default_object[i]) {
            return false;
        }
    }
    uint32_t seen = 0;
    for (unsigned i = 0; i < FN_SLOTS; ++i) {
        const unsigned command = object[8 + i * 2];
        if (object[9 + i * 2] != 0 || command >= 32 || (mask & (UINT32_C(1) << command)) == 0) {
            return false;
        }
        if (command != 0) {
            // Esc, F1, Fn and Delete are fixed slots of KD key map 4B440002.
            const uint32_t bit = UINT32_C(1) << command;
            if (i == 0 || i == 12 || i == 65 || i == 79 || (seen & bit) != 0) {
                return false;
            }
            seen |= bit;
        }
    }
    return true;
}

static uint32_t record_crc(uint32_t revision, const uint8_t *object)
{
    uint32_t crc = UINT32_MAX;
    for (unsigned i = 0; i < 4; ++i) {
        crc = beta_crc32_byte(crc, (uint8_t)revision);
        revision >>= 8;
    }
    return ~beta_crc32_update(crc, object, FN_OBJECT_BYTES);
}

static bool equal_object(const uint8_t *a, const uint8_t *b)
{
    for (unsigned i = 0; i < FN_OBJECT_BYTES; ++i) {
        if (a[i] != b[i]) {
            return false;
        }
    }
    return true;
}

static uint32_t record_revision(uint32_t record)
{
    const volatile uint32_t *header = (const volatile uint32_t *)(uintptr_t)record;
    const uint8_t *object = (const uint8_t *)(uintptr_t)(record + OBJECT_OFFSET);
    if (header[0] != FN_MAGIC || header[1] != ~FN_MAGIC) {
        return 0;
    }
    const uint32_t revision = header[2];
    if (revision == 0 || header[3] != record_crc(revision, object) ||
        !object_valid(object, FN_RECOVERY_COMMAND_MASK)) {
        return 0;
    }
    return revision;
}

static void publish(uint32_t record, bool needs_rewrite)
{
    uint32_t primask;
    __asm volatile("mrs %0, primask\n\tcpsid i\n\tdmb" : "=r"(primask) :: "memory");
    ACTIVE_RECORD = record;
    NEEDS_REWRITE = needs_rewrite;
    __asm volatile("dmb\n\tmsr primask, %0" :: "r"(primask) : "memory");
}

void beta_fn_storage_load(void)
{
    storage = (FnStorage){0};
    uint32_t address, revision;
    if (beta_external_settings_ready() &&
        beta_settings_journal_latest(beta_external_journal(), BETA_SETTINGS_FN, &revision, &address) &&
        beta_external_boot_read(address, MIGRATED_OBJECT, FN_OBJECT_BYTES) &&
        object_valid(MIGRATED_OBJECT, FN_COMMAND_MASK)) {
        storage.external_revision = revision;
        publish(0, false);
        return;
    }
    uint32_t newest_record = 0, newest_revision = 0;
    // Each slot has the old record format. Legacy saves live in slot zero.
    for (uint32_t page = PAGE_A; page <= PAGE_B; page += PAGE_BYTES) {
        for (unsigned slot = 0; slot < RECORDS_PER_PAGE; ++slot) {
            const uint32_t record = page + slot * RECORD_BYTES;
            const uint32_t revision = record_revision(record);
            if (revision > newest_revision) {
                newest_revision = revision;
                newest_record = record;
            }
        }
    }
    if (newest_record == 0) {
        publish(0, false);
        return;
    }
    const uint8_t *stored = (const uint8_t *)(uintptr_t)(newest_record + OBJECT_OFFSET);
    uint8_t *object = MIGRATED_OBJECT;
    for (unsigned i = 0; i < FN_OBJECT_BYTES; ++i) {
        object[i] = stored[i];
    }
    bool changed = false;
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot) {
        uint8_t *command = object + 8 + slot * 2;
        if ((FN_COMMAND_MASK & (UINT32_C(1) << *command)) == 0) {
            *command = 0;
            changed = true;
        }
    }
    publish(newest_record, changed);
}

uint32_t beta_fn_revision(void)
{
    if (storage.external_revision != 0) return storage.external_revision;
    const uint32_t record = ACTIVE_RECORD;
    return record != 0 ? *(const uint32_t *)(uintptr_t)(record + META_OFFSET) : 0;
}

const uint8_t *beta_fn_object(void)
{
    if (storage.external_revision != 0 || NEEDS_REWRITE != 0) {
        return MIGRATED_OBJECT;
    }
    const uint32_t record = ACTIVE_RECORD;
    return record != 0 ? (const uint8_t *)(uintptr_t)(record + OBJECT_OFFSET) : default_object;
}

bool beta_fn_storage_needs_rewrite(void)
{
    return NEEDS_REWRITE != 0;
}

beta_fn_storage_result beta_fn_storage_submit(const uint8_t object[FN_OBJECT_BYTES], uint32_t revision)
{
    if (storage.pending != 0 || object == 0 || revision == 0 || !object_valid(object, FN_COMMAND_MASK)) {
        return BETA_FN_STORAGE_IO;
    }
    const uint32_t current = beta_fn_revision();
    if (revision == current) {
        return !beta_fn_storage_needs_rewrite() && equal_object(object, beta_fn_object()) ?
            BETA_FN_STORAGE_OK : BETA_FN_STORAGE_IO;
    }
    if (!beta_external_settings_ready() || current == UINT32_MAX || revision != current + 1u ||
        beta_settings_journal_submit(beta_external_journal(), BETA_SETTINGS_FN, revision, object) != BETA_SETTINGS_PENDING) {
        return BETA_FN_STORAGE_IO;
    }
    storage.pending = object;
    storage.pending_revision = revision;
    return BETA_FN_STORAGE_PENDING;
}

beta_fn_storage_result beta_fn_storage_submit_reset(void)
{
    if (storage.pending != 0) return BETA_FN_STORAGE_IO;
    if (!beta_fn_storage_needs_rewrite() && equal_object(default_object, beta_fn_object())) {
        return BETA_FN_STORAGE_OK;
    }
    const uint32_t current = beta_fn_revision();
    return current == UINT32_MAX ? BETA_FN_STORAGE_IO :
        beta_fn_storage_submit(default_object, current + 1u);
}

beta_fn_storage_result beta_fn_storage_step(void)
{
    if (storage.pending == 0) return BETA_FN_STORAGE_IO;
    const BetaSettingsJournalResult result = beta_settings_journal_step(beta_external_journal());
    if (result == BETA_SETTINGS_BUSY || result == BETA_SETTINGS_PENDING) return BETA_FN_STORAGE_PENDING;
    const uint8_t *const object = storage.pending;
    storage.pending = 0;
    if (result != BETA_SETTINGS_OK) return BETA_FN_STORAGE_IO;
    for (unsigned i = 0; i < FN_OBJECT_BYTES; ++i) {
        MIGRATED_OBJECT[i] = object[i];
    }
    storage.external_revision = storage.pending_revision;
    publish(0, false);
    return BETA_FN_STORAGE_OK;
}
