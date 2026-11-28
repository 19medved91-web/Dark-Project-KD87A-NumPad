#include "nor_bus.h"
#include "lcd_theme.h"
#include "nor_clear.h"
#include "sram_layout.h"
#include "lcd_frame.h"

#define REG(address) (*(volatile uint32_t *)(uintptr_t)(address))
#define SPI1(offset) REG(UINT32_C(0x40058000) + (offset))
#define GPIO0(offset) REG(UINT32_C(0x40044000) + (offset))
#define NOR_STATE_END 0x20007D40u
#define NO_ADDRESS UINT32_MAX

enum {
    OWNER_NONE,
    OWNER_NOR,
    GPIO_CS = 1u << 13,
    CLOCK_SPI0 = 1u << 12,
    CLOCK_SPI1 = 1u << 13,
    IRQ_SPI1 = 1u << 7,
    SPI_FIFO_MASK = 0x1F,
    SPI_FIFO_IDLE = 0x05,
    SPI_FIFO_RESET = 0xC0,
    SPI_BUSY = 1u << 4,
    SPI_RX_EMPTY = 1u << 2,
    SPI_RX_THRESHOLD = 1u << 6,
    SPI_RX_FOUR_BYTES = 3u << 15,
    SPI_TX_FULL = 1u << 1,
    SPI_RX_OVERFLOW = 1u,
    SPI_POLL_BUDGET = 96,
    SR2_LEGACY_WRITE_BLOCKERS = 0xC4,
    SR2_PUYA_CMP_OR_SUSPEND = 0xC0,
    // RDID bytes 85 20 18, stored low byte first by beta_nor_probe().
    JEDEC_PY25Q128HA = 0x182085,
};

typedef struct {
    volatile uint8_t owner;
    uint8_t sr1;
    bool status_known, identified, protection_clear, mutation_pending;
    volatile uint32_t jedec;
} NorBusState;

#define bus (*(NorBusState *)(uintptr_t)BETA_NOR_STATE_ADDRESS)

_Static_assert(BETA_NOR_STATE_ADDRESS >= BETA_RGB_CONTROL_ADDRESS &&
               BETA_NOR_STATE_ADDRESS + sizeof(NorBusState) <= BETA_GAME_TRACE_ADDRESS &&
               BETA_GAME_TRACE_ADDRESS + sizeof(uint32_t) == NOR_STATE_END &&
               NOR_STATE_END <= BETA_SRAM_END,
               "NOR transport state exceeds the reserved SRAM");
_Static_assert(BETA_NOR_START % BETA_NOR_SECTOR_BYTES == 0 &&
                BETA_NOR_END % BETA_NOR_SECTOR_BYTES == 0 &&
                BETA_SETTINGS_END == BETA_NOR_END && BETA_NOR_END <= BETA_NOR_CHIP_BYTES,
               "NOR partition must fit the 24-bit sector map");
_Static_assert(BETA_NOR_THEME_EXPANSION_START % BETA_NOR_BLOCK_BYTES == 0 &&
                BETA_NOR_THEME_EXPANSION_END % BETA_NOR_BLOCK_BYTES == 0 &&
               BETA_NOR_THEME_EXPANSION_END < BETA_NOR_START,
                "Theme expansion must retain block alignment and stay outside system storage");
_Static_assert(BETA_NOR_LEGACY_HEADER_BYTES <= BETA_NOR_TRANSFER_BYTES,
               "Legacy header must fit one NOR read");
_Static_assert(BETA_NOR_THEME_EXPANSION_END == BETA_NOR_MACRO_START &&
                BETA_NOR_MACRO_END - BETA_NOR_MACRO_START == 0x80000 &&
                BETA_NOR_MACRO_END == BETA_NOR_GAME_START &&
                BETA_NOR_GAME_ASSETS_END <= BETA_NOR_LEGACY_HEADER_ADDRESS &&
                BETA_NOR_LEGACY_HEADER_ADDRESS + BETA_NOR_LEGACY_HEADER_BYTES <= BETA_NOR_START,
                "GMS theme, macro, game, legacy header and system ranges overlap");

static bool foreground(void)
{
    uint32_t ipsr;
    __asm volatile("mrs %0, ipsr" : "=r"(ipsr));
    return ipsr == 0;
}

