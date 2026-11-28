#include "lcd_frame.h"
#include "game_runtime.h"
#include "rgb_control.h"
#include "external_layout.h"
#include "sram_layout.h"

#define REG(a) (*(volatile uint32_t *)(uintptr_t)(a))
#define BYTE(a) (*(volatile uint8_t *)(uintptr_t)(a))
#define SPI0(o) REG(0x4001C000u + (o))
#define SPI1(o) REG(0x40058000u + (o))
#define LCD_READY BYTE(0x20000241u)
#define LCD_TIMEOUT BYTE(0x20000242u)
#define LCD_CS_HIGH() (REG(0x40046024u) = (1u << 8))
#define LCD_CS_LOW() (REG(0x40046028u) = (1u << 8))
#define LCD_DATA() (REG(0x4004A024u) = (1u << 14))
#define LCD_COMMAND() (REG(0x4004A028u) = (1u << 14))
#define NOR_CS_HIGH() (REG(0x40044024u) = (1u << 13))

enum {
    OWNER_NONE, OWNER_CPU, OWNER_FRAME,
    GAME_HISTORY = 2, GAME_SOLID_WORDS = 3,
    PHASE_IDLE = 0, PHASE_SETUP, PHASE_RUN, PHASE_DRAIN,
    WIDTH = 240, HEIGHT = 135, BLOCK_BYTES = 512, MAX_REFS = 127,
    RX_THRESHOLD_READY = 1u << 6, SPI_BUSY = 1u << 4,
    RX_EMPTY = 1u << 2, TX_FULL = 1u << 1, TX_EMPTY = 1u,
    RX_OVERFLOW = 1u, DMA_TC = 1u << 5, DMA_ENABLE = 1u,
    IRQ_BIT = 1u << 6, FIFO_RESET = 0xC0u,
    DL_MASK = 0xF00u, DL_BYTE = 0x700u, DL_PIXEL = 0xF00u, GAME_FIFO_WORDS = 8,
    RX_THRESHOLD_SHIFT = 15, RX_THRESHOLD_MASK = 7u << RX_THRESHOLD_SHIFT,
    GAME_REFILL_WORDS = 4, GAME_RX_THRESHOLD = (GAME_REFILL_WORDS - 1u) << RX_THRESHOLD_SHIFT,
    RESERVED_CTRL0 = 0x20u, POLL_LIMIT = 96, FRAME_TIMEOUT_MS = 128,
};

/* One LCD writer. All fields shared with the completion interrupt are volatile.
   DMA byte accounting and CPU-window caching are separate; a CPU span cannot
   acknowledge or overwrite the completion receipt of an asynchronous frame. */
typedef struct {
    uint32_t generation, started, interrupts;
    union {
        struct { uint32_t pool, pool_bytes, zero, total, submitted, completed; };
        struct { uint32_t solid_rows[GAME_SOLID_WORDS]; uint16_t solid_color; };
    };
    uint16_t refs, cursor, in_flight, cpu_left;
    uint8_t owner, phase, dictionary, result;
    uint8_t cache_valid, cache_x, cache_width, cache_next_y, cpu_end_y, irq_enabled;
    uint8_t rx_threshold;
} DisplayWriter;
#define writer (*(volatile DisplayWriter *)(uintptr_t)BETA_LCD_FRAME_STATE_ADDRESS)
#define references ((uint16_t *)(uintptr_t)BETA_LCD_DICTIONARY_REFS_ADDRESS)
_Static_assert(sizeof(DisplayWriter) == 56 && __builtin_offsetof(DisplayWriter, cpu_left) == 42,
               "Game history must share the existing LCD DMA workspace");
_Static_assert(sizeof(DisplayWriter) <= BETA_LCD_FRAME_STATE_END - BETA_LCD_FRAME_STATE_ADDRESS,
               "LCD writer exceeds its existing SRAM slot");
_Static_assert(MAX_REFS * sizeof(uint16_t) <= BETA_LCD_DICTIONARY_REFS_END - BETA_LCD_DICTIONARY_REFS_ADDRESS,
               "LCD references exceed their existing SRAM slot");

typedef struct { uint32_t address; unsigned bytes, next; } SourceRun;

