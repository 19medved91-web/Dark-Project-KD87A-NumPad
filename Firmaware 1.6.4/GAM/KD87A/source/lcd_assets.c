#include "lcd_assets.h"
#include "crc32.h"
#include "external_layout.h"
#include "nor_task.h"
#include "nor_clear.h"
#include "lcd_resources.h"
#include "sram_layout.h"
#include "kd_runtime_support.h"

enum {
    ASSET_IDLE, ASSET_OWNER, ASSET_BLANK, ASSET_ERASE, ASSET_SEAL,
    ASSET_PROGRAM, ASSET_VERIFY, ASSET_COMMIT,
    SLOT_NONE = 2,
    STATUS_OK = 0, STATUS_FORMAT = 1, STATUS_STALE = 2, STATUS_RANGE = 3,
    STATUS_BUSY = 4, STATUS_UNSUPPORTED = 5, STATUS_IO = 7, STATUS_PENDING = 10,
    MAX_READ_WAITS = 600,
};
enum { RECOVER_BEGIN, RECOVER_SEAL, RECOVER_HEADER, RECOVER_BODY };

typedef struct {
    union { volatile uint32_t tx; uint32_t recovery_crc; };
    uint32_t crc, data_crc, expected_data_crc, revision;
    uint16_t offset, verify_offset, waits;
    volatile uint8_t phase, active;
    uint8_t target, count, part, protected_slot, unverified_slots;
    volatile bool session, cancelled, task_started;
    bool read_waiting;
    volatile bool cold_retry;
    uint8_t buffer[BETA_NOR_TRANSFER_BYTES];
    uint16_t recovery_newest; // The existing two-byte tail padding.
} AssetState;

#define assets (*(AssetState *)(uintptr_t)BETA_LCD_ASSETS_ADDRESS)
#define WDT_FEED (*(volatile uint32_t *)(uintptr_t)0x4001000Cu)
_Static_assert(BETA_LCD_ASSETS_ADDRESS + sizeof(AssetState) <= BETA_LCD_ASSETS_END,
               "LCD assets exceed their SRAM reservation");
_Static_assert(offsetof(AssetState, recovery_newest) == 70u && sizeof(AssetState) == 72u,
               "Bounded asset recovery must not grow the existing state");
_Static_assert(BETA_LCD_ASSET_BYTES >= 32 && BETA_LCD_ASSET_BYTES <= BETA_LCD_ASSET_CAPACITY,
               "LCD resource blob does not fit its A/B slot");
_Static_assert((uint32_t)BETA_LCD_ASSET_SLOT_A >= (uint32_t)BETA_NOR_START &&
               (uint32_t)BETA_LCD_ASSET_SLOT_B + BETA_LCD_ASSET_SLOT_BYTES <= (uint32_t)BETA_NOR_END,
               "LCD asset slots lie outside the NOR partition");

static uint32_t lock_interrupts(void)
{
    uint32_t previous;
    __asm volatile("mrs %0, primask\ncpsid i" : "=r"(previous) :: "memory");
    return previous;
}

static void restore_interrupts(uint32_t previous)
{
    __asm volatile("msr primask, %0" :: "r"(previous) : "memory");
}

static uint32_t get32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 | (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}

static void put32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) p[i] = (uint8_t)(value >> (8u * i));
}

static uint32_t slot_address(unsigned slot)
{
    return slot == 0 ? BETA_LCD_ASSET_SLOT_A : BETA_LCD_ASSET_SLOT_B;
}

static void seal_bytes(uint8_t *out)
{
    put32(out, BETA_LCD_ASSET_OWNER_MAGIC);
    put32(out + 4, ~BETA_LCD_ASSET_OWNER_MAGIC);
}

static bool seal_valid(const uint8_t *p)
{
    return get32(p) == BETA_LCD_ASSET_OWNER_MAGIC && get32(p + 4) == ~BETA_LCD_ASSET_OWNER_MAGIC;
}

static bool seal_compatible(const uint8_t *p)
{
    const uint32_t first = get32(p), second = get32(p + 4);
    return (first & BETA_LCD_ASSET_OWNER_MAGIC) == BETA_LCD_ASSET_OWNER_MAGIC &&
           (second & ~BETA_LCD_ASSET_OWNER_MAGIC) == ~BETA_LCD_ASSET_OWNER_MAGIC;
}