static uint32_t lock_interrupts(void)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    return mask;
}

static void restore_interrupts(uint32_t mask)
{
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
}

void beta_nor_bus_init(void)
{
    bus = (NorBusState){0};
    beta_nor_clear_init();
}

static bool acquire(void)
{
    const uint32_t mask = lock_interrupts();
    const bool free = bus.owner == OWNER_NONE;
    if (free) {
        bus.owner = OWNER_NOR;
    }
    restore_interrupts(mask);
    return free;
}

static bool native_bus_configured(void)
{
    const uint32_t clocks = REG(UINT32_C(0x4005E000));
    if ((clocks & CLOCK_SPI1) == 0 ||
        ((clocks & CLOCK_SPI0) != 0 && (REG(UINT32_C(0x4001C024)) & 1u) != 0) ||
        (REG(UINT32_C(0xE000E100)) & IRQ_SPI1) != 0 ||
        (GPIO0(0) & GPIO_CS) == 0) {
        return false;
    }
    // Reuse stock 0x1249C. Ignore its write to reserved CTRL0 bit 5.
    // Keep the stock FIFO, clock divider, GPIO modes and interrupt registers.
    return (SPI1(0) & ~UINT32_C(0x20)) == UINT32_C(0x00040701) &&
           SPI1(4) == 0 && SPI1(8) == 0 && SPI1(0x20) == 1u;
}

static bool native_bus_idle(void)
{
    return native_bus_configured() && (SPI1(0x0C) & SPI_FIFO_MASK) == SPI_FIFO_IDLE;
}

static void reset_spi1_fault(void)
{
    // The NOR owner holds the bus and CS is high. Reset only the controller.
    // The external chip may still have accepted a command at the CS edge.
    SPI1(0) = (SPI1(0) & ~UINT32_C(0x20)) | SPI_FIFO_RESET;
    SPI1(0x18) = SPI_RX_OVERFLOW;
    __asm volatile("dsb" ::: "memory");
    bus.status_known = false;
}

static bool claim(void)
{
    return foreground() && bus.owner == OWNER_NONE && native_bus_idle() && acquire();
}

bool beta_nor_claim(void)
{
    return !beta_nor_clear_locked() && claim();
}

bool beta_nor_game_read_claim(void)
{
    if (!bus.mutation_pending && beta_nor_claim()) {
        if (bus.status_known && bus.identified) return true;
        beta_nor_release();
    }
    // A leftover receipt can prevent the normal idle check from acquiring
    // SPI1. Clear only a configured, unowned controller with NOR CS high.
    if (foreground() && !beta_nor_clear_locked() && bus.owner == OWNER_NONE &&
        !bus.mutation_pending && native_bus_configured() &&
        (SPI1(0x0C) & SPI_FIFO_MASK) != SPI_FIFO_IDLE && acquire()) {
        reset_spi1_fault();
        beta_nor_release();
    }
    return false;
}

bool beta_nor_clear_claim(void)
{
    return beta_nor_clear_active() && claim();
}

bool beta_nor_owned(void)
{
    return bus.owner == OWNER_NOR;
}

void beta_nor_release(void)
{
    if (foreground() && beta_nor_owned() && !bus.mutation_pending) {
        bus.owner = OWNER_NONE;
    }
}

static bool exchange(uint8_t send, uint8_t *received, unsigned *budget)
{
    if (*budget == 0) {
        return false;
    }
    SPI1(0x1C) = send;
    do {
        --*budget;
        const uint32_t status = SPI1(0x0C);
        if ((status & (SPI_BUSY | SPI_RX_EMPTY)) == 0) {
            *received = (uint8_t)SPI1(0x1C);
            return (SPI1(0x14) & SPI_RX_OVERFLOW) == 0 &&
                   (SPI1(0x0C) & SPI_FIFO_MASK) == SPI_FIFO_IDLE;
        }
    } while (*budget != 0);
    return false;
}

void beta_nor_lcd_read_release(void)
{
    const uint32_t mask = lock_interrupts();
    if (beta_nor_owned() && !bus.mutation_pending) {
        bus.status_known = false;
        bus.owner = OWNER_NONE;
    }
    restore_interrupts(mask);
}