static uint32_t irq_lock(void)
{
    uint32_t previous;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(previous) :: "memory");
    return previous;
}
static void irq_restore(uint32_t previous)
{
    __asm volatile("msr primask, %0" :: "r"(previous) : "memory");
}
static bool foreground(void)
{
    uint32_t exception;
    __asm volatile("mrs %0, ipsr" : "=r"(exception));
    return exception == 0;
}
static bool owned(unsigned owner, uint32_t generation)
{
    return writer.owner == owner && writer.generation == generation;
}
static bool idle(unsigned source)
{
    const uint32_t destination = SPI0(0x0C);
    return (SPI0(0x24) & DMA_ENABLE) == 0 &&
           (destination & (SPI_BUSY | TX_EMPTY)) == TX_EMPTY &&
           (!source || (SPI1(0x0C) & SPI_BUSY) == 0);
}
static bool drain(unsigned owner, uint32_t generation, unsigned source)
{
    for (unsigned left = POLL_LIMIT; left != 0; --left) {
        if (!owned(owner, generation)) return false;
        if (idle(source)) return true;
    }
    return false;
}
static void data_length(unsigned length)
{
    SPI0(0) = (SPI0(0) & ~(DL_MASK | RESERVED_CTRL0)) | length | FIFO_RESET;
}
static bool available(bool source)
{
    const uint32_t clocks = REG(0x4005E000u);
    return foreground() && writer.owner == OWNER_NONE &&
        BYTE(0x200001E6u) == 0 && LCD_READY == 1 &&
        (clocks & (1u << 12)) != 0 && (!source || (clocks & (1u << 13)) != 0) &&
        (SPI0(0) & 1u) != 0 && (SPI0(0x14) & DMA_TC) == 0 && idle(source);
}

/* Called under a short interrupt mask, only after reserving this writer. */
static void claim(unsigned owner)
{
    ++writer.generation;
    writer.owner = (uint8_t)owner;
    writer.phase = PHASE_SETUP;
    writer.interrupts = SPI0(0x10);
    writer.rx_threshold = UINT8_MAX;
    writer.irq_enabled = (REG(0xE000E100u) & IRQ_BIT) != 0;
    LCD_READY = 0;
    LCD_TIMEOUT = 0;
    REG(0xE000E180u) = IRQ_BIT;
    SPI0(0x10) = 0;
    SPI0(0x24) = 0;
    SPI0(0x18) = 0x3Fu;
    REG(0xE000E280u) = IRQ_BIT;
    LCD_CS_HIGH();
}

/* Pixel-ready is the LAST publication. Partial spans, cancelled commands and
   failed DMA runs invalidate the physical RAMWR cursor. A CPU owner never
   resets SPI1 or releases somebody else's external-memory transaction. */
static void release(unsigned owner, uint32_t generation, bool success)
{
    const uint32_t mask = irq_lock();
    if (!owned(owner, generation)) { irq_restore(mask); return; }
    REG(0xE000E180u) = IRQ_BIT;
    SPI0(0x10) = 0;
    SPI0(0x24) = 0;
    LCD_CS_HIGH();
    LCD_DATA();
    const bool game_span = writer.rx_threshold != UINT8_MAX;
    if (game_span) {
        const uint32_t ctrl = SPI0(0);
        // The RAMWR cursor is in the LCD. Leave SPI0 ready for native byte
        // commands between spans, including immediate sleep or game exit.
        SPI0(0) = (ctrl & ~(RX_THRESHOLD_MASK | DL_MASK | RESERVED_CTRL0)) |
                  (uint32_t)writer.rx_threshold << RX_THRESHOLD_SHIFT | DL_BYTE | FIFO_RESET;
        writer.rx_threshold = UINT8_MAX;
    }
    if (owner == OWNER_FRAME) {
        NOR_CS_HIGH();
        SPI1(0) = (SPI1(0) & ~RESERVED_CTRL0) | FIFO_RESET;
        SPI1(0x18) = 0x3Fu;
        data_length(DL_BYTE);
        beta_nor_lcd_read_release();
        writer.result = success ? BETA_LCD_FRAME_DONE : BETA_LCD_FRAME_ERROR;
        writer.cache_valid = 0;
    } else {
        if (!game_span && (!success || (SPI0(0) & DL_MASK) == DL_PIXEL)) data_length(DL_BYTE);
        if (!success) writer.cache_valid = 0;
    }
    SPI0(0x18) = 0x3Fu;
    REG(0xE000E280u) = IRQ_BIT;
    SPI0(0x10) = writer.interrupts;
    if (writer.irq_enabled) REG(0xE000E100u) = IRQ_BIT;
    writer.phase = PHASE_IDLE;
    writer.owner = OWNER_NONE;
    ++writer.generation;
    LCD_TIMEOUT = 0;
    __asm volatile("dsb\n\tisb" ::: "memory");
    LCD_READY = 1;
    irq_restore(mask);
}

