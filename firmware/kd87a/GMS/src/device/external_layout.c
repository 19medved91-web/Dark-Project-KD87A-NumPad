#include "external_layout.h"
#include "nor_task.h"

enum {
    BURST_BYTES = 32,
    LEGACY_FRAME_BYTES = 240 * 135 * 2,
    LEGACY_FRAME_START = BETA_NOR_LEGACY_HEADER_ADDRESS + BETA_NOR_PAGE_BYTES,
    SECOND_BANK_FRAMES = (BETA_NOTICE_SECTOR - LEGACY_FRAME_START) / LEGACY_FRAME_BYTES,
    SECOND_BANK_FRAMES_WITH_THEME = (BETA_THEME_OWNER_SECTOR - LEGACY_FRAME_START) / LEGACY_FRAME_BYTES,
    MAX_BUSY_STEPS = 600,
    MAX_COLD_SCAN_STEPS = 256,
};

#define PARTITION_MAGIC UINT32_C(0x31534B4D)
#define WDT_FEED (*(volatile uint32_t *)(uintptr_t)0x4001000Cu)

enum ProvisionPhase {
    PROVISION_IDLE,
    PROVISION_ACQUIRE,
    PROVISION_STATUS,
    PROVISION_IDENTIFY,
    PROVISION_DISARM,
    PROVISION_DISARM_STATUS,
    PROVISION_SR2,
    PROVISION_LEGACY,
    PROVISION_SEAL_READ,
    PROVISION_OWNED_SCAN,
    PROVISION_BLANK_SCAN,
    PROVISION_SEAL_WRITE,
};

typedef struct {
    uint16_t offset, waits;
    uint8_t phase;
    bool settings, read_owned, read_disarm, probe_wel, theme_range;
} Layout;

#define layout (*(Layout *)(uintptr_t)0x20007EF0u)
#define journal (*(BetaSettingsJournal *)(uintptr_t)BETA_SETTINGS_JOURNAL_ADDRESS)
_Static_assert(sizeof(Layout) <= 0x20, "External layout exceeds its SRAM slot");
_Static_assert(sizeof(BetaSettingsJournal) <= BETA_SETTINGS_JOURNAL_CAPACITY,
               "Settings journal overlaps NOR task");
_Static_assert(BETA_SETTINGS_END - BETA_NOTICE_SECTOR <= UINT16_MAX,
               "Provisioning offset exceeds its counter");

static void feed(void)
{
    WDT_FEED = 0x5AFA55AAu;
}

BetaSettingsJournal *beta_external_journal(void)
{
    return &journal;
}

bool beta_external_settings_ready(void)
{
    return layout.settings;
}

bool beta_external_theme_range_allowed(void)
{
    return layout.theme_range;
}

static void release_read(void)
{
    beta_nor_release();
    layout.read_owned = beta_nor_owned();
    if (!layout.read_owned) layout.read_disarm = false;
}

/* Only continue a lease acquired by this reader. The NOR write task has its
   own lease and receives no status or release call from this path. */
static BetaNorResult recover_read(void)
{
    if (!beta_nor_owned()) {
        layout.read_owned = false;
        layout.read_disarm = false;
        return BETA_NOR_BUSY;
    }
    if (layout.read_disarm) {
        const BetaNorResult result = beta_nor_write_disable();
        if (result != BETA_NOR_BUSY) layout.read_disarm = false;
        return result == BETA_NOR_UNSUPPORTED ? result : BETA_NOR_BUSY;
    }
    uint8_t status;
    const BetaNorResult result = beta_nor_status(&status);
    if (result != BETA_NOR_OK) return result;
    layout.read_disarm = (status & (BETA_NOR_WIP | BETA_NOR_WEL)) == BETA_NOR_WEL;
    release_read();
    return BETA_NOR_BUSY; // Retry the requested read on the next visit.
}

static BetaNorResult read_chunk(uint32_t address, uint8_t *out, unsigned count, bool theme_burst)
{
    // The cold probe keeps its lease across pending raw NOR transactions.
    // Other readers must not recover or release that lease before it seals.
    if (layout.phase >= PROVISION_ACQUIRE && layout.phase <= PROVISION_SEAL_READ)
        return BETA_NOR_BUSY;
    if (layout.read_owned) return recover_read();
    if (!beta_nor_claim()) return BETA_NOR_BUSY;
    BetaNorResult result = theme_burst ? beta_nor_read_theme_burst(address, out, count) :
                                         beta_nor_read(address, out, count);
    if (result == BETA_NOR_BUSY) {
        // The read was not started. Refresh status before releasing this lease.
        uint8_t status;
        const BetaNorResult status_result = beta_nor_status(&status);
        if (status_result == BETA_NOR_OK) {
            layout.read_disarm = (status & (BETA_NOR_WIP | BETA_NOR_WEL)) == BETA_NOR_WEL;
        } else if (status_result != BETA_NOR_BUSY) {
            result = status_result;
        }
    }
    release_read();
    return result;
}

