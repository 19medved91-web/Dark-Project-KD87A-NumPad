#include "game_runtime.h"
#include "game_storage.h"
#include "game_tile.h"
#include "external_layout.h"
#include "lcd_frame.h"
#include "rgb_control.h"
#include "sram_layout.h"
#include <stddef.h>

enum { CLOSED, HOLDING, LOADING, ACTIVE, HOLD_MS = 3000, WIDTH = 240, HEIGHT = 135, LEFT_SPAN = 144, FULL_ROWS_PER_JOB = GAME_TILE_ROWS_PER_JOB, GAME_ROW_ALIGNMENT_PIXELS = 2 };
_Static_assert(GAME_TILE_BLOCK_ROWS % FULL_ROWS_PER_JOB == 0,
               "Game display batches must preserve compositor row pairs");
enum { INIT_ENTRY, STEP_ENTRY, DRAW_ENTRY };
enum { WIDE_LCD_ROWS_PER_JOB = 12 };
enum { DRAW_ROWS = 1, DRAW_WHOLE_ROWS, RUN_STEP_BANK, PREPARE_DRAW_BANK, LOAD_DRAW_BANK, BANK_JUMP = 0x100 };
enum { SAVE_GAME = 1, LOAD_GAME, KEEP_FRAME, RETRY_GAME_IO, MAX_STEP_BANKS = 16,
       MAX_WIDE_STEP_BANKS = 20, MAX_BANK_FAILURES = 3, FORMAT_MASK = 7, FRACTION_SHIFT = 3 };
enum { PREPARE_SRAM_INVALID = 2 };

typedef struct {
    uint32_t deadline;
    union { void *state; uint32_t buttons; };
    union {
        uint16_t entry[3];
        struct {
            uint8_t step, draw, next, loaded;
            uint8_t hops : 5, short_lcd_batch : 1, native_draw : 1, : 1;
            union { bool margins; uint8_t prepare; };
        } banks;
    };
    volatile uint16_t keys, pressed;
    volatile uint8_t phase : 2, chord : 1, : 5;
    uint8_t timing;
    uint8_t row, frame_started, releases, receipt;
} GameRuntime;

#define game (*(GameRuntime *)(uintptr_t)BETA_GAME_RUNTIME_ADDRESS)
#define arena ((void *)(uintptr_t)GMS_GAME_ARENA_ADDRESS)
#define pixels ((uint16_t *)(uintptr_t)GMS_GAME_PIXELS_ADDRESS)
#define ENTRY(index, type) ((type)((uintptr_t)arena + game.entry[index] + 1u))
#define BANK_ENTRY(offset, type) ((type)((uintptr_t)arena + (offset) + 1u))
#define bank_metadata (*(BetaGameBank *)(uintptr_t)(BETA_RGB_STAGING_ADDRESS + BETA_GAME_BANK_BYTES))
#define bank_work ((uint8_t *)(uintptr_t)(BETA_RGB_STAGING_ADDRESS + BETA_GAME_BANK_BYTES + BETA_GAME_BANK_METADATA))
#define bank_state (bank_work + BETA_GAME_WORK_BYTES)
_Static_assert(MAX_WIDE_STEP_BANKS < 32, "Game bank chain must fit its existing counter");
_Static_assert(sizeof(GameRuntime) == 24 && offsetof(GameRuntime, row) == 20,
               "Game recovery must reuse the original runtime bytes");
_Static_assert(BETA_GAME_RUNTIME_ADDRESS + sizeof(GameRuntime) <= BETA_GAME_RUNTIME_END,
               "Game runtime overlaps the RGB engine");
_Static_assert(sizeof(BetaGameBank) <= BETA_GAME_BANK_METADATA && BETA_GAME_BANK_BYTES % 4u == 0,
               "Bank metadata must fit inside the original game arena");
_Static_assert(GMS_GAME_BANK_METADATA_ADDRESS == GMS_GAME_ARENA_ADDRESS + BETA_GAME_BANK_BYTES &&
               offsetof(BetaGameBank, bytes) == 0, "Dispatch trace must read the live bank length");