/* Eight-bit CPU commands/data use an RX receipt, not BUSY alone: the shift
   engine need not have asserted BUSY on the first load after a FIFO write. */
static bool byte_exchange(unsigned owner, uint32_t generation, unsigned value, unsigned *budget)
{
    uint32_t mask = irq_lock();
    if (!owned(owner, generation) || *budget == 0) { irq_restore(mask); return false; }
    SPI0(0x1C) = value;
    irq_restore(mask);
    while (*budget != 0) {
        --*budget;
        if (!owned(owner, generation)) return false;
        if ((SPI0(0x0C) & (SPI_BUSY | RX_EMPTY)) != 0) continue;
        mask = irq_lock();
        const bool current = owned(owner, generation);
        if (current) (void)SPI0(0x1C);
        irq_restore(mask);
        return current && (SPI0(0x14) & RX_OVERFLOW) == 0;
    }
    return false;
}
static bool command_byte(unsigned owner, uint32_t generation, unsigned value, bool command, unsigned *budget)
{
    const uint32_t mask = irq_lock();
    if (!owned(owner, generation)) { irq_restore(mask); return false; }
    if (command) LCD_COMMAND(); else LCD_DATA();
    LCD_CS_LOW();
    irq_restore(mask);
    const bool ok = byte_exchange(owner, generation, value, budget);
    const uint32_t finish = irq_lock();
    if (owned(owner, generation)) LCD_CS_HIGH();
    irq_restore(finish);
    return ok;
}
static bool axis(unsigned owner, uint32_t generation, unsigned command,
                 unsigned first, unsigned last, unsigned *budget)
{
    return command_byte(owner, generation, command, true, budget) &&
        command_byte(owner, generation, first >> 8, false, budget) &&
        command_byte(owner, generation, first & 255u, false, budget) &&
        command_byte(owner, generation, last >> 8, false, budget) &&
        command_byte(owner, generation, last & 255u, false, budget);
}
static bool window(unsigned owner, uint32_t generation, unsigned x, unsigned y,
                   unsigned width, unsigned height, unsigned *budget)
{
    x += BYTE(GMS_LCD_X_ADDRESS);
    y += BYTE(GMS_LCD_Y_ADDRESS);
    return axis(owner, generation, 0x2Au, x, x + width - 1u, budget) &&
        axis(owner, generation, 0x2Bu, y, y + height - 1u, budget) &&
        command_byte(owner, generation, 0x2Cu, true, budget);
}
static bool rectangle(unsigned x, unsigned y, unsigned width, unsigned height)
{
    return x < WIDTH && y < HEIGHT && width != 0 && height != 0 &&
           width <= WIDTH - x && height <= HEIGHT - y;
}

void beta_lcd_frame_init(void)
{
    volatile uint8_t *p = (volatile uint8_t *)(uintptr_t)BETA_LCD_FRAME_STATE_ADDRESS;
    for (unsigned i = 0; i < sizeof(DisplayWriter); ++i) p[i] = 0;
    writer.result = BETA_LCD_FRAME_DONE;
}
bool beta_lcd_frame_active(void) { return writer.owner != OWNER_NONE; }
void beta_lcd_frame_cancel(void)
{
    const uint32_t mask = irq_lock();
    const unsigned owner = writer.owner;
    const uint32_t generation = writer.generation;
    writer.cache_valid = 0;
    if (owner != OWNER_NONE) release(owner, generation, false);
    else ++writer.generation; /* Invalidate a metadata prefetch, too. */
    writer.dictionary = 0;
    irq_restore(mask);
}

