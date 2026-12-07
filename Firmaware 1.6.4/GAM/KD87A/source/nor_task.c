#include <stdbool.h>
#include "nor_task.h"

enum { FREE, CLAIM, READY, CHECK_ERASED, ENABLE, CHECK_ENABLE, ISSUE, WAIT, VERIFY, ABORT, ABORT_STATUS };
enum { MAX_WAIT_STEPS = 600, MAX_BLOCK_WAIT_STEPS = 6000 };
enum { SECTOR_SHIFT = 12, DIRECT_GAME_WRITE = 0x20 };

typedef struct {
    uint32_t address, offset;
    const uint8_t *page;
    uint16_t waits, length;
    uint8_t phase;
    bool erase, claimed, theme_data;
    uint8_t erase_shift;
    uint8_t payload[BETA_NOR_TRANSFER_BYTES];
} NorTask;

#define task (*(NorTask *)(uintptr_t)0x20007DA0u)
_Static_assert(sizeof(NorTask) <= 0x60, "NOR task overlaps profile state");

void beta_nor_task_init(void)
{
    task.phase = FREE;
    task.claimed = false;
}

void beta_nor_task_recover_idle(void)
{
    if (task.phase != FREE || !task.claimed || !beta_nor_owned()) return;
    uint8_t status;
    if (beta_nor_status(&status) != BETA_NOR_OK || (status & BETA_NOR_WIP) != 0) return;
    if ((status & BETA_NOR_WEL) != 0) {
        (void)beta_nor_write_disable();
        return;
    }
    beta_nor_release();
    task.claimed = beta_nor_owned();
}

static BetaNorResult finish(BetaNorResult result)
{
    if (task.claimed) {
        beta_nor_release();
        task.claimed = beta_nor_owned();
    }
    task.phase = FREE;
    return result;
}

static BetaNorResult begin(uint32_t address, const uint8_t *data, unsigned length, bool erase,
                           bool theme_data, bool page)
{
    if (task.phase != FREE) {
        return task.address == address && task.erase == erase && task.theme_data == theme_data &&
            task.length == length && task.page == (page ? data : 0) ? BETA_NOR_OK : BETA_NOR_BUSY;
    }
    if (!beta_nor_range(address, erase ? BETA_NOR_SECTOR_BYTES : length, theme_data) ||
        (erase ? (address & (BETA_NOR_SECTOR_BYTES - 1u)) != 0 :
         (!data || length == 0 || (!page && length > BETA_NOR_TRANSFER_BYTES) ||
          length > BETA_NOR_PAGE_BYTES - (address & (BETA_NOR_PAGE_BYTES - 1u))))) {
        return BETA_NOR_RANGE;
    }
    task.address = address;
    task.erase = erase;
    task.theme_data = theme_data;
    task.length = (uint16_t)length;
    task.page = page ? data : 0;
    task.offset = 0;
    task.erase_shift = SECTOR_SHIFT;
    task.waits = 0;
    if (!page) for (unsigned i = 0; i < length; ++i) task.payload[i] = data[i];
    task.phase = CLAIM;
    return BETA_NOR_OK;
}

static BetaNorResult poll_ready(uint8_t *status)
{
    const BetaNorResult result = beta_nor_status(status);
    if (result == BETA_NOR_BUSY || (result == BETA_NOR_OK && (*status & BETA_NOR_WIP))) {
        const unsigned limit = task.phase == WAIT && (task.erase_shift & 31u) == 16u ?
            MAX_BLOCK_WAIT_STEPS : MAX_WAIT_STEPS;
        return ++task.waits >= limit ? finish(BETA_NOR_IO) : BETA_NOR_BUSY;
    }
    if (result != BETA_NOR_OK) return finish(result);
    task.waits = 0;
    return BETA_NOR_OK;
}