BetaNorResult beta_external_lcd_claim(void)
{
    if (layout.phase >= PROVISION_ACQUIRE && layout.phase <= PROVISION_SEAL_READ)
        return BETA_NOR_BUSY;
    if (layout.read_owned) return recover_read();
    if (!beta_nor_claim()) return BETA_NOR_BUSY;
    uint8_t status;
    BetaNorResult result = beta_nor_status(&status);
    if (result == BETA_NOR_OK) {
        layout.read_disarm = (status & (BETA_NOR_WIP | BETA_NOR_WEL)) == BETA_NOR_WEL;
        if ((status & (BETA_NOR_WIP | BETA_NOR_WEL)) == 0) {
            // Hand the clean lease to the LCD writer, not reader recovery.
            layout.read_owned = false;
            return BETA_NOR_OK;
        }
        result = BETA_NOR_BUSY;
    }
    // A busy chip retains this reader's lease until existing recovery can
    // confirm clean SR1 (and perform WRDI for an isolated WEL if needed).
    release_read();
    return result;
}

BetaNorResult beta_external_game_claim(void)
{
    // Mutations, SPI faults and LCD DMA release invalidate the cached
    // read state. An owned recovery transaction takes the existing path.
    if (!layout.read_owned && !beta_external_provision_pending() && beta_nor_game_read_claim())
        return BETA_NOR_OK;
    const BetaNorResult result = beta_external_lcd_claim();
    if (result == BETA_NOR_BUSY && !layout.read_owned && !beta_external_provision_pending())
        beta_nor_task_recover_idle();
    return result;
}

BetaNorResult beta_external_read_chunk(uint32_t address, uint8_t *out, unsigned count)
{
    return read_chunk(address, out, count, false);
}

BetaNorResult beta_external_read_theme_burst(uint32_t address, uint8_t *out, unsigned count)
{
    return read_chunk(address, out, count, true);
}

bool beta_external_boot_read(uint32_t address, uint8_t *out, unsigned count)
{
    while (count != 0) {
        const unsigned size = count < BURST_BYTES ? count : BURST_BYTES;
        if (beta_external_read_chunk(address, out, size) != BETA_NOR_OK) return false;
        address += size;
        out += size;
        count -= size;
        feed();
    }
    return true;
}

static void stop_provision(void)
{
    if (layout.read_owned) release_read();
    layout.phase = PROVISION_IDLE;
    layout.waits = 0;
}

static bool read_progress(BetaNorResult result)
{
    if (result == BETA_NOR_OK) {
        layout.waits = 0;
        return true;
    }
    if (result != BETA_NOR_BUSY || ++layout.waits == MAX_BUSY_STEPS) stop_provision();
    return false;
}

/* Each visit performs at most one SPI transaction. Cold startup enters only
   the read-only phases, and stops at the first condition requiring a wait. */