static bool cpu_begin(unsigned x, unsigned width, unsigned first, unsigned end,
                      unsigned *budget, bool game_pixels, bool game_span)
{
    if (budget == 0 || *budget == 0 || end <= first || !rectangle(x, first, width, end - first) || !available(false))
        return false;
    const uint32_t mask = irq_lock();
    if (writer.owner != OWNER_NONE) { irq_restore(mask); return false; }
    const bool extend = writer.cache_valid && writer.cache_x == x &&
                        writer.cache_width == width && writer.cache_next_y == first;
    claim(OWNER_CPU);
    if (!game_pixels) writer.dictionary = 0;
    const uint32_t generation = writer.generation;
    writer.cpu_left = (uint16_t)(2u * width * (end - first));
    writer.cpu_end_y = (uint8_t)end;
    if (!extend) { writer.cache_valid = 0; data_length(DL_BYTE); }
    irq_restore(mask);
    /* Like66/1.4.11, keep RAMWR open down to the display's last row. The
       logical span still has an EXACT byte count and is checked at end(). */
    if (!extend && !window(OWNER_CPU, generation, x, first, width, HEIGHT - first, budget)) {
        release(OWNER_CPU, generation, false); return false;
    }
    const uint32_t publish = irq_lock();
    if (!owned(OWNER_CPU, generation)) { irq_restore(publish); return false; }
    writer.cache_x = (uint8_t)x; writer.cache_width = (uint8_t)width;
    // Select the pixel format while CS is still high after RAMWR.
    const unsigned length = game_pixels ? DL_PIXEL : DL_BYTE;
    if (game_span) {
        const uint32_t ctrl = SPI0(0);
        writer.rx_threshold = (uint8_t)((ctrl & RX_THRESHOLD_MASK) >> RX_THRESHOLD_SHIFT);
        SPI0(0) = (ctrl & ~(DL_MASK | RX_THRESHOLD_MASK | RESERVED_CTRL0)) |
                  DL_PIXEL | GAME_RX_THRESHOLD | FIFO_RESET;
    } else if ((game_pixels || extend) &&
               ((SPI0(0) & DL_MASK) != length || (SPI0(0x0C) & RX_EMPTY) == 0)) {
        data_length(length);
    }
    writer.phase = PHASE_RUN;
    LCD_DATA(); LCD_CS_LOW();
    irq_restore(publish);
    return true;
}

bool beta_lcd_cpu_begin(unsigned x, unsigned width, unsigned first, unsigned end, unsigned *budget)
{
    return cpu_begin(x, width, first, end, budget, false, false);
}

// In CPU game mode the DMA fields are unused. A bit means that the pair
// currently displayed consists entirely of solid_color, including clipped
// last row 134. Clear the bit before any attempt that could change the pair.
bool beta_lcd_game_skip_rows(unsigned row, bool solid, uint16_t color)
{
    const uint32_t mask = irq_lock();
    if (writer.owner != OWNER_NONE) { irq_restore(mask); return false; }
    const unsigned word = row >> 6;
    const uint32_t bit = UINT32_C(1) << ((row >> 1) & 31u);
    if (solid && (writer.dictionary != GAME_HISTORY || writer.solid_color != color)) {
        for (unsigned i = 0; i < GAME_SOLID_WORDS; ++i) writer.solid_rows[i] = 0;
        writer.solid_color = color;
        writer.dictionary = GAME_HISTORY;
    }
    const bool known = writer.dictionary == GAME_HISTORY;
    const bool skip = solid && known && (writer.solid_rows[word] & bit) != 0;
    if (known && !skip) writer.solid_rows[word] &= ~bit;
    irq_restore(mask);
    return skip;
}

void beta_lcd_game_record_solid(unsigned row)
{
    const uint32_t mask = irq_lock();
    if (writer.owner == OWNER_NONE && writer.dictionary == GAME_HISTORY)
        writer.solid_rows[row >> 6] |= UINT32_C(1) << ((row >> 1) & 31u);
    irq_restore(mask);
}

void beta_lcd_game_reset_history(void)
{
    const uint32_t mask = irq_lock();
    if (writer.owner == OWNER_NONE) {
        writer.dictionary = 0;
        writer.cache_valid = 0;
    }
    irq_restore(mask);
}

bool beta_lcd_game_begin_rect(unsigned x, unsigned width, unsigned first, unsigned end, unsigned *budget)
{
    beta_game_trace_stage(BETA_GAME_TRACE_LCD_BEGIN);
    if (width < GAME_FIFO_WORDS || width % GAME_REFILL_WORDS != 0) return false;
    return cpu_begin(x, width, first, end, budget, true, true);
}

bool beta_lcd_game_begin(unsigned first, unsigned end, unsigned *budget)
{
    return beta_lcd_game_begin_rect(0, WIDTH, first, end, budget);
}