static void commit_bytes(uint8_t *out)
{
    for (unsigned i = 0; i < BETA_LCD_ASSET_HEADER_BYTES; ++i) out[i] = 0;
    put32(out, BETA_LCD_ASSET_COMMIT_MAGIC);
    put32(out + 4, ~BETA_LCD_ASSET_COMMIT_MAGIC);
    put32(out + 8, BETA_LCD_ASSET_CRC);
    put32(out + 12, BETA_LCD_ASSET_BYTES);
}

static bool commit_valid(const uint8_t *p)
{
    if (get32(p) != BETA_LCD_ASSET_COMMIT_MAGIC || get32(p + 4) != ~BETA_LCD_ASSET_COMMIT_MAGIC) return false;
    for (unsigned i = 16; i < BETA_LCD_ASSET_HEADER_BYTES; ++i) if (p[i] != 0) return false;
    return true;
}

static bool blob_header_valid(const uint8_t *p, unsigned bytes, uint32_t revision)
{
    // Adding six to each BCD digit must produce no carry into the next digit.
    const bool bcd = revision <= UINT16_MAX && ((revision ^ (revision + 0x6666u)) & 0x11110u) == 0;
    return bcd && get32(p) == UINT32_C(0x31524C4D) && get32(p + 4) == UINT32_C(0x00200001) &&
           get32(p + 8) == BETA_LCD_ASSET_BOARD && get32(p + 16) == bytes - 32u &&
           get32(p + 24) == 0 && get32(p + 28) == 0;
}

static void verify_begin(void)
{
    assets.crc = assets.data_crc = UINT32_MAX;
    assets.verify_offset = assets.waits = 0;
}

static unsigned verify_count(unsigned bytes)
{
    const unsigned remaining = bytes - assets.verify_offset;
    return remaining < BETA_NOR_TRANSFER_BYTES ? remaining : BETA_NOR_TRANSFER_BYTES;
}

static bool verify_chunk(unsigned bytes, unsigned count)
{
    if (assets.verify_offset == 0) {
        const uint32_t revision = get32(assets.buffer + 12);
        if (!blob_header_valid(assets.buffer, bytes, revision)) return false;
        assets.revision = revision;
        assets.expected_data_crc = get32(assets.buffer + 20);
    } else assets.data_crc = beta_crc32_update(assets.data_crc, assets.buffer, count);
    assets.crc = beta_crc32_update(assets.crc, assets.buffer, count);
    assets.verify_offset += count;
    return true;
}

static bool verify_crc(uint32_t expected)
{
    return ~assets.crc == expected && ~assets.data_crc == assets.expected_data_crc;
}

static bool cold_read(uint32_t address, unsigned count)
{
    const BetaNorResult result = beta_external_read_chunk(address, assets.buffer, count);
    WDT_FEED = UINT32_C(0x5AFA55AA);
    // A failed read leaves the sector unknown. Do not authorize its erase
    // from the absence of a validated commit after an incomplete cold scan.
    if (result != BETA_NOR_OK) assets.unverified_slots |= address < BETA_LCD_ASSET_SLOT_B ? 1u : 2u;
    if (result == BETA_NOR_BUSY) assets.cold_retry = true;
    return result == BETA_NOR_OK;
}

