#include "nor_clear.h"
#include "nor_bus.h"
#include <stddef.h>
#include "profile_playback.h"

enum {
    IDLE, CLAIM, CHECK_IDLE, IDENTIFY, CHECK_PROTECTION, ENABLE, CHECK_WEL,
    ERASE, WAIT_ERASE, VERIFY, VERIFY_ID, CLEAR_LCD, DONE, FAILED, DRAIN, SCAN,
    ERROR_TIMEOUT = 1, ERROR_IDENTIFY = 2, ERROR_PROTECTION = 3,
    ERROR_IO = 4, ERROR_NOT_ERASED = 5,
    ERROR_LCD = 6,
    COMMAND_WAIT_TICKS = 600,
    ERASE_WAIT_TICKS = 150000,
    STATUS_POLL_MASK = 3,
    CHIP_ERASE_DIRTY_BLOCKS = 224,
    SR2_CMP_OR_SUSPENDED = 0xC0,
};

typedef struct {
    volatile bool active;
    volatile uint8_t phase, error;
    volatile bool identified;
    volatile uint32_t offset;
    uint32_t waits;
    bool claimed;
    volatile bool boot_scrub;
    uint8_t lcd_row;
    uint32_t scan;
    uint16_t block, dirty_count;
    bool chip;
    uint8_t dirty[BETA_NOR_CHIP_BYTES / BETA_NOR_BLOCK_BYTES / 8];
} NorClearState;

#define clear (*(NorClearState *)(uintptr_t)BETA_NOR_CLEAR_ACTIVE_ADDRESS)
_Static_assert(offsetof(NorClearState, active) == 0 && sizeof(NorClearState) <= 0x40,
               "NOR maintenance state exceeds the released LCD scratch");
_Static_assert(BETA_NOR_CLEAR_ACTIVE_ADDRESS + offsetof(NorClearState, boot_scrub) ==
               BETA_NOR_CLEAR_BOOT_ADDRESS, "BOOT hook must read the scrub flag byte");
_Static_assert(BETA_NOR_CHIP_BYTES % BETA_NOR_CLEAR_VERIFY_BYTES == 0 &&
               BETA_NOR_CHIP_BYTES % BETA_NOR_SECTOR_BYTES == 0,
               "NOR verification must cover the complete array");

void beta_nor_clear_init(void)
{
    clear.phase = IDLE;
    clear.boot_scrub = false;
    clear.active = false;
}

bool beta_nor_clear_active(void) { return clear.active; }
bool beta_nor_clear_done(void) { return clear.phase == DONE && !clear.active; }
bool beta_nor_clear_locked(void) { return clear.active || clear.phase == DONE; }

bool beta_nor_clear_start(void)
{
    if (beta_nor_clear_locked()) return false;
    clear.offset = clear.waits = clear.scan = 0;
    clear.block = clear.dirty_count = 0;
    clear.chip = false;
    for (unsigned i = 0; i < sizeof(clear.dirty); ++i) clear.dirty[i] = 0;
    clear.error = 0;
    clear.boot_scrub = false;
    clear.identified = clear.claimed = false;
    clear.phase = CLAIM;
    clear.active = true;
    return true;
}

static void release(void)
{
    if (!clear.claimed) return;
    beta_nor_release();
    clear.claimed = beta_nor_owned();
}

static void fail(unsigned error)
{
    release();
    clear.error = (uint8_t)error;
    clear.waits = 0;
    clear.phase = clear.claimed ? DRAIN : FAILED;
    clear.active = clear.claimed;
}

static bool advance(BetaNorResult result, unsigned error)
{
    if (result == BETA_NOR_OK) {
        clear.waits = 0;
        ++clear.phase;
        return true;
    }
    if (result != BETA_NOR_BUSY) fail(error);
    else if (++clear.waits >= COMMAND_WAIT_TICKS) fail(ERROR_TIMEOUT);
    return false;
}