_Static_assert(BETA_THEME_FAST_BUFFER_ADDRESS % 4u == 0 &&
               (2u * (WIDTH + GAME_ROW_ALIGNMENT_PIXELS) + GAME_TILE_PACKAGE_SCRATCH_BYTES) % 4u == 0 &&
               BETA_THEME_FAST_BUFFER_END - BETA_THEME_FAST_BUFFER_ADDRESS >=
                   2u * (WIDTH + GAME_ROW_ALIGNMENT_PIXELS) + GAME_TILE_PACKAGE_SCRATCH_BYTES + sizeof(GameTileRows),
               "Pixel row, package scratch and host row mask must fit without overlap");
_Static_assert(offsetof(GameAssets, draw_tile_span) == 20 && sizeof(GameAssets) == 24,
               "The first five GameAssets fields must retain the legacy ARM ABI");
_Static_assert(GAME_TILE_BRIDGE_BYTES + GAME_TILE_TEXTURE_BYTES + GAME_TILE_TAIL_BYTES == BETA_GAME_BANK_BYTES &&
               sizeof(GameTileFrame) <= GAME_TILE_PACKAGE_SCRATCH_BYTES,
               "Tile compositor must fit the original game workspace");

typedef void (*Init)(void *);
typedef uint32_t (*Step)(void *, uint32_t);
typedef void (*Draw)(const void *, uint16_t *, uint32_t, uint32_t);
typedef bool (*Prepare)(void *, const GameAssets *);
typedef void (*BankDraw)(const void *, uint16_t *, uint32_t, unsigned, const GameAssets *);
typedef bool (*FullDraw)(const void *, uint16_t *, uint32_t, unsigned, const GameAssets *);
uint32_t beta_game_call_bank(void *state, uint32_t buttons, const GameAssets *assets, uintptr_t entry);
unsigned beta_game_prepare_frame(void *state, const GameAssets *assets, Prepare prepare);
uint32_t beta_game_clock_snapshot(void);

enum { MATRIX_TIMER_IRQ = 1u << 19 };
#define NVIC_SET_ENABLE (*(volatile uint32_t *)(uintptr_t)0xE000E100u)
#define NVIC_CLEAR_ENABLE (*(volatile uint32_t *)(uintptr_t)0xE000E180u)

__attribute__((noinline, minsize)) static uint32_t pause_matrix_irq(void)
{
    const uint32_t enabled = NVIC_SET_ENABLE & MATRIX_TIMER_IRQ;
    if (enabled) {
        NVIC_CLEAR_ENABLE = enabled;
        __asm volatile("dsb\n\tisb" ::: "memory");
    }
    return enabled;
}

__attribute__((noinline, minsize)) static void resume_matrix_irq(uint32_t enabled)
{
    if (enabled == MATRIX_TIMER_IRQ) {
        // Leave both NVIC pending and CT16B3 status intact.
        __asm volatile("dsb" ::: "memory");
        NVIC_SET_ENABLE = MATRIX_TIMER_IRQ;
        __asm volatile("dsb\n\tisb" ::: "memory");
    }
}

__attribute__((noinline, minsize)) static bool call_bank_prepare(Prepare prepare, const GameAssets *assets)
{
    const uint32_t irq = pause_matrix_irq();
    const bool ready = prepare(bank_state, assets);
    resume_matrix_irq(irq);
    return ready;
}

__attribute__((noinline, minsize)) static bool call_bank_full_draw(
    FullDraw draw, unsigned row, unsigned left, const GameAssets *assets)
{
    const uint32_t irq = pause_matrix_irq();
    const bool ready = draw(bank_state, pixels, row, left, assets);
    resume_matrix_irq(irq);
    return ready;
}

static unsigned game_format(void)
{
    return game.timing & FORMAT_MASK;
}

enum { SOF_BITS = 11, SOF_MASK = (1u << SOF_BITS) - 1u, FRAME_MS = 33 };

static bool usb_transport(void)
{
    return *(volatile const uint8_t *)(uintptr_t)0x200000F3u == 0;
}

__attribute__((noinline, minsize)) static void capture_prepare_clocks(void)
{
    volatile uint32_t *const config = (void *)(uintptr_t)GMS_GAME_CLOCK_ACTIVE_ADDRESS;
    volatile uint32_t *const sample = (void *)(uintptr_t)GMS_GAME_CLOCK_SAMPLE_ADDRESS;
    *config = beta_game_clock_snapshot();
    // Keep the diagnostic reply format and report the removed measurement as unavailable.
    *sample = 0x80000000u;
}