static bool lcd_exchange_owned(uint8_t send, unsigned *budget, uint32_t generation)
{
    const uint32_t mask = lock_interrupts();
    const bool owned = beta_lcd_frame_read_owned(generation);
    if (owned && *budget != 0) SPI1(0x1C) = send;
    restore_interrupts(mask);
    if (!owned || *budget == 0) return false;
    do {
        if (!beta_lcd_frame_read_owned(generation)) return false;
        --*budget;
        const uint32_t status = SPI1(0x0C);
        if ((status & (SPI_BUSY | SPI_RX_EMPTY)) == 0) {
            const uint32_t read_mask = lock_interrupts();
            const bool still_owned = beta_lcd_frame_read_owned(generation);
            if (still_owned) (void)SPI1(0x1C);
            restore_interrupts(read_mask);
            return still_owned && (SPI1(0x14) & SPI_RX_OVERFLOW) == 0 &&
                   (SPI1(0x0C) & SPI_FIFO_MASK) == SPI_FIFO_IDLE;
        }
    } while (*budget != 0);
    return false;
}

BetaNorResult beta_nor_lcd_read_begin(uint32_t address, unsigned count, uint32_t generation)
{
    if (count == 0 || (count & 1u) != 0 || count > 240u * 135u * 2u || !beta_nor_range(address, count, true))
        return BETA_NOR_RANGE;
    if (!foreground() || !beta_lcd_frame_read_owned(generation) || !beta_nor_owned() ||
        !native_bus_configured() || !bus.status_known || bus.mutation_pending) return BETA_NOR_BUSY;
    if (!bus.identified) return BETA_NOR_UNSUPPORTED;
    if ((SPI1(0x0C) & SPI_FIFO_MASK) != SPI_FIFO_IDLE ||
        (SPI1(0x14) & SPI_RX_OVERFLOW) != 0) {
        const uint32_t mask = lock_interrupts();
        const bool owned = beta_lcd_frame_read_owned(generation);
        if (owned) reset_spi1_fault();
        restore_interrupts(mask);
        return owned ? BETA_NOR_IO : BETA_NOR_BUSY;
    }
    const uint32_t mask = lock_interrupts();
    if (!beta_lcd_frame_read_owned(generation)) { restore_interrupts(mask); return BETA_NOR_BUSY; }
    GPIO0(0x28) = GPIO_CS;
    __asm volatile("dsb" ::: "memory");
    restore_interrupts(mask);
    unsigned budget = SPI_POLL_BUDGET;
    // Only the four command/address responses are consumed here. Pixel data
    // remains in the external Flash until the DMA engine starts clocking it.
    const bool ready = lcd_exchange_owned(0x03u, &budget, generation) &&
        lcd_exchange_owned((uint8_t)(address >> 16), &budget, generation) &&
        lcd_exchange_owned((uint8_t)(address >> 8), &budget, generation) &&
        lcd_exchange_owned((uint8_t)address, &budget, generation);
    if (!beta_lcd_frame_read_owned(generation)) return BETA_NOR_BUSY;
    if (ready) return BETA_NOR_OK;
    const uint32_t failed = lock_interrupts();
    const bool owned = beta_lcd_frame_read_owned(generation);
    if (owned) {
        GPIO0(0x24) = GPIO_CS;
        reset_spi1_fault();
    }
    restore_interrupts(failed);
    return owned ? BETA_NOR_IO : BETA_NOR_BUSY;
}