bool beta_lcd_cpu_byte(unsigned value, unsigned *budget)
{
    const uint32_t generation = writer.generation;
    if (!owned(OWNER_CPU, generation)) return false;
    if (budget == 0 || value > 255u || writer.phase != PHASE_RUN || writer.cpu_left == 0) {
        release(OWNER_CPU, generation, false); return false;
    }
    if (!byte_exchange(OWNER_CPU, generation, value, budget)) {
        release(OWNER_CPU, generation, false); return false;
    }
    const uint32_t mask = irq_lock();
    const bool current = owned(OWNER_CPU, generation);
    if (current) --writer.cpu_left;
    irq_restore(mask);
    return current;
}
bool beta_lcd_cpu_end(void)
{
    const uint32_t generation = writer.generation;
    if (!owned(OWNER_CPU, generation)) return false;
    const bool complete = writer.phase == PHASE_RUN && writer.cpu_left == 0 &&
                          drain(OWNER_CPU, generation, false);
    const uint32_t mask = irq_lock();
    if (!owned(OWNER_CPU, generation)) { irq_restore(mask); return false; }
    writer.cache_valid = complete;
    writer.cache_next_y = writer.cpu_end_y;
    release(OWNER_CPU, generation, complete);
    irq_restore(mask);
    return complete;
}

static bool game_pixels(const uint16_t *pixels, unsigned count, unsigned pad)
{
    const unsigned width = count + 2u * pad;
    unsigned budget = 4096;
    const uint32_t generation = writer.generation;
    uint32_t mask = irq_lock();
    if (!owned(OWNER_CPU, generation) || writer.phase != PHASE_RUN || 2u * width > writer.cpu_left) {
        irq_restore(mask);
        return false;
    }
    irq_restore(mask);

    unsigned sent = 0, received = 0;
    while (received < width && budget-- != 0) {
        mask = irq_lock();
        if (!owned(OWNER_CPU, generation)) { irq_restore(mask); return false; }
        while (received < sent && (SPI0(0x0C) & RX_EMPTY) == 0) {
            (void)SPI0(0x1C);
            ++received;
        }
        /* Limit the outstanding words to the eight-frame RX FIFO. */
        while (sent < width && sent - received < 8u && (SPI0(0x0C) & TX_FULL) == 0) {
            const unsigned pixel = sent++ - pad;
            SPI0(0x1C) = pixel < count ? pixels[pixel] : 0;
        }
        irq_restore(mask);
    }
    mask = irq_lock();
    if (!owned(OWNER_CPU, generation)) { irq_restore(mask); return false; }
    const bool complete = received == width && (SPI0(0x14) & RX_OVERFLOW) == 0;
    if (complete) writer.cpu_left -= (uint16_t)(2u * width);
    irq_restore(mask);
    return complete;
}

bool beta_lcd_game_send_span(const uint16_t *pixels, unsigned count, bool first)
{
    beta_game_trace_stage(BETA_GAME_TRACE_LCD_SEND);
    const uint32_t generation = writer.generation;
    uint32_t mask = irq_lock();
    if (!owned(OWNER_CPU, generation) || writer.phase != PHASE_RUN ||
        writer.rx_threshold == UINT8_MAX || count < GAME_FIFO_WORDS ||
        count > WIDTH || count % GAME_REFILL_WORDS != 0 || writer.cpu_left < 2u * count) {
        irq_restore(mask);
        return false;
    }

    const uint16_t *const end = pixels + count;
    if (first) {
#pragma clang loop unroll(full)
        for (unsigned i = 0; i < GAME_FIFO_WORDS; ++i) SPI0(0x1C) = pixels[i];
        pixels += GAME_FIFO_WORDS;
    }
    irq_restore(mask);

    while (pixels != end) {
        unsigned budget = POLL_LIMIT;
        // Four receipts free four TX entries. If the threshold stalls,
        // continue using the individual receipts already in the FIFO.
        while ((SPI0(0x0C) & RX_THRESHOLD_READY) == 0 && --budget) {}
        if (!budget) break;
        mask = irq_lock();
        if (!owned(OWNER_CPU, generation)) { irq_restore(mask); return false; }
#pragma clang loop unroll(full)
        for (unsigned i = 0; i < GAME_REFILL_WORDS; ++i) {
            (void)SPI0(0x1C);
            SPI0(0x1C) = pixels[i];
        }
        pixels += GAME_REFILL_WORDS;
        irq_restore(mask);
    }
    while (pixels != end) {
        unsigned budget = POLL_LIMIT;
        while ((SPI0(0x0C) & RX_EMPTY) != 0 && --budget) {}
        if (!budget) return false;
        mask = irq_lock();
        if (!owned(OWNER_CPU, generation)) { irq_restore(mask); return false; }
        (void)SPI0(0x1C);
        SPI0(0x1C) = *pixels++;
        irq_restore(mask);
    }

    mask = irq_lock();
    const bool current = owned(OWNER_CPU, generation);
    if (current) writer.cpu_left -= (uint16_t)(2u * count);
    irq_restore(mask);
    return current;
}