__attribute__((minsize)) static uint32_t frame_clock(void)
{
    const uint32_t soft = beta_rgb_tick_time();
    const unsigned sof = usb_transport() ?
        *(volatile const uint32_t *)(uintptr_t)0x4005C060u & SOF_MASK : 0u;
    return (soft << SOF_BITS) | sof;
}

static int frame_lateness(uint32_t now)
{
    const uint32_t elapsed = now - game.deadline;
    const int soft = (int32_t)((now & ~SOF_MASK) - (game.deadline & ~SOF_MASK)) >> SOF_BITS;
    const unsigned phase = elapsed & SOF_MASK;
    const int usb = (int)(phase ^ (1u << (SOF_BITS - 1u))) - (1 << (SOF_BITS - 1u));
    // The stock soft tick can coalesce while drawing. SOF keeps real time;
    // the soft clock still wakes the game if the host sends no SOFs.
    // Give the USB clock precedence over the 2 ms foreground quantization.
    if (!usb_transport()) return soft;
    return usb >= soft - 2 ? usb : soft - 2;
}

static uint32_t frame_after(uint32_t now, unsigned delay)
{
    return ((now & ~SOF_MASK) + (delay << SOF_BITS)) | ((now + delay) & SOF_MASK);
}

static void advance_frame(uint32_t now, unsigned late)
{
    unsigned fraction = (game.timing >> FRACTION_SHIFT) + 1u;
    const unsigned interval = FRAME_MS + (fraction == 3u);
    if (fraction == 3u) fraction = 0;
    // Match the stable format-5 cadence. A completed late frame gets a fresh
    // interval instead of starting a chain of immediately due frames.
    const unsigned delay = late <= 2u ? interval - late : interval;
    game.deadline = frame_after(now, delay);
    game.timing = (uint8_t)(game_format() | (fraction << FRACTION_SHIFT));
}

static uint32_t take_buttons(void)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    const uint32_t buttons = game.keys | game.pressed;
    game.pressed = 0;
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
    return buttons;
}

static GameAssets bank_assets(bool bank_code)
{
    const unsigned used = game.banks.loaded == UINT8_MAX ? 0 : (bank_metadata.bytes + 3u) & ~3u;
    const bool tiled = game_format() >= BETA_GAME_TILED;
    return (GameAssets){bank_code ? beta_game_read_bank_resources_owned : beta_game_read_assets_owned,
                        bank_work, (uint8_t *)arena + used,
                        BETA_GAME_BANK_BYTES - used,
                        (uint8_t *)(pixels + (tiled ? WIDTH + GAME_ROW_ALIGNMENT_PIXELS : LEFT_SPAN)),
                        tiled ? beta_game_tile_draw : 0};
}

static BetaNorResult select_bank(unsigned index)
{
    if (game.banks.loaded == index) return BETA_NOR_OK;
    game.banks.loaded = UINT8_MAX;
    const BetaNorResult result = beta_game_load_bank_owned(index, arena, &bank_metadata,
                                                           game_format() >= BETA_GAME_FULLSCREEN);
    if (result == BETA_NOR_OK) game.banks.loaded = (uint8_t)index;
    return result;
}

void beta_game_runtime_init(void)
{
    game = (GameRuntime){0};
    const uint32_t trace = BETA_GAME_TRACE_WORD;
    if ((trace & 0xFFFF0000u) == BETA_GAME_TRACE_SIGNATURE)
        BETA_GAME_TRACE_WORD = trace | 0x8000u;
}
bool beta_game_busy(void) { return game.phase != CLOSED; }
bool beta_game_owns_buffers(void) { return game.phase >= LOADING; }
bool beta_game_active(void) { return game.phase == ACTIVE; }
bool beta_game_holding(void) { return game.phase == HOLDING; }
bool beta_game_due(void)
{
    const unsigned phase = game.phase;
    if (phase == ACTIVE) return game.frame_started || frame_lateness(frame_clock()) >= 0;
    return phase == HOLDING && (int32_t)(beta_rgb_tick_time() - game.deadline) >= 0;
}