BetaNorResult beta_nor_lcd_read_next_owned(uint32_t address, unsigned count, uint32_t generation)
{
    uint32_t exception;
    __asm volatile("mrs %0, ipsr" : "=r"(exception));
    if (count == 0 || (count & 1u) != 0 || count > 240u * 135u * 2u ||
        !beta_nor_range(address, count, true)) return BETA_NOR_RANGE;
    if (exception != 22u || !beta_lcd_frame_chain_owned(generation) || !beta_nor_owned() ||
        !bus.status_known || bus.mutation_pending || !bus.identified) return BETA_NOR_BUSY;

    // DMATC counts source bytes, not the destination's final wire bit. Keep
    // LCD CS/DC/DL intact and drain both controllers before a new source READ.
    bool idle = false;
    for (unsigned budget = SPI_POLL_BUDGET; budget != 0; --budget) {
        if (!beta_lcd_frame_chain_owned(generation)) return BETA_NOR_BUSY;
        if ((REG(0x4001C024u) & 1u) == 0 &&
            (REG(0x4001C00Cu) & (SPI_BUSY | 1u)) == 1u &&
            (SPI1(0x0C) & (SPI_BUSY | 1u)) == 1u) { idle = true; break; }
    }
    if (!beta_lcd_frame_chain_owned(generation)) return BETA_NOR_BUSY;
    if (!idle || (SPI1(0x14) & SPI_RX_OVERFLOW) != 0) return BETA_NOR_IO;

    const uint32_t mask = lock_interrupts();
    if (!beta_lcd_frame_chain_owned(generation)) { restore_interrupts(mask); return BETA_NOR_BUSY; }
    GPIO0(0x24) = GPIO_CS;
    // Never reset SPI0 here: its pixel cursor/window belongs to the frame.
    SPI1(0) = (SPI1(0) & ~UINT32_C(0x20)) | SPI_FIFO_RESET;
    SPI1(0x18) = 0x3Fu;
    __asm volatile("dsb" ::: "memory");
    GPIO0(0x28) = GPIO_CS;
    restore_interrupts(mask);
    unsigned budget = SPI_POLL_BUDGET;
    const bool ok = lcd_exchange_owned(0x03u, &budget, generation) &&
        lcd_exchange_owned((uint8_t)(address >> 16), &budget, generation) &&
        lcd_exchange_owned((uint8_t)(address >> 8), &budget, generation) &&
        lcd_exchange_owned((uint8_t)address, &budget, generation);
    if (!beta_lcd_frame_chain_owned(generation)) return BETA_NOR_BUSY;
    if (ok) return BETA_NOR_OK;
    const uint32_t failed = lock_interrupts();
    const bool owned = beta_lcd_frame_chain_owned(generation);
    if (owned) {
        GPIO0(0x24) = GPIO_CS;
        reset_spi1_fault();
    }
    restore_interrupts(failed);
    return owned ? BETA_NOR_IO : BETA_NOR_BUSY;
}

static inline __attribute__((always_inline)) BetaNorResult transfer_bytes(
    uint8_t command, uint32_t address, const uint8_t *tx, uint8_t *out, unsigned count,
    const uint8_t *expected, bool *erased)
{
    if (!foreground() || !beta_nor_owned() || !native_bus_configured()) {
        return BETA_NOR_BUSY;
    }
    if ((SPI1(0x0C) & SPI_FIFO_MASK) != SPI_FIFO_IDLE ||
        (SPI1(0x14) & SPI_RX_OVERFLOW) != 0) {
        reset_spi1_fault();
        return BETA_NOR_IO;
    }
    const unsigned blocks = (count + BETA_NOR_TRANSFER_BYTES - 1u) / BETA_NOR_TRANSFER_BYTES;
    unsigned budget = SPI_POLL_BUDGET * (blocks == 0 ? 1u : blocks);
    uint8_t received;
    GPIO0(0x28) = GPIO_CS;
    __asm volatile("dsb" ::: "memory");
    bool ok = exchange(command, &received, &budget);
    if (ok && address != NO_ADDRESS) {
        ok = exchange((uint8_t)(address >> 16), &received, &budget) &&
             exchange((uint8_t)(address >> 8), &received, &budget) &&
             exchange((uint8_t)address, &received, &budget);
    }
    bool matched = true;
    if (expected != 0 || erased != 0) {
        for (unsigned i = 0; i < count && ok; ++i) {
            ok = exchange(0, &received, &budget);
            if (ok && received != (erased != 0 ? UINT8_MAX : expected[i])) {
                matched = false;
                break;
            }
        }
    } else {
        for (unsigned i = 0; i < count && ok; ++i) {
            ok = exchange(tx != 0 ? tx[i] : 0, &received, &budget);
            if (ok && out != 0) {
                out[i] = received;
            }
        }
    }
    GPIO0(0x24) = GPIO_CS;
    __asm volatile("dsb" ::: "memory");
    if (!ok) {
        reset_spi1_fault();
        return BETA_NOR_IO;
    }
    if (erased != 0) {
        *erased = matched;
        return BETA_NOR_OK;
    }
    return matched ? BETA_NOR_OK : BETA_NOR_IO;
}