static BetaNorResult readback(void)
{
    if (task.page) {
        const BetaNorResult result = beta_nor_verify_theme_page(task.address, task.page, task.length);
        if (result == BETA_NOR_BUSY && ++task.waits < MAX_WAIT_STEPS) return result;
        return finish(result == BETA_NOR_BUSY ? BETA_NOR_IO : result);
    }
    if (task.erase && (task.theme_data || task.erase_shift > 12u)) {
        const unsigned erase_bytes = 1u << (task.erase_shift & 31u);
        const unsigned left = erase_bytes - task.offset;
        const unsigned burst = task.theme_data ? BETA_NOR_THEME_VERIFY_BYTES : BETA_NOR_GAME_BLANK_BYTES;
        const unsigned count = left < burst ? left : burst;
        bool erased;
        const BetaNorResult result = beta_nor_check_erased(task.address + task.offset, count, &erased, task.theme_data);
        if (result == BETA_NOR_BUSY)
            return ++task.waits >= MAX_WAIT_STEPS ? finish(BETA_NOR_IO) : result;
        if (result != BETA_NOR_OK) return finish(result);
        task.waits = 0;
        if (!erased) {
            if (task.phase != CHECK_ERASED) return finish(BETA_NOR_IO);
            task.offset = 0;
            task.phase = ENABLE;
            return BETA_NOR_BUSY;
        }
        task.offset += count;
        return task.offset == erase_bytes ? finish(BETA_NOR_OK) : BETA_NOR_BUSY;
    }
    uint8_t data[BETA_NOR_TRANSFER_BYTES];
    const unsigned limit = task.erase ? BETA_NOR_SECTOR_BYTES : task.length;
    const unsigned left = limit - task.offset;
    const unsigned count = left < sizeof(data) ? left : sizeof(data);
    const uint32_t address = task.address + task.offset;
    const BetaNorResult result = beta_nor_read(address, data, count);
    if (result == BETA_NOR_BUSY) {
        return ++task.waits >= MAX_WAIT_STEPS ? finish(BETA_NOR_IO) : result;
    }
    if (result != BETA_NOR_OK) return finish(result);
    task.waits = 0;
    for (unsigned i = 0; i < count; ++i) {
        if (data[i] == (task.erase ? 0xFFu : task.payload[task.offset + i])) continue;
        if (task.phase != CHECK_ERASED) return finish(BETA_NOR_IO);
        task.offset = 0;
        task.phase = ENABLE;
        return BETA_NOR_BUSY;
    }
    task.offset += count;
    if (task.offset == limit) return finish(BETA_NOR_OK);
    return BETA_NOR_BUSY;
}

static BetaNorResult advance(void)
{
    BetaNorResult result;
    uint8_t status;
    if (task.phase == CLAIM) {
        // Only resume a quarantined lease left by this task. Another caller
        // can hold a separate NOR read lease between scheduled visits.
        task.claimed = (task.claimed && beta_nor_owned()) || beta_nor_claim();
        if (!task.claimed) {
            return ++task.waits >= MAX_WAIT_STEPS ? finish(BETA_NOR_IO) : BETA_NOR_BUSY;
        }
        task.phase = READY;
    }
    if (task.phase == READY) {
        result = poll_ready(&status);
        if (result != BETA_NOR_OK) return result;
        task.phase = (status & BETA_NOR_WEL) ? ABORT :
            (task.erase && task.erase_shift == SECTOR_SHIFT ? CHECK_ERASED : ENABLE);
        // Theme data may continue through WREN and the WEL check. The three
        // short commands together move five wire bytes.
        if ((!task.theme_data && task.erase_shift == SECTOR_SHIFT) || task.phase != ENABLE) return BETA_NOR_BUSY;
    }
    if (task.phase == ENABLE) {
        result = beta_nor_write_enable();
        if (result != BETA_NOR_OK) {
            if (result == BETA_NOR_IO) {
                task.waits = 0;
                task.phase = ABORT_STATUS;
            } else if (result != BETA_NOR_BUSY) {
                return finish(result);
            } else if (++task.waits >= MAX_WAIT_STEPS) {
                return finish(BETA_NOR_IO);
            }
            return BETA_NOR_BUSY;
        }
        task.phase = CHECK_ENABLE;
    }
    if (task.phase == CHECK_ENABLE) {
        result = poll_ready(&status);
        if (result != BETA_NOR_OK) return result;
        if ((status & BETA_NOR_WEL) == 0) return finish(BETA_NOR_IO);
        task.phase = ISSUE;
        // A theme page or game payload chunk can combine these short
        // preflight commands with one bounded program transaction.
        if (!task.page && task.erase_shift != DIRECT_GAME_WRITE) return BETA_NOR_BUSY;
    }
    switch (task.phase) {
    case WAIT:
    case ABORT_STATUS:
        result = poll_ready(&status);
        if (result != BETA_NOR_OK) return result;
        if (task.phase == WAIT) {
            task.phase = (status & BETA_NOR_WEL) ? ABORT : VERIFY;
            // WIP is clear. Verify the theme fragment immediately; the
            // status read and data read use the same NOR lease.
            if ((task.theme_data || task.erase_shift > 12u) && task.phase == VERIFY) return readback();
        }
        else if (status & BETA_NOR_WEL) task.phase = ABORT;
        else return finish(BETA_NOR_IO);
        return BETA_NOR_BUSY;
    case ISSUE:
        if (task.erase) result = (task.erase_shift & 31u) == 16u ?
            beta_nor_erase_theme_block(task.address) : beta_nor_erase(task.address, task.theme_data);
        else if (task.page) result = beta_nor_program_theme_page(task.address, task.page, task.length);
        else result = beta_nor_program(task.address, task.payload, task.length, task.theme_data);
        if (result == BETA_NOR_OK) task.phase = WAIT;
        else if (result != BETA_NOR_BUSY || ++task.waits >= MAX_WAIT_STEPS) {
            task.waits = 0;
            task.phase = ABORT_STATUS;
        }
        return BETA_NOR_BUSY;
    case CHECK_ERASED:
    case VERIFY:
        return readback();
    case ABORT:
        result = beta_nor_write_disable();
        if (result == BETA_NOR_OK) task.phase = ABORT_STATUS;
        else if (result != BETA_NOR_BUSY || ++task.waits >= MAX_WAIT_STEPS) return finish(BETA_NOR_IO);
        return BETA_NOR_BUSY;
    default:
        return finish(BETA_NOR_IO);
    }
}