unsigned beta_game_chord(bool down, bool physical_fn, bool may_start)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    unsigned action = BETA_GAME_PASS;
    if (!down) {
        if (game.chord) {
            game.chord = 0;
            action = beta_game_holding() && !beta_game_due() ? BETA_GAME_LEAVE : BETA_GAME_USED;
        }
    } else if (game.chord) {
        action = BETA_GAME_USED;
    } else if (physical_fn) {
        game.chord = 1;
        if (beta_game_busy()) action = BETA_GAME_LEAVE;
        else if (!may_start) action = BETA_GAME_USED;
        else {
            game.deadline = beta_rgb_tick_time() + HOLD_MS;
            game.receipt = 0;
            game.phase = HOLDING;
            action = BETA_GAME_HINT;
        }
    }
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
    return action;
}

void beta_game_input(unsigned usage, bool down)
{
    static const uint8_t usages[] = {
        0x50, 0x4F, 0x52, 0x51,  /* Left, Right, Up, Down */
        0x16, 0x04, 0x28, 0xE1,  /* S/B, A/A, Enter/Start, Left Shift/Select */
        0x07, 0x14, 0x1A, 0x08,  /* D/C, Q/X, W/Y, E/Z */
    };
    for (unsigned i = 0; i < sizeof(usages); ++i) {
        if (usage != usages[i]) continue;
        const uint16_t bit = (uint16_t)(1u << i);
        if (down) {
            game.keys |= bit;
            game.pressed |= bit;
        } else game.keys &= (uint16_t)~bit;
        break;
    }
}

static bool tile_draw_bridge(void)
{
    // The tiled bridge forwards directly to draw_tile_span. A format-5 game
    // with additional drawing code must retain the complete transfer.
    static const uint8_t bridge[] = {
        0xb0, 0xb5, 0x1c, 0x46, 0x08, 0x46, 0x04, 0x9b, 0x5d,
        0x69, 0x11, 0x46, 0x22, 0x46, 0xa8, 0x47, 0xb0, 0xbd,
    };
    if (bank_metadata.bytes != sizeof(bridge) || bank_metadata.entry) return false;
    const uint8_t *const code = arena;
    for (unsigned i = 0; i < sizeof(bridge); ++i) if (code[i] != bridge[i]) return false;
    return true;
}

BetaNorResult beta_game_launch(void)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    const bool available = game.phase == HOLDING && beta_game_start_allowed();
    if (available) game.phase = LOADING;
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
    if (!available) return BETA_NOR_BUSY;

    // Rearm the sticky reset flags and preserve the readback in the trace.
    *(volatile uint32_t *)(uintptr_t)0x40060014u = 0;
    __asm volatile("dsb" ::: "memory");
    BETA_GAME_TRACE_WORD = BETA_GAME_TRACE_SIGNATURE | beta_game_reset_flags() << 8 | BETA_GAME_TRACE_CORE;
    beta_game_stack_arm();
    uint8_t format, draw_prepare;
    BetaNorResult result = beta_game_load(arena, game.entry, &game.state, &format, &draw_prepare);
    if (result == BETA_NOR_OK && game.phase == LOADING) {
        game.timing = format;
        if (format >= BETA_GAME_BANKED) {
            const unsigned init = game.entry[INIT_ENTRY];
            const uint8_t step = (uint8_t)game.entry[STEP_ENTRY], draw = (uint8_t)game.entry[DRAW_ENTRY];
            game.banks.step = step;
            game.banks.draw = draw;
            game.banks.loaded = UINT8_MAX;
            if (format >= BETA_GAME_FULLSCREEN) game.banks.prepare = draw_prepare;
            else game.banks.margins = false;
            result = beta_external_game_claim();
            if (result == BETA_NOR_OK) {
                game.banks.native_draw = false;
                if (format >= BETA_GAME_TILED) {
                    result = select_bank(draw);
                    if (result == BETA_NOR_OK) {
                        game.banks.native_draw = tile_draw_bridge();
                        if (format == BETA_GAME_PREPARED && !game.banks.native_draw)
                            result = BETA_NOR_RANGE;
                    }
                }
                if (result == BETA_NOR_OK && game.phase == LOADING) {
                    beta_game_trace_stage(BETA_GAME_TRACE_INIT_BANK);
                    result = select_bank(init);
                }
                if (result == BETA_NOR_OK && game.phase == LOADING) {
                    const GameAssets assets = bank_assets(true);
                    beta_game_trace_stage(BETA_GAME_TRACE_INIT_CALL);
                    if (!call_bank_prepare(BANK_ENTRY(bank_metadata.entry, Prepare), &assets))
                        result = BETA_NOR_BUSY;
                }
                beta_nor_release();
            }
        } else {
            beta_game_trace_stage(BETA_GAME_TRACE_INIT_CALL);
            const uint32_t irq = pause_matrix_irq();
            ENTRY(INIT_ENTRY, Init)(game.state);
            resume_matrix_irq(irq);
        }
    }

    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    const bool loading = game.phase == LOADING;
    if (loading && result == BETA_NOR_OK) {
        beta_game_trace_stage(BETA_GAME_TRACE_OUTPUT);
        (void)beta_game_save_result();
        game.keys = game.pressed = 0;
        game.receipt = 0;
        game.frame_started = 0;
        game.row = 0;
        game.deadline = frame_clock();
        game.releases = 31;
        beta_game_begin_output();
        if (format >= BETA_GAME_TILED) {
            beta_lcd_game_reset_history();
            beta_game_tile_invalidate();
        }
        game.phase = ACTIVE;
    } else if (loading) {
        // In HOLDING this byte counts failed reads. ACTIVE reuses it for save receipts.
        if (result == BETA_NOR_IO && ++game.receipt < MAX_BANK_FAILURES) result = BETA_NOR_BUSY;
        game.phase = HOLDING;
    }
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
    return loading ? result : BETA_NOR_BUSY;
}