static BetaNorResult transfer(uint8_t command, uint32_t address, const uint8_t *tx,
                              uint8_t *out, unsigned count, const uint8_t *expected, bool *erased)
{
    return transfer_bytes(command, address, tx, out, count, expected, erased);
}

BetaNorResult beta_nor_status_register(unsigned index, uint8_t *status)
{
    if (status == 0 || index < 1 || index > 3) {
        return BETA_NOR_RANGE;
    }
    static const uint8_t command[3] = {0x05, 0x35, 0x15};
    uint8_t value;
    const BetaNorResult result = transfer(command[index - 1], NO_ADDRESS, 0, &value, 1, 0, 0);
    if (result != BETA_NOR_OK) {
        if (result == BETA_NOR_IO && index == 1) {
            bus.status_known = false;
        }
        return result;
    }
    if (index == 1) {
        if (value == UINT8_MAX) {
            bus.status_known = false;
            return BETA_NOR_IO;
        }
        bus.sr1 = value;
        bus.status_known = true;
        bus.mutation_pending = (value & (BETA_NOR_WIP | BETA_NOR_WEL)) != 0;
    } else if (index == 2) {
        // On this PUYA, bit 2 records a past program/erase failure. The chip
        // permits a new operation; the writer still verifies its result.
        const uint8_t blockers = bus.jedec == JEDEC_PY25Q128HA ?
            SR2_PUYA_CMP_OR_SUSPEND : SR2_LEGACY_WRITE_BLOCKERS;
        bus.protection_clear = (value & blockers) == 0;
    }
    *status = value;
    return BETA_NOR_OK;
}

BetaNorResult beta_nor_status(uint8_t *status)
{
    return beta_nor_status_register(1, status);
}

uint32_t beta_nor_cached_jedec(void)
{
    return bus.jedec;
}

BetaNorResult beta_nor_probe(void)
{
    if (!beta_nor_owned() || !bus.status_known || (bus.sr1 & BETA_NOR_WIP) != 0) {
        return BETA_NOR_BUSY;
    }
    uint8_t id[3];
    const BetaNorResult result = transfer(0x9F, NO_ADDRESS, 0, id, sizeof(id), 0, 0);
    if (result != BETA_NOR_OK) {
        return result;
    }
    bus.jedec = (uint32_t)id[0] | (uint32_t)id[1] << 8 | (uint32_t)id[2] << 16;
    // The existing layout needs 16 MiB, including PUYA PY25Q128HA (85 20 18).
    bus.identified = id[2] == 0x18;
    bus.protection_clear = false;
    return bus.identified ? BETA_NOR_OK : BETA_NOR_UNSUPPORTED;
}

static BetaNorResult mutation(uint8_t command, uint32_t address, const uint8_t *data, unsigned count)
{
    const BetaNorResult result = transfer(command, address, data, 0, count, 0, 0);
    if (result != BETA_NOR_BUSY) {
        // A failed wire transaction can still have been accepted at CS high.
        bus.mutation_pending = true;
        bus.status_known = false;
    }
    return result;
}

static BetaNorResult write_ready(uint8_t expected)
{
    if (!beta_nor_owned() || !bus.status_known || (bus.sr1 & BETA_NOR_WIP) != 0) {
        return BETA_NOR_BUSY;
    }
    return bus.identified && bus.protection_clear && bus.sr1 == expected ?
           BETA_NOR_OK : BETA_NOR_UNSUPPORTED;
}

BetaNorResult beta_nor_write_enable(void)
{
    const BetaNorResult result = write_ready(0);
    return result == BETA_NOR_OK ? mutation(0x06, NO_ADDRESS, 0, 0) : result;
}