static bool next_dirty_block(void)
{
    while (clear.block < BETA_NOR_CHIP_BYTES / BETA_NOR_BLOCK_BYTES) {
        if ((clear.dirty[clear.block / 8u] & (1u << (clear.block % 8u))) != 0) {
            clear.offset = (uint32_t)clear.block * BETA_NOR_BLOCK_BYTES;
            clear.phase = ENABLE;
            return true;
        }
        ++clear.block;
    }
    clear.offset = BETA_NOR_CHIP_BYTES;
    clear.phase = VERIFY_ID;
    return false;
}

static bool checked_range(uint32_t address, bool *erased)
{
    const BetaNorResult result = beta_nor_clear_verify_erased(
        address, BETA_NOR_CLEAR_VERIFY_BYTES, erased);
    if (result == BETA_NOR_OK) { clear.waits = 0; return true; }
    if (result != BETA_NOR_BUSY) fail(ERROR_IO);
    else if (++clear.waits >= COMMAND_WAIT_TICKS) fail(ERROR_TIMEOUT);
    return false;
}

static void scan(void)
{
    bool erased;
    if (!checked_range(clear.scan, &erased)) return;
    const unsigned block = clear.scan / BETA_NOR_BLOCK_BYTES;
    if (erased) clear.scan += BETA_NOR_CLEAR_VERIFY_BYTES;
    else {
        clear.dirty[block / 8u] |= (uint8_t)(1u << (block % 8u));
        ++clear.dirty_count;
        // A dirty block is erased and fully verified below; no reason to
        // read its remaining old contents before erasing it.
        clear.scan = (block + 1u) * BETA_NOR_BLOCK_BYTES;
    }
    if (clear.scan != BETA_NOR_CHIP_BYTES) return;
    // AS/ES both support D8. Avoid pulsing verified-blank blocks. For a
    // densely occupied chip retain the single whole-array C7 operation.
    clear.chip = clear.dirty_count >= CHIP_ERASE_DIRTY_BLOCKS;
    clear.block = 0;
    if (clear.chip) { clear.offset = 0; clear.phase = ENABLE; }
    else (void)next_dirty_block();
}

static void verify(void)
{
    bool erased;
    if (!checked_range(clear.offset, &erased)) return;
    if (!erased) { fail(ERROR_NOT_ERASED); return; }
    clear.offset += BETA_NOR_CLEAR_VERIFY_BYTES;
    if (clear.chip) {
        if (clear.offset == BETA_NOR_CHIP_BYTES) clear.phase = VERIFY_ID;
    } else if (clear.offset == (clear.block + 1u) * BETA_NOR_BLOCK_BYTES) {
        ++clear.block;
        (void)next_dirty_block();
    }
}