static void scan_cold_slots(void)
{
    assets.active = SLOT_NONE;
    assets.protected_slot = SLOT_NONE;
    assets.unverified_slots = 0;
    uint32_t newest = 0;
    for (unsigned slot = 0; slot < 2; ++slot) {
        const uint32_t address = slot_address(slot);
        if (!cold_read(address + BETA_LCD_ASSET_SEAL_OFFSET, 8) || !seal_valid(assets.buffer) ||
            !cold_read(address, 32) || !commit_valid(assets.buffer)) continue;
        const uint32_t crc = get32(assets.buffer + 8);
        const unsigned bytes = get32(assets.buffer + 12);
        if (bytes < 32 || bytes > BETA_LCD_ASSET_CAPACITY) continue;
        verify_begin();
        while (assets.verify_offset < bytes) {
            const unsigned count = verify_count(bytes);
            if (!cold_read(address + BETA_LCD_ASSET_HEADER_BYTES + assets.verify_offset, count) ||
                !verify_chunk(bytes, count)) break;
        }
        if (assets.verify_offset != bytes || !verify_crc(crc)) continue;
        if (assets.revision >= newest) {
            newest = assets.revision;
            assets.protected_slot = (uint8_t)slot;
        }
        if (bytes == BETA_LCD_ASSET_BYTES && crc == BETA_LCD_ASSET_CRC &&
            assets.revision == BETA_LCD_ASSET_REVISION) assets.active = (uint8_t)slot;
    }
}

void beta_lcd_assets_init(void)
{
    // Initialization runs before USB can access this state.
    kd_bytes_zero(&assets, sizeof(assets));
    scan_cold_slots();
}

bool beta_lcd_assets_ready(void)
{
    return assets.active < SLOT_NONE;
}

static BetaNorResult read_runtime_chunk(uint32_t address, uint8_t *out, unsigned count)
{
    const BetaNorResult result = beta_external_read_chunk(address, out, count);
    if (result == BETA_NOR_BUSY) {
        // A failed write can keep its lease until SR1 is safe. Help that
        // idle task recover on demand so readers do not need a new writer.
        beta_nor_task_recover_idle();
    }
    return result;
}

static void finish_recovery(bool complete)
{
    const uint32_t previous = lock_interrupts();
    const bool publish = complete && !assets.cancelled && !beta_nor_clear_locked();
    if (publish) assets.active = assets.count;
    assets.tx = 0;
    assets.cold_retry = assets.cancelled = false;
    assets.part = RECOVER_BEGIN;
    assets.waits = 0;
    restore_interrupts(previous);
    if (publish && beta_lcd_assets_ready()) beta_lcd_assets_changed();
}

static void next_recovery_slot(void)
{
    assets.waits = 0;
    if (++assets.target == SLOT_NONE) finish_recovery(true);
    else assets.part = RECOVER_SEAL;
}

bool beta_lcd_assets_recover_startup(void)
{
    if (!assets.cold_retry || assets.phase != ASSET_IDLE) return false;
    if (assets.cancelled || beta_nor_clear_locked()) { finish_recovery(false); return true; }
    // No host session exists while cold_retry gates BEGIN. Borrow its tx,
    // offset/count/part fields for the read-only scan, keeping the previous
    // validated active slot visible until both candidates have been checked.
    if (assets.part == RECOVER_BEGIN) {
        assets.target = 0;
        assets.count = assets.protected_slot = SLOT_NONE;
        assets.unverified_slots = 0;
        assets.recovery_newest = assets.waits = 0;
        assets.part = RECOVER_SEAL;
    }
    const uint32_t address = slot_address(assets.target);
    const unsigned count = assets.part == RECOVER_SEAL ? 8u :
        assets.part == RECOVER_HEADER ? BETA_NOR_TRANSFER_BYTES : verify_count(assets.offset);
    const uint32_t source = assets.part == RECOVER_SEAL ? address + BETA_LCD_ASSET_SEAL_OFFSET :
        assets.part == RECOVER_HEADER ? address : address + BETA_LCD_ASSET_HEADER_BYTES + assets.verify_offset;
    const BetaNorResult result = read_runtime_chunk(source, assets.buffer, count);
    // Whole-chip maintenance can arrive during the bounded SPI transaction.
    // Do not publish any of that scan's metadata after cancellation.
    if (assets.cancelled || beta_nor_clear_locked()) { finish_recovery(false); return true; }
    if (result == BETA_NOR_BUSY) {
        if (++assets.waits < MAX_READ_WAITS) return true;
    }
    assets.waits = 0;
    if (result != BETA_NOR_OK) {
        assets.unverified_slots |= (uint8_t)(1u << assets.target);
        next_recovery_slot();
        return true;
    }
    if (assets.part == RECOVER_SEAL) {
        if (seal_valid(assets.buffer)) assets.part = RECOVER_HEADER;
        else next_recovery_slot();
    } else if (assets.part == RECOVER_HEADER) {
        const unsigned bytes = get32(assets.buffer + 12);
        if (!commit_valid(assets.buffer) || bytes < 32u || bytes > BETA_LCD_ASSET_CAPACITY) {
            next_recovery_slot();
            return true;
        }
        assets.recovery_crc = get32(assets.buffer + 8);
        assets.offset = (uint16_t)bytes;
        verify_begin();
        assets.part = RECOVER_BODY;
    } else {
        if (!verify_chunk(assets.offset, count)) {
            next_recovery_slot();
            return true;
        }
        if (assets.verify_offset != assets.offset) return true;
        if (verify_crc(assets.recovery_crc)) {
            if (assets.revision >= assets.recovery_newest) {
                assets.recovery_newest = (uint16_t)assets.revision;
                assets.protected_slot = assets.target;
            }
            if (assets.offset == BETA_LCD_ASSET_BYTES && assets.recovery_crc == BETA_LCD_ASSET_CRC &&
                assets.revision == BETA_LCD_ASSET_REVISION) assets.count = assets.target;
        }
        next_recovery_slot();
    }
    return true;
}