BetaNorResult beta_nor_write_disable(void)
{
    if (!beta_nor_owned() || !bus.status_known || (bus.sr1 & BETA_NOR_WIP) != 0) {
        return BETA_NOR_BUSY;
    }
    if (!bus.identified) {
        return BETA_NOR_UNSUPPORTED;
    }
    return (bus.sr1 & BETA_NOR_WEL) != 0 ? mutation(0x04, NO_ADDRESS, 0, 0) : BETA_NOR_OK;
}

bool beta_nor_range(uint32_t address, unsigned count, bool theme)
{
    return count != 0 &&
           ((address >= BETA_NOR_START && address < BETA_NOR_END && count <= BETA_NOR_END - address) ||
            (address >= BETA_NOR_MACRO_START && address < BETA_NOR_MACRO_END && count <= BETA_NOR_MACRO_END-address) ||
            (address >= BETA_NOR_GAME_START && address < BETA_NOR_GAME_ASSETS_END &&
             count <= BETA_NOR_GAME_ASSETS_END-address) ||
            (theme && address >= BETA_NOR_THEME_EXPANSION_START && address < BETA_NOR_THEME_EXPANSION_END &&
             count <= BETA_NOR_THEME_EXPANSION_END - address));
}

static __attribute__((noinline)) BetaNorResult read_status(void)
{
    if (!beta_nor_owned() || !bus.status_known || bus.mutation_pending) {
        return BETA_NOR_BUSY;
    }
    return bus.identified ? BETA_NOR_OK : BETA_NOR_UNSUPPORTED;
}

static BetaNorResult read(uint32_t address, uint8_t *out, unsigned count, const uint8_t *expected, bool *erased)
{
    const BetaNorResult status = read_status();
    return status == BETA_NOR_OK ? transfer(0x03, address, 0, out, count, expected, erased) : status;
}

BetaNorResult beta_nor_read(uint32_t address, uint8_t *out, unsigned count)
{
    if (out == 0 || count > BETA_NOR_TRANSFER_BYTES || !beta_nor_range(address, count, true)) {
        return BETA_NOR_RANGE;
    }
    return read(address, out, count, 0, 0);
}

static __attribute__((noinline)) bool game_payload_range(uint32_t address, unsigned count)
{
    const unsigned within = address & (BETA_NOR_SECTOR_BYTES - 1u);
    const unsigned payload = BETA_NOR_SECTOR_BYTES - BETA_NOR_GAME_ASSET_TRAILER_BYTES;
    return count != 0 && address >= BETA_NOR_GAME_SAVE_END && address < BETA_NOR_GAME_ASSETS_END &&
           within < payload && count <= payload - within;
}