static bool probe_step(bool cold)
{
    BetaNorResult result;
    uint8_t status;
    switch (layout.phase) {
    case PROVISION_ACQUIRE:
        if (!beta_nor_claim()) return read_progress(BETA_NOR_BUSY);
        layout.read_owned = true;
        layout.phase = PROVISION_STATUS;
        return true;
    case PROVISION_STATUS:
    case PROVISION_DISARM_STATUS:
        result = beta_nor_status(&status);
        if (result == BETA_NOR_OK && (status & BETA_NOR_WIP) != 0) result = BETA_NOR_BUSY;
        if (!read_progress(result)) return false;
        if (layout.phase == PROVISION_STATUS) {
            layout.probe_wel = (status & BETA_NOR_WEL) != 0;
            layout.phase = PROVISION_IDENTIFY;
        } else {
            if ((status & BETA_NOR_WEL) != 0) {
                stop_provision();
                return false;
            }
            layout.phase = PROVISION_SR2;
        }
        return true;
    case PROVISION_IDENTIFY:
        if (!read_progress(beta_nor_probe())) return false;
        layout.phase = layout.probe_wel ? PROVISION_DISARM : PROVISION_SR2;
        return true;
    case PROVISION_DISARM:
        if (cold) return false;
        if (!read_progress(beta_nor_write_disable())) return false;
        layout.phase = PROVISION_DISARM_STATUS;
        return true;
    case PROVISION_SR2:
        result = beta_nor_status_register(2, &status);
        if (!read_progress(result)) return false;
        layout.phase = PROVISION_LEGACY;
        return true;
    case PROVISION_LEGACY: {
        uint8_t header[BURST_BYTES];
        if (!read_progress(beta_nor_read_legacy_header(header))) return false;
        bool erased = true;
        for (unsigned i = 0; i < sizeof(header); ++i) erased &= header[i] == UINT8_MAX;
        layout.theme_range = erased || header[0] <= SECOND_BANK_FRAMES_WITH_THEME;
        if (!erased && header[0] > SECOND_BANK_FRAMES) {
            stop_provision();
            return false;
        }
        layout.phase = PROVISION_SEAL_READ;
        return true;
    }
    case PROVISION_SEAL_READ: {
        uint32_t seal[2];
        if (!read_progress(beta_nor_read(BETA_NOTICE_SECTOR, (uint8_t *)seal, sizeof(seal)))) return false;
        release_read();
        if (seal[0] == PARTITION_MAGIC && seal[1] == ~PARTITION_MAGIC) {
            if (cold) {
                beta_settings_journal_begin(&journal);
                layout.phase = PROVISION_OWNED_SCAN;
            } else {
                // Runtime already loaded its fallback settings. Do not allow
                // writes to existing records until a boot can restore them.
                stop_provision();
            }
        } else if ((seal[0] == UINT32_MAX && seal[1] == UINT32_MAX) ||
                   ((seal[0] == PARTITION_MAGIC || seal[1] == ~PARTITION_MAGIC) &&
                    (seal[0] & PARTITION_MAGIC) == PARTITION_MAGIC &&
                    (seal[1] & ~PARTITION_MAGIC) == ~PARTITION_MAGIC)) {
            layout.offset = sizeof(seal);
            layout.phase = PROVISION_BLANK_SCAN;
        } else {
            stop_provision();
        }
        return true;
    }
    default:
        return false;
    }
}

bool beta_external_provision_pending(void)
{
    return layout.phase != PROVISION_IDLE;
}

void beta_external_provision_step(void)
{
    if (layout.phase <= PROVISION_SEAL_READ) {
        (void)probe_step(false);
        return;
    }
    BetaNorResult result;
    switch (layout.phase) {
    case PROVISION_BLANK_SCAN: {
        uint8_t bytes[BURST_BYTES];
        const unsigned remaining = BETA_SETTINGS_END - BETA_NOTICE_SECTOR - layout.offset;
        const unsigned count = remaining < sizeof(bytes) ? remaining : sizeof(bytes);
        if (!read_progress(beta_external_read_chunk(BETA_NOTICE_SECTOR + layout.offset,
                                                    bytes, count))) return;
        for (unsigned i = 0; i < count; ++i) {
            if (bytes[i] != UINT8_MAX) {
                stop_provision();
                return;
            }
        }
        layout.offset += count;
        if (layout.offset == BETA_SETTINGS_END - BETA_NOTICE_SECTOR) layout.phase = PROVISION_SEAL_WRITE;
        return;
    }
    case PROVISION_SEAL_WRITE: {
        const uint32_t seal[2] = {PARTITION_MAGIC, ~PARTITION_MAGIC};
        result = beta_nor_task_program(BETA_NOTICE_SECTOR, (const uint8_t *)seal, sizeof(seal));
        if (result == BETA_NOR_OK) {
            beta_settings_journal_begin_blank(&journal);
            layout.settings = true;
            stop_provision();
        } else if (result != BETA_NOR_BUSY) {
            stop_provision();
        }
        return;
    }
    default:
        stop_provision();
        return;
    }
}

void beta_external_init(void)
{
    layout = (Layout){0};
    beta_nor_task_init();
    layout.phase = PROVISION_ACQUIRE;
    while (layout.phase <= PROVISION_SEAL_READ && probe_step(true)) {
        // This advances through a fixed sequence of short reads. No write or
        // busy wait is permitted before USB startup.
    }
    if (layout.phase != PROVISION_OWNED_SCAN) return;
    for (unsigned step = 0; step < MAX_COLD_SCAN_STEPS; ++step) {
        const BetaSettingsJournalResult result = beta_settings_journal_step(&journal);
        if (result == BETA_SETTINGS_OK) {
            layout.settings = true;
            break;
        }
        if (result != BETA_SETTINGS_PENDING || layout.read_owned) break;
        feed();
    }
    stop_provision();
}