void beta_game_stop(void)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    // Keep pending neutral reports when an endpoint was busy. The HID
    // wrapper retries any ordinary data after accepting that release.
    game.phase = CLOSED;
    game.keys = game.pressed = 0;
    game.timing = 0;
    game.row = game.frame_started = game.receipt = 0;
    beta_game_verify_installed_cancel();
    /* Keep the Fn+G latch until G is released, so its up event is consumed. */
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
}

unsigned beta_game_hid_pending(void) { return game.releases; }
void beta_game_hid_sent(unsigned kind) { game.releases &= (uint8_t)~kind; }

static void handle_request(uint32_t request, void *state)
{
    if (request == SAVE_GAME) {
        beta_game_trace_stage(BETA_GAME_TRACE_SAVE);
        if (!beta_game_save(state)) game.receipt = 4;
    } else if (request == LOAD_GAME) {
        beta_game_trace_stage(BETA_GAME_TRACE_RESTORE);
        game.receipt = beta_game_restore(state) ? 2 : 4;
    }
}

__attribute__((noinline, minsize)) static void trace_bank_result(unsigned index)
{
    const uint32_t trace = BETA_GAME_TRACE_WORD;
    const uint8_t stage = (uint8_t)trace == BETA_GAME_TRACE_RESOURCE_READ ?
        BETA_GAME_TRACE_BANK_READ_ERROR : BETA_GAME_TRACE_BANK_RETURN;
    BETA_GAME_TRACE_WORD = (trace & ~0xFFu) | stage | index;
}