BetaNorResult beta_nor_read_game_assets(uint32_t address, uint8_t *out, unsigned count)
{
    if (!out || !game_payload_range(address, count)) return BETA_NOR_RANGE;
    if (!foreground() || !beta_nor_owned() || !bus.status_known || bus.mutation_pending ||
        !native_bus_configured()) return BETA_NOR_BUSY;
    if (!bus.identified) return BETA_NOR_UNSUPPORTED;
    if ((SPI1(0x0C) & SPI_FIFO_MASK) != SPI_FIFO_IDLE ||
        (SPI1(0x14) & SPI_RX_OVERFLOW) != 0) {
        reset_spi1_fault();
        return BETA_NOR_IO;
    }
    const bool burst = count >= 32u;
    const uint32_t ctrl = burst ? SPI1(0) & ~UINT32_C(0x20) : 0;
    if (burst) SPI1(0) = ctrl | SPI_RX_FOUR_BYTES | SPI_FIFO_RESET;
    GPIO0(0x28) = GPIO_CS;
    __asm volatile("dsb" ::: "memory");
    SPI1(0x1C) = 0x03u;
    SPI1(0x1C) = (uint8_t)(address >> 16);
    SPI1(0x1C) = (uint8_t)(address >> 8);
    SPI1(0x1C) = (uint8_t)address;
    unsigned queued = count < 4u ? count : 4u;
    for (unsigned i = 0; i < queued; ++i) SPI1(0x1C) = 0;

    // The four command receipts use the same FIFO as data. Reading one
    // receipt allows one refill, so the eight-word FIFO cannot overflow.
    bool complete = true;
    for (unsigned header = 0; header < 4u; ++header) {
        unsigned budget = SPI_POLL_BUDGET;
        while ((SPI1(0x0C) & SPI_RX_EMPTY) != 0 && --budget) {}
        if (!budget) { complete = false; break; }
        (void)SPI1(0x1C);
        if (queued < count) {
            SPI1(0x1C) = 0;
            ++queued;
        }
    }
    if (complete) {
        unsigned refill = count - queued;
        // Four available receipts free four entries before each refill.
        if (burst) {
            for (; refill >= 4u; refill -= 4u, out += 4) {
                unsigned budget = SPI_POLL_BUDGET;
                while ((SPI1(0x0C) & SPI_RX_THRESHOLD) == 0 && --budget) {}
                if (!budget) break; // Fall back to the existing single-receipt loop.
                out[0] = (uint8_t)SPI1(0x1C);
                out[1] = (uint8_t)SPI1(0x1C);
                out[2] = (uint8_t)SPI1(0x1C);
                out[3] = (uint8_t)SPI1(0x1C);
                SPI1(0x1C) = 0;
                SPI1(0x1C) = 0;
                SPI1(0x1C) = 0;
                SPI1(0x1C) = 0;
            }
        }
        for (; complete && refill != 0; --refill) {
            unsigned budget = SPI_POLL_BUDGET;
            while ((SPI1(0x0C) & SPI_RX_EMPTY) != 0 && --budget) {}
            if (!budget) { complete = false; break; }
            *out++ = (uint8_t)SPI1(0x1C);
            SPI1(0x1C) = 0;
        }
        for (; complete && queued != 0; --queued) {
            unsigned budget = SPI_POLL_BUDGET;
            while ((SPI1(0x0C) & SPI_RX_EMPTY) != 0 && --budget) {}
            if (!budget) { complete = false; break; }
            *out++ = (uint8_t)SPI1(0x1C);
        }
    }
    if (complete) {
        unsigned budget = SPI_POLL_BUDGET;
        while ((SPI1(0x0C) & SPI_FIFO_MASK) != SPI_FIFO_IDLE && --budget) {}
        complete = budget != 0 && (SPI1(0x14) & SPI_RX_OVERFLOW) == 0;
    }
    GPIO0(0x24) = GPIO_CS;
    __asm volatile("dsb" ::: "memory");
    if (burst) {
        SPI1(0) = ctrl | SPI_FIFO_RESET;
        if (!complete) {
            SPI1(0x18) = SPI_RX_OVERFLOW;
            bus.status_known = false;
        }
        __asm volatile("dsb" ::: "memory");
    } else if (!complete) {
        reset_spi1_fault();
    }
    if (complete) return BETA_NOR_OK;
    return BETA_NOR_IO;
}

static bool theme_range(uint32_t address, unsigned count, bool metadata)
{
    const unsigned head = metadata ? BETA_THEME_OWNER_SECTOR : BETA_THEME_SLOT_START + 32u;
    const unsigned extension = BETA_NOR_THEME_EXPANSION_START + (metadata ? 0u : BETA_NOR_SECTOR_BYTES);
    return (address >= head && address < BETA_THEME_SLOT_END &&
            count <= BETA_THEME_SLOT_END - address) ||
           (address >= extension && address < BETA_NOR_THEME_EXPANSION_END &&
            count <= BETA_NOR_THEME_EXPANSION_END - address);
}

BetaNorResult beta_nor_read_theme_burst(uint32_t address, uint8_t *out, unsigned count)
{
    if (!out || count == 0 || count > BETA_NOR_THEME_INSTALL_BURST_BYTES ||
        !theme_range(address, count, true)) return BETA_NOR_RANGE;
    return read(address, out, count, 0, 0);
}

BetaNorResult beta_nor_verify_theme_page(uint32_t address, const uint8_t *expected, unsigned count)
{
    if (!expected || count == 0 || count > BETA_NOR_PAGE_BYTES - (address & (BETA_NOR_PAGE_BYTES - 1u)) ||
        !theme_range(address, count, false)) return BETA_NOR_RANGE;
    // Compare during the bounded read, without staging another page in SRAM.
    return read(address, 0, count, expected, 0);
}