BetaNorResult beta_lcd_assets_read(uint32_t offset, uint8_t *out, unsigned count)
{
    if (!out || count == 0 || count > BETA_NOR_TRANSFER_BYTES ||
        offset >= BETA_LCD_ASSET_BYTES || count > BETA_LCD_ASSET_BYTES - offset) return BETA_NOR_RANGE;
    if (!beta_lcd_assets_ready()) return BETA_NOR_UNSUPPORTED;
    return read_runtime_chunk(slot_address(assets.active) + BETA_LCD_ASSET_HEADER_BYTES + offset,
                              out, count);
}

bool beta_lcd_assets_pending(void)
{
    return assets.phase != ASSET_IDLE;
}

static void finish(unsigned status, bool keep_session)
{
    const uint32_t previous = lock_interrupts();
    assets.phase = ASSET_IDLE;
    assets.task_started = false;
    assets.read_waiting = false;
    // Preserve an existing session only. A reset that already cleared tx or
    // session must never be undone by the completion of its old NOR packet.
    if (status != STATUS_OK || !keep_session || assets.cancelled || !assets.session || assets.tx == 0) {
        assets.session = false;
        assets.tx = 0;
    }
    assets.cancelled = false;
    restore_interrupts(previous);
    beta_lcd_assets_complete(status);
}

void beta_lcd_assets_end_session(void)
{
    const uint32_t previous = lock_interrupts();
    // Startup recovery reads committed resources, not this host's upload.
    // HELLO/lease end/USB reset must not cancel it or overwrite its borrowed
    // CRC word. Whole-chip maintenance cancels this read-only scan instead.
    if (assets.cold_retry) {
        assets.session = false;
        if (beta_nor_clear_locked()) assets.cancelled = true;
        restore_interrupts(previous);
        return;
    }
    assets.session = false;
    assets.tx = 0;
    assets.cancelled = beta_lcd_assets_pending();
    restore_interrupts(previous);
}