__attribute__((noinline, minsize)) static bool service_bank(void)
{
    const bool step = game.frame_started == RUN_STEP_BANK;
    const unsigned format = game_format();
    const bool full_width = format >= BETA_GAME_FULLSCREEN;
    const bool prepare = full_width && game.frame_started == PREPARE_DRAW_BANK &&
                         game.banks.prepare != UINT8_MAX;
    const bool native_draw = !step && !prepare && game.banks.native_draw;
    if (beta_external_game_claim() != BETA_NOR_OK) return false;

    // Merge adjacent wide-format step banks under one read lease. Give the
    // existing LCD worker its next scheduling opportunity after two banks.
    const bool wide_game = format == BETA_GAME_PREPARED;
    unsigned jobs = step && wide_game ? 2u : 1u;
    do {
        beta_game_trace_stage(BETA_GAME_TRACE_BANK_LOAD);
        const unsigned index = step ? game.banks.next : prepare ? game.banks.prepare : game.banks.draw;
        BetaNorResult result = BETA_NOR_OK;
        if (native_draw) game.banks.loaded = UINT8_MAX; // The atlas shares the executable arena.
        else result = select_bank(index);
        if (result != BETA_NOR_OK || !beta_game_active()) {
            beta_nor_release();
            if (result == BETA_NOR_RANGE || result == BETA_NOR_UNSUPPORTED) beta_game_end_session();
            return false;
        }
        const GameAssets assets = bank_assets(step || prepare || format < BETA_GAME_TILED);
        if (!step) {
            bool ready = true;
            if (prepare) {
                if (wide_game) ((GameTileFrame *)(void *)assets.row_tail)->follow = 0;
                capture_prepare_clocks();
                const uint8_t vector_map = *(volatile const uint32_t *)(uintptr_t)0x40060024u & 7u;
                beta_game_trace_stage(BETA_GAME_TRACE_PREPARE_IVTM | vector_map);
                const Prepare prepare_frame = BANK_ENTRY(bank_metadata.entry, Prepare);
                if (format >= BETA_GAME_TILED) {
                    const unsigned prepared = beta_game_prepare_frame(bank_state, &assets, prepare_frame);
                    if (prepared == PREPARE_SRAM_INVALID) {
                        beta_nor_release();
                        beta_game_end_session();
                        return false;
                    }
                    ready = prepared != 0;
                } else {
                    ready = call_bank_prepare(prepare_frame, &assets);
                }
                if (beta_game_trace_current_stage() != BETA_GAME_TRACE_RESOURCE_READ)
                    beta_game_trace_stage(BETA_GAME_TRACE_PREPARE_RETURN | vector_map);
            } else if (format >= BETA_GAME_TILED) {
                beta_game_trace_stage(BETA_GAME_TRACE_TILE_PREPARE);
                ready = beta_game_tile_prepare(&assets, format == BETA_GAME_PREPARED);
                if (ready) {
                    if (native_draw) {
                        beta_game_tile_classify_rows(&assets);
                        game.row = 0;
                    }
                    else beta_game_tile_invalidate();
                }
            } else if (!full_width && bank_metadata.prepare != UINT16_MAX) {
                ready = call_bank_prepare(BANK_ENTRY(bank_metadata.prepare, Prepare), &assets);
            }
            beta_nor_release();
            if (!ready) return false;
            if (beta_game_active())
                game.frame_started = prepare ? LOAD_DRAW_BANK : native_draw ? DRAW_WHOLE_ROWS : DRAW_ROWS;
            return true;
        }

        beta_game_stack_sample();
        beta_game_trace_stage(BETA_GAME_TRACE_BANK_STEP | (uint8_t)index);
        const uintptr_t entry = (uintptr_t)arena + bank_metadata.entry + 1u;
        const uint32_t irq = pause_matrix_irq();
        const uint32_t request = beta_game_call_bank(bank_state, game.buttons, &assets, entry);
        resume_matrix_irq(irq);
        trace_bank_result(index);
        if (!beta_game_active() || (format >= BETA_GAME_TILED && request == RETRY_GAME_IO)) {
            beta_nor_release();
            return false;
        }
        if ((request & ~0xFFu) != BANK_JUMP) {
            beta_nor_release();
            handle_request(request, bank_state);
            game.banks.hops = 0;
            game.frame_started = request != KEEP_FRAME && game.receipt != 2u ? PREPARE_DRAW_BANK : 0;
            return true;
        }
        if (++game.banks.hops >= (wide_game ? MAX_WIDE_STEP_BANKS : MAX_STEP_BANKS)) {
            beta_nor_release();
            beta_game_end_session();
            return false;
        }
        game.banks.next = (uint8_t)request;
    } while (--jobs);
    beta_nor_release();
    return true;
}