void beta_nor_clear_step(void)
{
    if (!clear.active) return;
    uint8_t status;
    BetaNorResult result;
    switch (clear.phase) {
    case CLAIM:
        beta_profile_cancel();
        clear.claimed = beta_nor_clear_claim();
        (void)advance(clear.claimed ? BETA_NOR_OK : BETA_NOR_BUSY, ERROR_IO);
        return;
    case CHECK_IDLE:
        result = beta_nor_status(&status);
        if (result == BETA_NOR_OK && status != 0) { fail(ERROR_PROTECTION); return; }
        (void)advance(result, ERROR_IO);
        return;
    case IDENTIFY:
        if (advance(beta_nor_probe(), ERROR_IDENTIFY)) clear.identified = true;
        return;
    case CHECK_PROTECTION:
        result = beta_nor_status_register(2, &status);
        if (result == BETA_NOR_OK && (status & SR2_CMP_OR_SUSPENDED) != 0) {
            fail(ERROR_PROTECTION);
            return;
        }
        if (advance(result, ERROR_IO)) clear.phase = SCAN;
        return;
    case SCAN:
        scan();
        return;
    case ENABLE:
        result = beta_nor_write_enable();
        (void)advance(result, result == BETA_NOR_UNSUPPORTED ? ERROR_PROTECTION : ERROR_IO);
        return;
    case CHECK_WEL:
        result = beta_nor_status(&status);
        if (result == BETA_NOR_OK && status != BETA_NOR_WEL) { fail(ERROR_PROTECTION); return; }
        (void)advance(result, ERROR_IO);
        return;
    case ERASE:
        (void)advance(clear.chip ? beta_nor_clear_chip() :
                      beta_nor_clear_block((uint32_t)clear.block * BETA_NOR_BLOCK_BYTES), ERROR_IO);
        return;
    case WAIT_ERASE:
        if (++clear.waits >= ERASE_WAIT_TICKS) { fail(ERROR_TIMEOUT); return; }
        if ((clear.waits & STATUS_POLL_MASK) != 0) return;
        result = beta_nor_status(&status);
        if (result == BETA_NOR_BUSY || (result == BETA_NOR_OK && (status & BETA_NOR_WIP) != 0)) return;
        if (result != BETA_NOR_OK || status != 0) { fail(ERROR_IO); return; }
        clear.waits = 0;
        clear.phase = VERIFY;
        return;
    case VERIFY:
        verify();
        return;
    case VERIFY_ID:
        result = beta_nor_probe();
        if (result != BETA_NOR_OK) { (void)advance(result, ERROR_IDENTIFY); return; }
        release();
        if (clear.claimed) { fail(ERROR_IO); return; }
        // The stock LCD backlight-off routine leaves the display dark in ROM.
        ((void (*)(void))(uintptr_t)0xF1CBu)();
        clear.lcd_row = 0;
        clear.waits = 0;
        clear.phase = CLEAR_LCD;
        return;
    case CLEAR_LCD:
        if (!beta_lcd_clear_row(clear.lcd_row)) {
            if (++clear.waits >= COMMAND_WAIT_TICKS) fail(ERROR_LCD);
            return;
        }
        clear.waits = 0;
        if (++clear.lcd_row < BETA_NOR_CLEAR_LCD_ROWS) return;
        clear.offset = BETA_NOR_CHIP_BYTES;
        clear.phase = DONE;
        clear.boot_scrub = true;
        clear.active = false;
        return;
    case DRAIN:
        if ((++clear.waits & STATUS_POLL_MASK) != 0) return;
        if (beta_nor_status(&status) != BETA_NOR_OK || (status & BETA_NOR_WIP) != 0) return;
        if ((status & BETA_NOR_WEL) != 0) { (void)beta_nor_write_disable(); return; }
        fail(clear.error);
        return;
    default:
        fail(ERROR_IO);
    }
}

static void put32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) {
        p[i] = (uint8_t)value;
        value >>= 8;
    }
}

bool beta_nor_clear_report(uint8_t out[24])
{
    if (clear.phase == IDLE) return false;
    const bool done = beta_nor_clear_done();
    const bool failed = clear.phase == FAILED || clear.phase == DRAIN;
    unsigned verified = clear.offset / BETA_NOR_SECTOR_BYTES;
    if (!done && verified == BETA_NOR_CHIP_BYTES / BETA_NOR_SECTOR_BYTES) --verified;
    out[0] = 0;
    out[1] = 2;
    out[2] = done ? 2 : failed ? 3 : 1;
    out[3] = failed ? clear.error : 0;
    put32(out + 4, verified);
    put32(out + 8, BETA_NOR_CHIP_BYTES / BETA_NOR_SECTOR_BYTES);
    put32(out + 12, done ? 0 : verified * BETA_NOR_SECTOR_BYTES);
    put32(out + 16, clear.identified ? beta_nor_cached_jedec() : 0);
    put32(out + 20, clear.identified ? BETA_NOR_CHIP_BYTES : 0);
    return true;
}