unsigned beta_lcd_assets_request(uint32_t tx, const uint8_t *body, unsigned size,
                                 uint8_t *out, unsigned *length)
{
    if (!body || !length || size < 2) return STATUS_FORMAT;
    *length = 0;
    if (body[0] != 1) return STATUS_UNSUPPORTED;
    const unsigned action = body[1];
    if (action == 0) {
        if (size != 4 || body[2] != 0 || body[3] != 0 || !out) return STATUS_FORMAT;
        out[0] = STATUS_OK; out[1] = 1;
        out[2] = beta_lcd_assets_ready(); out[3] = beta_lcd_assets_pending();
        put32(out + 4, BETA_LCD_ASSET_CRC);
        put32(out + 8, BETA_LCD_ASSET_BYTES);
        put32(out + 12, BETA_LCD_ASSET_REVISION);
        *length = 16;
        return STATUS_OK;
    }
    if (action > 4) return STATUS_UNSUPPORTED;
    if (assets.cold_retry || beta_lcd_assets_pending()) return STATUS_BUSY;
    if (action == 1) {
        if (size != 12 || body[2] != 0 || body[3] != 0) return STATUS_FORMAT;
        if (tx == 0 || assets.session) return tx == 0 ? STATUS_STALE : STATUS_BUSY;
        if (get32(body + 4) != BETA_LCD_ASSET_CRC || get32(body + 8) != BETA_LCD_ASSET_BYTES)
            return STATUS_RANGE;
        const unsigned protected_slot = beta_lcd_assets_ready() ? assets.active : assets.protected_slot;
        const unsigned target = protected_slot == 0 ||
            (protected_slot == SLOT_NONE && (assets.unverified_slots & 1u) != 0) ? 1u : 0u;
        if ((assets.unverified_slots & (1u << target)) != 0) return STATUS_BUSY;
        assets.tx = tx;
        assets.session = true;
        assets.cancelled = assets.task_started = false;
        assets.target = (uint8_t)target;
        assets.offset = assets.verify_offset = assets.waits = 0;
        assets.phase = ASSET_OWNER;
        return STATUS_PENDING;
    }
    if (!assets.session || tx == 0 || tx != assets.tx) return STATUS_STALE;
    if (action == 2) {
        if (size < 7 || body[4] == 0 || body[4] > 26 || size != 6u + body[4] || body[5] != 0)
            return STATUS_FORMAT;
        const unsigned offset = (unsigned)body[2] | (unsigned)body[3] << 8;
        if (offset != assets.offset || offset >= BETA_LCD_ASSET_BYTES ||
            body[4] > BETA_LCD_ASSET_BYTES - offset) return STATUS_RANGE;
        assets.count = body[4]; assets.part = 0;
        for (unsigned i = 0; i < assets.count; ++i) assets.buffer[i] = body[6 + i];
        assets.phase = ASSET_PROGRAM;
        return STATUS_PENDING;
    }
    if (size != 4 || body[2] != 0 || body[3] != 0) return STATUS_FORMAT;
    if (action == 4) {
        assets.session = false; assets.tx = 0;
        return STATUS_OK;
    }
    if (assets.offset != BETA_LCD_ASSET_BYTES) return STATUS_RANGE;
    verify_begin();
    assets.phase = ASSET_VERIFY;
    return STATUS_PENDING;
}

static unsigned status_from_nor(BetaNorResult result)
{
    return result == BETA_NOR_RANGE ? STATUS_RANGE :
           result == BETA_NOR_UNSUPPORTED ? STATUS_UNSUPPORTED : STATUS_IO;
}

static bool read_step(uint32_t address, unsigned count)
{
    const BetaNorResult result = read_runtime_chunk(address, assets.buffer, count);
    if (result == BETA_NOR_BUSY) {
        assets.read_waiting = true;
        if (++assets.waits >= MAX_READ_WAITS) finish(STATUS_IO, false);
        return false;
    }
    assets.read_waiting = false;
    assets.waits = 0;
    if (result != BETA_NOR_OK) { finish(status_from_nor(result), false); return false; }
    if (assets.cancelled) {
        finish(STATUS_OK, false);
        return false;
    }
    return true;
}

static bool mutation_step(BetaNorResult result)
{
    if (result == BETA_NOR_BUSY) return false;
    assets.task_started = false;
    if (result != BETA_NOR_OK) { finish(status_from_nor(result), false); return false; }
    return true;
}

static bool begin_mutation(void)
{
    // Accept the packet atomically with cancellation. SPI, NOR status/verify
    // and CRC all run after restoring interrupts; a reset drains only a
    // packet whose acceptance was already visible before that reset.
    const uint32_t previous = lock_interrupts();
    const bool accepted = assets.task_started || !assets.cancelled;
    if (accepted) assets.task_started = true;
    restore_interrupts(previous);
    if (!accepted) finish(STATUS_OK, false);
    return accepted;
}

static void reject_slot(void)
{
    // With no previous commit to protect, a foreign slot A may leave B usable.
    if (assets.protected_slot == SLOT_NONE && assets.target == 0 && (assets.unverified_slots & 2u) == 0) {
        assets.target = 1;
        assets.phase = ASSET_OWNER;
    } else finish(STATUS_IO, false);
}