bool beta_lcd_game_end(void)
{
    const uint32_t generation = writer.generation;
    bool complete = writer.cpu_left == 0;
    if (complete && owned(OWNER_CPU, generation)) beta_game_trace_stage(BETA_GAME_TRACE_LCD_END);
    // TX idle alone does not confirm the last receive entry. Consume the
    // eight pending receipts before publishing the panel's write cursor.
    for (unsigned i = 0; complete && i < GAME_FIFO_WORDS; ++i) {
        unsigned budget = POLL_LIMIT;
        while ((SPI0(0x0C) & RX_EMPTY) != 0 && --budget) {}
        const uint32_t receipt = irq_lock();
        if (!owned(OWNER_CPU, generation)) { irq_restore(receipt); return false; }
        complete = budget != 0;
        if (complete) (void)SPI0(0x1C);
        irq_restore(receipt);
    }
    complete = complete && drain(OWNER_CPU, generation, false);
    const uint32_t mask = irq_lock();
    if (!owned(OWNER_CPU, generation)) { irq_restore(mask); return false; }
    complete = complete && (SPI0(0x0C) & RX_EMPTY) != 0 && (SPI0(0x14) & RX_OVERFLOW) == 0;
    writer.cache_valid = complete;
    writer.cache_next_y = writer.cpu_end_y;
    release(OWNER_CPU, generation, complete);
    irq_restore(mask);
    return complete;
}

static bool game_row(unsigned row, const uint16_t *pixels, unsigned x, unsigned count, unsigned pad)
{
    unsigned budget = 4096;
    const unsigned width = count + 2u * pad;
    if (!cpu_begin(x, width, row, row + 1u, &budget, true, false)) return false;
    const bool sent = game_pixels(pixels, count, pad);
    return beta_lcd_cpu_end() && sent;
}

bool beta_lcd_game_row(unsigned row, const uint16_t *pixels)
{
    unsigned budget = 4096;
    if (!beta_lcd_game_begin(row, row + 1u, &budget)) return false;
    const bool sent = beta_lcd_game_send_span(pixels, WIDTH, true);
    return beta_lcd_game_end() && sent;
}

bool beta_lcd_game_view(unsigned row, const uint16_t *pixels, bool paint_margins)
{
    enum { VIEW = 144, MARGIN = (WIDTH - VIEW) / 2 };
    return game_row(row, pixels, paint_margins ? 0 : MARGIN, VIEW, paint_margins ? MARGIN : 0);
}

/* Plan a run WITHOUT advancing the frame. Commit its cursor only after the
   NOR READ and DMA arm both succeed. One source segment is always an even
   number of bytes, including the shortened final dictionary block. */