__attribute__((noinline, minsize)) static bool draw_frame_region(void)
{
    unsigned budget = 4096;
    unsigned first = game.row;
    const bool whole_row = game.frame_started == DRAW_WHOLE_ROWS;
    const GameAssets assets = bank_assets(!whole_row);
    unsigned x = 0, width = WIDTH;
    unsigned column = game.banks.hops;
    unsigned next_column = GAME_TILE_BLOCK_COLUMNS;
    uint16_t color = 0;
    bool solid = false;
    while (whole_row && first < HEIGHT) {
        next_column = beta_game_tile_block(first, column, &x, &width);
        if (!width) {
            // All row pairs in this band use the same dirty mask.
            first = (first | (GAME_TILE_BLOCK_ROWS - 1u)) + 1u;
            column = 0;
            continue;
        }
        solid = beta_game_tile_solid_pair(&assets, first, &color);
        if (!beta_lcd_game_skip_rows(first, solid && !column &&
                                    next_column == GAME_TILE_BLOCK_COLUMNS, color)) break;
        first += FULL_ROWS_PER_JOB;
        if ((first & (GAME_TILE_BLOCK_ROWS - 1u)) == 0u) column = 0;
    }
    if (first >= HEIGHT) goto complete_frame;
    game.row = (uint8_t)first;
    game.banks.hops = (uint8_t)column;
    unsigned end = first + FULL_ROWS_PER_JOB;
    if (end > HEIGHT) end = HEIGHT;
    bool needs_nor = !solid && (!whole_row || beta_game_tile_needs_nor(&assets, first));
    // The native renderer can batch across bands with the same LCD window.
    const unsigned next_band = (first | (GAME_TILE_BLOCK_ROWS - 1u)) + 1u;
    const unsigned band_end = column || next_column < GAME_TILE_BLOCK_COLUMNS ?
                              next_band : first + WIDE_LCD_ROWS_PER_JOB;
    while (whole_row && !game.banks.short_lcd_batch && end < HEIGHT &&
           end < band_end) {
        if ((end & (GAME_TILE_BLOCK_ROWS - 1u)) == 0u) {
            unsigned next_x, next_width;
            if (beta_game_tile_block(end, 0, &next_x, &next_width) != GAME_TILE_BLOCK_COLUMNS ||
                !next_width || x != next_x || width != next_width) break;
        }
        uint16_t next_color;
        const bool next_solid = beta_game_tile_solid_pair(&assets, end, &next_color);
        if (next_solid != solid || (solid && next_color != color) ||
            beta_lcd_game_skip_rows(end, solid && !column &&
                                    next_column == GAME_TILE_BLOCK_COLUMNS, color)) break;
        if (!solid && !needs_nor) needs_nor = beta_game_tile_needs_nor(&assets, end);
        end += FULL_ROWS_PER_JOB;
    }
    if (end > HEIGHT) end = HEIGHT;
    if (needs_nor && beta_external_game_claim() != BETA_NOR_OK) return false;
    if (!beta_game_active()) {
        if (needs_nor) beta_nor_release();
        return true;
    }
    if (solid)
        for (unsigned i = 0; i < width; ++i) pixels[i] = color;
    const FullDraw draw = BANK_ENTRY(bank_metadata.entry, FullDraw);
    const GameTileFrame *const frame = (const GameTileFrame *)(const void *)assets.row_tail;
    // The clipped left cell and the base offset have the same parity.
    // Every complete 16-pixel cell then starts on a word boundary.
    uint16_t *const row_pixels = pixels + (whole_row && !solid ? (frame->scene.map_x & 1u) : 0u);
    // Small dirty rectangles fit in the existing row buffer. Prepare them
    // completely before opening RAMWR. Wider rectangles share one window.
    const unsigned area = width * (end - first);
    const bool staged = whole_row && !solid && area <= WIDTH;
    if (whole_row && !solid) {
        const unsigned ready = staged ? end : first + 1u;
        for (unsigned row = first; row < ready; ++row) {
            if (!beta_game_tile_draw_region(row_pixels + (row - first) * width, row, x, width, &assets)) {
                if (needs_nor) beta_nor_release();
                game.banks.short_lcd_batch = true;
                return false;
            }
        }
    }
    if (!beta_game_active() || !beta_lcd_game_begin_rect(x, width, first, end, &budget)) {
        if (needs_nor) beta_nor_release();
        return !beta_game_active();
    }
    bool sent = !staged || (beta_game_active() &&
        beta_lcd_game_send_span(row_pixels, area, true));
    for (unsigned row = staged ? end : first; sent && row < end && beta_game_active(); ++row) {
        if (solid) {
            sent = beta_lcd_game_send_span(pixels, width, row == first);
        } else if (whole_row) {
            sent = (row == first || beta_game_tile_draw_region(row_pixels, row, x, width, &assets)) &&
                   beta_game_active() && beta_lcd_game_send_span(row_pixels, width, row == first);
        } else {
            sent = call_bank_full_draw(draw, row, 0, &assets) &&
                   beta_game_active() && beta_lcd_game_send_span(pixels, LEFT_SPAN, row == first) &&
                   call_bank_full_draw(draw, row, LEFT_SPAN, &assets) &&
                   beta_game_active() && beta_lcd_game_send_span(pixels, WIDTH - LEFT_SPAN, false);
        }
    }
    const bool complete = beta_lcd_game_end();
    if (needs_nor) beta_nor_release();
    if (!beta_game_active()) return true;
    // The writer closed the failed window. Resume from its first row with
    // the shorter transfer, keeping the scene at the same simulation step.
    if (!complete || !sent) {
        game.banks.short_lcd_batch = true;
        return false;
    }
    if (solid && width == WIDTH)
        for (unsigned row = first; row < end; row += FULL_ROWS_PER_JOB)
            beta_lcd_game_record_solid(row);
    if (!beta_game_active()) return true;
    if (next_column < GAME_TILE_BLOCK_COLUMNS && (end == next_band || end == HEIGHT)) {
        game.row = (uint8_t)(first & ~(GAME_TILE_BLOCK_ROWS - 1u));
        game.banks.hops = (uint8_t)next_column;
        return true;
    }
    if (end < HEIGHT) {
        if (end >= next_band) game.banks.hops = 0;
        game.row = (uint8_t)end;
        return true;
    }

complete_frame:
    if (whole_row && beta_game_active()) beta_game_tile_commit();
    game.banks.hops = 0;
    game.row = 0;
    game.frame_started = 0;
    return true;
}