BetaNorResult beta_nor_check_theme_erased(uint32_t address, unsigned count, bool *erased)
{
    if (!erased || count == 0 || count > BETA_NOR_THEME_VERIFY_BYTES ||
        count > BETA_NOR_SECTOR_BYTES - (address & (BETA_NOR_SECTOR_BYTES - 1u)) ||
        !theme_range(address, count, true)) return BETA_NOR_RANGE;
    return read(address, 0, count, 0, erased);
}

BetaNorResult beta_nor_read_legacy_header(uint8_t out[BETA_NOR_LEGACY_HEADER_BYTES])
{
    return out != 0 ? read(BETA_NOR_LEGACY_HEADER_ADDRESS, out, BETA_NOR_LEGACY_HEADER_BYTES, 0, 0) :
           BETA_NOR_RANGE;
}

static BetaNorResult program(uint32_t address, const uint8_t *data, unsigned count, bool theme)
{
    if (beta_nor_clear_locked()) return BETA_NOR_BUSY;
    if (data == 0 || !beta_nor_range(address, count, theme) ||
        count > BETA_NOR_PAGE_BYTES - (address & (BETA_NOR_PAGE_BYTES - 1))) {
        return BETA_NOR_RANGE;
    }
    const BetaNorResult result = write_ready(BETA_NOR_WEL);
    return result == BETA_NOR_OK ? mutation(0x02, address, data, count) : result;
}

BetaNorResult beta_nor_program(uint32_t address, const uint8_t *data, unsigned count, bool theme)
{
    if (count > BETA_NOR_TRANSFER_BYTES) return BETA_NOR_RANGE;
    return program(address, data, count, theme);
}

BetaNorResult beta_nor_program_theme_page(uint32_t address, const uint8_t *data, unsigned count)
{
    return theme_range(address, count, false) ? program(address, data, count, true) : BETA_NOR_RANGE;
}

BetaNorResult beta_nor_erase(uint32_t address, bool theme)
{
    if (beta_nor_clear_locked()) return BETA_NOR_BUSY;
    if (address % BETA_NOR_SECTOR_BYTES != 0 || !beta_nor_range(address, BETA_NOR_SECTOR_BYTES, theme)) {
        return BETA_NOR_RANGE;
    }
    const BetaNorResult result = write_ready(BETA_NOR_WEL);
    return result == BETA_NOR_OK ? mutation(0x20, address, 0, 0) : result;
}

BetaNorResult beta_nor_erase_theme_block(uint32_t address)
{
    if (beta_nor_clear_locked()) return BETA_NOR_BUSY;
    if ((address & (BETA_NOR_BLOCK_BYTES - 1u)) != 0 ||
        !theme_range(address, BETA_NOR_BLOCK_BYTES, false)) return BETA_NOR_RANGE;
    const BetaNorResult result = write_ready(BETA_NOR_WEL);
    return result == BETA_NOR_OK ? mutation(0xD8, address, 0, 0) : result;
}

BetaNorResult beta_nor_clear_chip(void)
{
    if (!beta_nor_clear_active()) return BETA_NOR_UNSUPPORTED;
    const BetaNorResult result = write_ready(BETA_NOR_WEL);
    return result == BETA_NOR_OK ? mutation(0xC7, NO_ADDRESS, 0, 0) : result;
}

BetaNorResult beta_nor_clear_block(uint32_t address)
{
    if (!beta_nor_clear_active()) return BETA_NOR_UNSUPPORTED;
    if ((address & (BETA_NOR_BLOCK_BYTES - 1u)) != 0 || address >= BETA_NOR_CHIP_BYTES)
        return BETA_NOR_RANGE;
    const BetaNorResult result = write_ready(BETA_NOR_WEL);
    return result == BETA_NOR_OK ? mutation(0xD8, address, 0, 0) : result;
}

BetaNorResult beta_nor_clear_verify_erased(uint32_t address, unsigned count, bool *erased)
{
    if (!beta_nor_clear_active()) return BETA_NOR_UNSUPPORTED;
    if (!erased || count == 0 || count > BETA_NOR_CLEAR_VERIFY_BYTES ||
        address >= BETA_NOR_CHIP_BYTES || count > BETA_NOR_CHIP_BYTES - address)
        return BETA_NOR_RANGE;
    return read(address, 0, count, 0, erased);
}