BetaNorResult beta_nor_task_program(uint32_t address, const uint8_t *data, unsigned length)
{
    const BetaNorResult result = begin(address, data, length, false, false, false);
    return result == BETA_NOR_OK ? advance() : result;
}

BetaNorResult beta_nor_task_program_game_data(uint32_t address, const uint8_t *data, unsigned length)
{
    const BetaNorResult result = begin(address, data, length, false, false, false);
    if (result != BETA_NOR_OK) return result;
    task.erase_shift = DIRECT_GAME_WRITE;
    return advance();
}

BetaNorResult beta_nor_task_program_theme_data(uint32_t address, const uint8_t *data, unsigned length)
{
    const BetaNorResult result = begin(address, data, length, false, true, false);
    return result == BETA_NOR_OK ? advance() : result;
}

BetaNorResult beta_nor_task_program_theme_page(uint32_t address, const uint8_t *data, unsigned length)
{
    const BetaNorResult result = begin(address, data, length, false, true, true);
    return result == BETA_NOR_OK ? advance() : result;
}

BetaNorResult beta_nor_task_erase(uint32_t address)
{
    const BetaNorResult result = begin(address, 0, 0, true, false, false);
    return result == BETA_NOR_OK ? advance() : result;
}

BetaNorResult beta_nor_task_erase_theme(uint32_t address)
{
    const BetaNorResult result = begin(address, 0, 0, true, true, false);
    return result == BETA_NOR_OK ? advance() : result;
}

static BetaNorResult erase_owned(uint32_t address, unsigned bytes, bool theme)
{
    if (bytes != BETA_NOR_SECTOR_BYTES && (!theme || bytes != BETA_NOR_BLOCK_BYTES)) return BETA_NOR_RANGE;
    if ((address & (bytes - 1u)) != 0 || !beta_nor_range(address, bytes, theme)) return BETA_NOR_RANGE;
    const bool starting = task.phase == FREE;
    if (!starting && task.erase_shift != (bytes == BETA_NOR_BLOCK_BYTES ? 0x90u : 0x8Cu))
        return BETA_NOR_BUSY;
    const BetaNorResult result = begin(address, 0, 0, true, theme, false);
    // High bit requests a direct erase. All target bytes are already owned;
    // readback after WIP still covers every byte before success.
    if (result == BETA_NOR_OK && starting) task.erase_shift = bytes == BETA_NOR_BLOCK_BYTES ? 0x90u : 0x8Cu;
    return result == BETA_NOR_OK ? advance() : result;
}

BetaNorResult beta_nor_task_erase_theme_owned(uint32_t address, unsigned bytes)
{
    return erase_owned(address, bytes, true);
}

BetaNorResult beta_nor_task_erase_game_owned(uint32_t address)
{
    return address >= BETA_NOR_GAME_START && address < BETA_NOR_GAME_ASSETS_END ?
        erase_owned(address, BETA_NOR_SECTOR_BYTES, false) : BETA_NOR_RANGE;
}