static void prepare_seal(void)
{
    seal_bytes(assets.buffer);
    assets.phase = ASSET_SEAL;
}

void beta_lcd_assets_step(void)
{
    if (!beta_lcd_assets_pending()) return;
    const uint32_t address = slot_address(assets.target);
    if (assets.cancelled && !assets.task_started && !assets.read_waiting) {
        finish(STATUS_OK, false);
        return;
    }
    switch (assets.phase) {
    case ASSET_OWNER:
        if (!read_step(address + BETA_LCD_ASSET_SEAL_OFFSET, 8)) return;
        /* A complete seal owns all bytes in the inactive slot. A partial seal
           is recoverable only while every other byte is still erased. Never
           infer ownership from arbitrary data left by a torn sector erase. */
        if (seal_valid(assets.buffer)) assets.phase = ASSET_ERASE;
        else if (seal_compatible(assets.buffer)) {
            assets.verify_offset = 0;
            assets.phase = ASSET_BLANK;
        } else reject_slot();
        return;
    case ASSET_BLANK: {
        const unsigned count = verify_count(BETA_LCD_ASSET_SEAL_OFFSET);
        if (!read_step(address + assets.verify_offset, count)) return;
        for (unsigned i = 0; i < count; ++i) if (assets.buffer[i] != 0xFFu) {
            reject_slot();
            return;
        }
        assets.verify_offset += count;
        // The whole data area is erased and the partial seal is compatible.
        // Programming the remaining zero bits needs no erase or second scan.
        if (assets.verify_offset == BETA_LCD_ASSET_SEAL_OFFSET) prepare_seal();
        return;
    }
    case ASSET_ERASE:
        if (!begin_mutation()) return;
        if (!mutation_step(beta_nor_task_erase(address))) return;
        prepare_seal();
        return;
    case ASSET_SEAL:
        if (!begin_mutation()) return;
        if (!mutation_step(beta_nor_task_program(address + BETA_LCD_ASSET_SEAL_OFFSET, assets.buffer, 8))) return;
        finish(STATUS_OK, true);
        return;
    case ASSET_PROGRAM: {
        const uint32_t destination = address + BETA_LCD_ASSET_HEADER_BYTES + assets.offset + assets.part;
        unsigned count = assets.count - assets.part;
        const unsigned remaining = BETA_NOR_PAGE_BYTES - (destination & (BETA_NOR_PAGE_BYTES - 1u));
        if (count > remaining) count = remaining;
        if (!begin_mutation()) return;
        if (!mutation_step(beta_nor_task_program(destination, assets.buffer + assets.part, count))) return;
        assets.part += count;
        if (assets.cancelled) finish(STATUS_OK, false);
        else if (assets.part == assets.count) {
            assets.offset += assets.count;
            finish(STATUS_OK, true);
        }
        return;
    }
    case ASSET_VERIFY: {
        const unsigned count = verify_count(BETA_LCD_ASSET_BYTES);
        if (!read_step(address + BETA_LCD_ASSET_HEADER_BYTES + assets.verify_offset, count)) return;
        if (!verify_chunk(BETA_LCD_ASSET_BYTES, count) || assets.revision != BETA_LCD_ASSET_REVISION) {
            finish(STATUS_FORMAT, false);
            return;
        }
        if (assets.verify_offset != BETA_LCD_ASSET_BYTES) return;
        if (!verify_crc(BETA_LCD_ASSET_CRC)) {
            finish(STATUS_IO, false);
            return;
        }
        commit_bytes(assets.buffer);
        assets.phase = ASSET_COMMIT;
        return;
    }
    case ASSET_COMMIT:
        if (!begin_mutation()) return;
        if (!mutation_step(beta_nor_task_program(address, assets.buffer, BETA_LCD_ASSET_HEADER_BYTES))) return;
        // The NOR task has already read and compared the entire commit header.
        // Even if the session ended while this packet drained, it is durable.
        assets.active = assets.protected_slot = assets.target;
        finish(STATUS_OK, false);
        beta_lcd_assets_changed();
        return;
    default:
        finish(STATUS_IO, false);
        return;
    }
}