__attribute__((minsize)) bool beta_game_frame(void)
{
    if (!beta_game_active()) return true;
    // All bounded LCD jobs of a frame use the same prepared scene. The next
    // input sample and simulation step start after the last job commits it.
    if (!game.frame_started) {
        const uint32_t now = frame_clock();
        const int late = frame_lateness(now);
        if (late < 0) return true;
        advance_frame(now, (unsigned)late);
        const uint32_t buttons = take_buttons() | (uint32_t)game.receipt << 16 |
            beta_game_save_result();
        game.receipt = 0;
        if (game_format() >= BETA_GAME_BANKED) {
            game.buttons = buttons;
            game.banks.next = game.banks.step;
            game.banks.hops = 0;
            game.banks.short_lcd_batch = false;
            game.frame_started = RUN_STEP_BANK;
        } else {
            const uint32_t irq = pause_matrix_irq();
            const uint32_t request = ENTRY(STEP_ENTRY, Step)(game.state, buttons);
            resume_matrix_irq(irq);
            if (!beta_game_active()) return true;
            handle_request(request, game.state);
            game.frame_started = DRAW_ROWS;
        }
    }
    if (game.frame_started != DRAW_ROWS && game.frame_started != DRAW_WHOLE_ROWS) return service_bank();
    if (game_format() >= BETA_GAME_FULLSCREEN) return draw_frame_region();
    /* Keep the simulation frozen until every row from this frame is sent. */
    for (unsigned i = 0; i < 2 && beta_game_active(); ++i) {
        if (game_format() >= BETA_GAME_BANKED) {
            if (beta_external_game_claim() != BETA_NOR_OK) return false;
            const GameAssets assets = bank_assets(true);
            const uint32_t irq = pause_matrix_irq();
            BANK_ENTRY(bank_metadata.entry, BankDraw)(bank_state, pixels, game.row, 1, &assets);
            resume_matrix_irq(irq);
            beta_nor_release();
        } else {
            const uint32_t irq = pause_matrix_irq();
            ENTRY(DRAW_ENTRY, Draw)(game.state, pixels, game.row, 1);
            resume_matrix_irq(irq);
        }
        if (!beta_game_active()) return true;
        const bool sent = game_format() >= BETA_GAME_BANKED ? beta_lcd_game_view(game.row, pixels, !game.banks.margins) :
                                       beta_lcd_game_row(game.row, pixels);
        if (!sent) return false;
        if (++game.row == HEIGHT) {
            if (game_format() >= BETA_GAME_BANKED) game.banks.margins = true;
            game.row = game.frame_started = 0;
            break;
        }
    }
    return true;
}