static bool plan_run(SourceRun *run)
{
    const uint32_t left = writer.total - writer.submitted;
    if (left == 0 || writer.submitted > writer.total) return false;
    if (!writer.dictionary) {
        if (!beta_nor_range(writer.pool + writer.submitted, left, true)) return false;
        *run = (SourceRun){writer.pool + writer.submitted, left, 0};
        return (left & 1u) == 0;
    }
    unsigned cursor = writer.cursor;
    if (cursor >= writer.refs) return false;
    const unsigned first = references[cursor++];
    unsigned last = first, bytes = left < BLOCK_BYTES ? left : BLOCK_BYTES;
    while (cursor < writer.refs && bytes < left) {
        const unsigned next = references[cursor];
        if (first == UINT16_MAX ? next != UINT16_MAX : next != last + 1u) break;
        const unsigned remaining = left - bytes;
        bytes += remaining < BLOCK_BYTES ? remaining : BLOCK_BYTES;
        last = next; ++cursor;
    }
    const uint32_t offset = first * BLOCK_BYTES;
    const uint32_t address = first == UINT16_MAX ? writer.zero : writer.pool + offset;
    if ((bytes & 1u) != 0 || !beta_nor_range(address, bytes, true) ||
        (first != UINT16_MAX && (offset >= writer.pool_bytes || bytes > writer.pool_bytes - offset)))
        return false;
    *run = (SourceRun){address, bytes, cursor};
    return true;
}
static bool arm_run(uint32_t generation, const SourceRun *run)
{
    const uint32_t mask = irq_lock();
    if (!owned(OWNER_FRAME, generation) || run->bytes == 0 || (run->bytes & 1u) != 0 ||
        writer.submitted > writer.total || run->bytes > writer.total - writer.submitted ||
        writer.in_flight != 0 || !idle(true) || (SPI1(0x14) & RX_OVERFLOW) != 0) {
        irq_restore(mask); return false;
    }
    /* Preserve66's prepared LE565 / MSB-first16 / zero-based DMA limit.
       This is one RAMWR window for the ENTIRE frame, not one per run. */
    const unsigned count = run->bytes - 1u;
    SPI0(0x28) = count;
    SPI0(0x2C) = count / 2u;
    SPI0(0x18) = 0x3Fu; SPI1(0x18) = 0x3Fu;
    REG(0xE000E280u) = IRQ_BIT;
    writer.in_flight = (uint16_t)run->bytes;
    writer.submitted += run->bytes;
    writer.cursor = (uint16_t)run->next;
    writer.phase = PHASE_RUN;
    SPI0(0x10) = DMA_TC;
    REG(0xE000E100u) = IRQ_BIT;
    __asm volatile("dsb\n\tisb" ::: "memory");
    SPI0(0x24) = DMA_ENABLE;
    irq_restore(mask);
    return true;
}
static BetaNorResult begin_frame(unsigned x, unsigned y, unsigned width, unsigned height,
    uint32_t address, uint32_t pool_bytes, uint32_t zero, unsigned refs, uint32_t expected)
{
    if (!rectangle(x, y, width, height)) return BETA_NOR_RANGE;
    const unsigned total = 2u * width * height;
    if (refs == 0 && !beta_nor_range(address, total, true)) return BETA_NOR_RANGE;
    if (!available(true)) return BETA_NOR_BUSY;
    /* A busy chip remains with the existing external-read recovery owner.
       Do not create an orphan NOR lease before reserving the LCD writer. */
    const BetaNorResult acquired = beta_external_lcd_claim();
    if (acquired != BETA_NOR_OK) return acquired;
    const uint32_t mask = irq_lock();
    if (writer.owner != OWNER_NONE || writer.generation != expected) {
        beta_nor_lcd_read_release();
        irq_restore(mask); return BETA_NOR_BUSY;
    }
    claim(OWNER_FRAME);
    const uint32_t generation = writer.generation;
    writer.cache_valid = 0;
    writer.result = BETA_LCD_FRAME_BUSY;
    writer.started = beta_rgb_tick_time();
    writer.pool = address; writer.pool_bytes = pool_bytes; writer.zero = zero;
    writer.refs = (uint16_t)refs; writer.cursor = 0;
    writer.total = total; writer.submitted = 0; writer.completed = 0; writer.in_flight = 0;
    writer.dictionary = refs != 0;
    data_length(DL_BYTE);
    SPI1(0) = (SPI1(0) & ~RESERVED_CTRL0) | FIFO_RESET;
    irq_restore(mask);
    BetaNorResult result = BETA_NOR_OK;
    if (!owned(OWNER_FRAME, generation)) return BETA_NOR_BUSY;
    unsigned budget = POLL_LIMIT * 11u;
    if (result == BETA_NOR_OK && !window(OWNER_FRAME, generation, x, y, width, height, &budget))
        result = BETA_NOR_IO;
    SourceRun run;
    if (result == BETA_NOR_OK && !plan_run(&run)) result = BETA_NOR_RANGE;
    if (result == BETA_NOR_OK) result = beta_nor_lcd_read_begin(run.address, run.bytes, generation);
    if (!owned(OWNER_FRAME, generation)) return BETA_NOR_BUSY;
    if (result != BETA_NOR_OK) { release(OWNER_FRAME, generation, false); return result; }
    const uint32_t pixel = irq_lock();
    if (!owned(OWNER_FRAME, generation)) { irq_restore(pixel); return BETA_NOR_BUSY; }
    data_length(DL_PIXEL);
    LCD_DATA(); LCD_CS_LOW();
    irq_restore(pixel);
    if (!arm_run(generation, &run)) { release(OWNER_FRAME, generation, false); return BETA_NOR_IO; }
    return BETA_NOR_OK;
}
BetaNorResult beta_lcd_frame_start(unsigned x, unsigned y, unsigned width, unsigned height, uint32_t address)
{
    return begin_frame(x, y, width, height, address, 0, 0, 0, writer.generation);
}
BetaNorResult beta_lcd_frame_start_dictionary(unsigned x, unsigned y, unsigned width, unsigned height,
    uint32_t refs_physical, uint32_t pool_physical, uint32_t pool_bytes, uint32_t zero_physical)
{
    if (!rectangle(x, y, width, height) || pool_bytes == 0 || pool_bytes % BLOCK_BYTES != 0 ||
        !beta_nor_range(pool_physical, pool_bytes, true)) return BETA_NOR_RANGE;
    if (!foreground() || writer.owner != OWNER_NONE) return BETA_NOR_BUSY;
    const unsigned count = (2u * width * height + BLOCK_BYTES - 1u) / BLOCK_BYTES;
    if (count > MAX_REFS || !beta_nor_range(refs_physical, count * 2u, true)) return BETA_NOR_RANGE;
    const uint32_t generation = writer.generation;
    const BetaNorResult read = beta_external_read_theme_burst(refs_physical, (uint8_t *)references, count * 2u);
    if (read != BETA_NOR_OK) return read;
    bool zeros = false;
    for (unsigned i = 0; i < count; ++i) {
        const unsigned id = references[i];
        if (id == UINT16_MAX) zeros = true;
        else if (id >= pool_bytes / BLOCK_BYTES) return BETA_NOR_RANGE;
    }
    if (zeros && !beta_nor_range(zero_physical, WIDTH * HEIGHT * 2u, true)) return BETA_NOR_RANGE;
    return begin_frame(x, y, width, height, pool_physical, pool_bytes, zero_physical, count, generation);
}
bool beta_lcd_frame_read_owned(uint32_t generation)
{
    return owned(OWNER_FRAME, generation) &&
           (writer.phase == PHASE_SETUP || writer.phase == PHASE_RUN);
}
bool beta_lcd_frame_chain_owned(uint32_t generation)
{
    return owned(OWNER_FRAME, generation) && writer.dictionary && writer.phase == PHASE_RUN;
}
void beta_lcd_frame_irq(void)
{
    if (writer.owner == OWNER_NONE) {
        if (beta_game_busy() && beta_nor_owned() && (SPI0(0x14) & DMA_TC) != 0) {
            // The stock completion raises NOR CS, which ends the game's SPI1 read.
            SPI0(0x18) = DMA_TC;
            return;
        }
        ((void (*)(void))(uintptr_t)0x8E6Bu)();
        return;
    }
    if (writer.owner != OWNER_FRAME || (SPI0(0x14) & DMA_TC) == 0) return;
    const uint32_t generation = writer.generation;
    SPI0(0x18) = DMA_TC;
    /* SPI1 is the pixel source. A source overrun loses pixel bytes and
       must be observed before release clears flags or publishes success.
       SPI0's unused full-duplex RX FIFO is not a pixel-source error. */
    if (writer.phase != PHASE_RUN || writer.in_flight == 0 ||
        (SPI1(0x14) & RX_OVERFLOW) != 0 || !drain(OWNER_FRAME, generation, true) ||
        (SPI1(0x14) & RX_OVERFLOW) != 0) {
        release(OWNER_FRAME, generation, false); return;
    }
    const uint32_t mask = irq_lock();
    if (!owned(OWNER_FRAME, generation)) { irq_restore(mask); return; }
    const unsigned received = writer.in_flight;
    if (writer.completed > writer.submitted || received > writer.submitted - writer.completed) {
        irq_restore(mask); release(OWNER_FRAME, generation, false); return;
    }
    writer.completed += received; writer.in_flight = 0;
    const bool complete = writer.completed == writer.total;
    const bool exact = !complete || (writer.submitted == writer.total &&
        (!writer.dictionary || writer.cursor == writer.refs));
    if (complete) writer.phase = PHASE_DRAIN;
    irq_restore(mask);
    if (!exact) { release(OWNER_FRAME, generation, false); return; }
    if (complete) { release(OWNER_FRAME, generation, true); return; }
    SourceRun run;
    if (writer.completed != writer.submitted || !plan_run(&run) ||
        beta_nor_lcd_read_next_owned(run.address, run.bytes, generation) != BETA_NOR_OK ||
        !arm_run(generation, &run)) release(OWNER_FRAME, generation, false);
}
BetaLcdFrameResult beta_lcd_frame_poll(void)
{
    if (writer.owner != OWNER_FRAME) return (BetaLcdFrameResult)writer.result;
    if (!foreground()) return BETA_LCD_FRAME_BUSY;
    const uint32_t generation = writer.generation;
    if (beta_rgb_tick_time() - writer.started >= FRAME_TIMEOUT_MS || (SPI1(0x14) & RX_OVERFLOW) != 0)
        release(OWNER_FRAME, generation, false);
    return writer.owner == OWNER_FRAME ? BETA_LCD_FRAME_BUSY : (BetaLcdFrameResult)writer.result;
}
