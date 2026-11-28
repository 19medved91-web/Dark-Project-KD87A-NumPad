#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include "fn_bindings.h"
#include "key_remap.h"
#include "macro_kd.h"
#include "rgb_control.h"
#include "rgb_engine.h"
#include "fn_state.h"
#include "version_mask.h"
#include "lcd_resources.h"
#include "lcd_assets.h"
#include "lcd_theme.h"
#include "lcd_frame.h"
#include "profile_playback.h"
#include "animation_playback.h"
#include "clock_frames.h"
#include "calculator.h"
#include "game_runtime.h"
#include "game_storage.h"
#include "game_hint_mask.h"
#include "nor_clear.h"
#include "device_ram.h"
#include "sram_layout.h"
#define FN_MATRIX_MAP_IMPLEMENTATION
#include "fn_matrix_map.h"
#include "external_layout.h"
#include "kd_runtime_support.h"

#define STOCK_BYTE(address) (*(volatile uint8_t *)(uintptr_t)(address))
#define STOCK_HALF(address) (*(volatile uint16_t *)(uintptr_t)(address))
#define STOCK_WORD(address) (*(volatile uint32_t *)(uintptr_t)(address))
#define STOCK_CALL(address, type) ((type)(uintptr_t)((address) | 1u))

typedef void (*StockQueueJob)(unsigned job);
typedef void (*StockAction)(void);
typedef void (*StockRtcRead)(unsigned device, unsigned start, unsigned count);

typedef struct {
    uint16_t offset;
    uint8_t x, y, width, height;
} OverlayMask;

typedef enum {
    NOTICE_RESTORED,
    NOTICE_RESTORE_MORE,
    NOTICE_RESTORE_RETRY,
} NoticeRestore;

enum {
    OVERLAY_JOB = 0xFE,
    RESTORE_JOB = 0xFD,
    OVERLAY_NONE = 0,
    OVERLAY_VERSION = 1,
    OVERLAY_CALCULATOR = 4,
    OVERLAY_CALCULATOR_FULL = 8,
    OVERLAY_CALCULATOR_PIXELS = OVERLAY_CALCULATOR | OVERLAY_CALCULATOR_FULL,
    OVERLAY_GAME_HINT = 16,
    OVERLAY_GAME_FRAME = 32,
    CALC_CLOSED = 0,
    CALC_HOLDING,
    CALC_READY,
    CALC_ACTIVE,
    CALC_HOLD_MS = 3000,
    CALC_LEASE_MS = 1000,
    CALC_QUEUE_SIZE = 8,
    LCD_QUEUE_SIZE = 100,
    LCD_WIDTH = 240,
    LCD_HEIGHT = 135,
    LCD_ROW_BYTES = LCD_WIDTH / 8,
    VERSION_ROWS_PER_JOB = 3,
    RESET_ROWS_PER_JOB = 2,
    NOTICE_ROWS_PER_JOB = 4,
    NOTICE_UNINITIALIZED = 0,
    NOTICE_NEEDS_DRAW = 1,
    NOTICE_VISIBLE = 2,
    HOLD_TICKS = 15,
    SPI_BUSY = 1u << 4,
    DMA_COMPLETE = 1u << 5,
    SPI0_CLOCK = 1u << 12,
    SPI1_CLOCK = 1u << 13,
    SPI_POLL_BUDGET = 4096,
    THEME_HEADER_BYTES = 32,
    THEME_PIXEL_BYTES = LCD_WIDTH * LCD_HEIGHT * 2,
    THEME_TILE_PIXELS = BETA_NOR_TRANSFER_BYTES / 2,
    THEME_CLOCK_SPAN_PIXELS = 60,
    THEME_CLOCK_MASKS = 11,
    THEME_WEEKDAY_MASKS = 7,
    THEME_DATE_MASKS = 43,
    THEME_CLOCK_SLICE_TICKS = 250,
    THEME_COLON_PHASE_TICKS = 10, // The native LCD countdown ticks every 100 ms.
    THEME_CLOCK_WEEKDAY_WITH_DIVIDER = 28,
    THEME_BLINK_OPEN_TICKS = 126,
    THEME_BLINK_CLOSED_TICKS = 2,
    THEME_INDICATORS = 4,
    THEME_INDICATOR_SIDE = 16,
    EYE_TAB = 0x80,
    EYE_SHIFT = 0x22,
    EYE_CONTROL = 0x11,
    EYE_CLOSE = 0x4C,
    SPRITE_IDLE = 0,
    SPRITE_ENTER,
    SPRITE_HOLD,
    SPRITE_LEAVE,
    SPRITE_RESTORE,
    SPRITE_PALETTE_BYTES = 30,
    TRACK_FORMAT = 4,
    TRACK_DMA_FORMAT = 5,
    TRACK_DMA_TABLE_FLOOR = 131040,
    TRACK_FRAME_FORMAT = 6,
    TRACK_OSD_FORMAT = 7,
    TRACK_DICTIONARY_FORMAT = 8,
    TRACK_COMPACT_CLOCK_FORMAT = 9,
    TRACK_GENERIC_FORMAT = 10,
    TRACK_ALPHA_BYTES = 8,
    TRACK_FRAME_BYTES = 8,
    TRACK_ENTRY_BYTES = 12,
    TRACK_STRIP_Y = 100,
    TRACK_STRIP_BYTES = LCD_WIDTH * (LCD_HEIGHT - TRACK_STRIP_Y) * 2,
    TRACK_NUM_LAYOUT_BYTES = (THEME_INDICATORS + 1) * 6,
    NUM_ROW_PRESENT = 1u,
    NUM_ROW_DIRTY = 2u,
    NUM_LOCK_DIRTY = 4u,
    NUM_LOCK = 2u,
    CLOCK_HOUR_TENS = 1u << 0,
    CLOCK_HOUR_ONES = 1u << 1,
    CLOCK_MINUTE_TENS = 1u << 2,
    CLOCK_MINUTE_ONES = 1u << 3,
    CLOCK_WEEKDAY = 1u << 4,
    CLOCK_DATE = 1u << 5,
    CLOCK_TIME = CLOCK_HOUR_TENS | CLOCK_HOUR_ONES | CLOCK_MINUTE_TENS | CLOCK_MINUTE_ONES,
    CLOCK_ALL = (1u << 6) - 1u,
};

typedef struct {
    uint8_t x, y, width, height;
} ThemeRect;

typedef struct {
    uint8_t x, y;
} ThemeCursor;

typedef struct {
    ThemeRect rect;
    uint8_t color[2];
} ThemeIndicator;

// The package order is WIN, CAPS, FN, INS. The bits match the RGB engine.
static const uint8_t theme_indicator_bits[THEME_INDICATORS] = {4u, 1u, 16u, 2u};
enum { THEME_INDICATOR_MASK = 4u | 1u | 16u | 2u };

typedef struct {
    uint32_t address;
    uint16_t elapsed, duration, next;
    uint8_t count, frame;
    bool due;
    uint8_t alpha[TRACK_ALPHA_BYTES];
    // Preserve the renderer SRAM layout; the driver owns LCD window state.
    uint8_t reserved_window[3];
} ThemeTrack;

typedef struct {
    uint8_t header[THEME_HEADER_BYTES];
    ThemeIndicator indicators[THEME_INDICATORS];
    ThemeCursor frame, patch, clock, indicator;
    uint32_t blink_offset;
    uint16_t clock_wait;
    uint8_t hour, minute, day, month, weekday, clock_dirty;
    uint8_t failures, blink_wait, colon_wait;
    uint8_t indicator_flags, indicators_dirty, indicator_slot;
    volatile bool header_loaded, loaded, rejected;
    bool full, clock_valid;
    volatile bool clock_due;
    bool blink_closed, blink_dirty, colon_second_phase, colon_dirty, timer_armed;
    volatile uint8_t display_status;
    uint16_t eye_frame, eye_tab_frame;
    uint8_t eye_keys, eye_target, eye_level, eye_pose;
    bool eye_running;
    ThemeTrack track;
} ThemeScreen;

typedef struct {
    ThemeRect rect, footprint;
    uint8_t palette[SPRITE_PALETTE_BYTES];
    uint32_t data;
    uint16_t bytes, packet, row_end;
    ThemeCursor cursor;
    volatile uint8_t request;
    uint8_t index, phase, wait, run_left, run_ink;
    bool dirty, muted;
    volatile uint8_t num_flags;
    uint8_t num_row;
    ThemeCursor num_cursor;
} ThemeAnimation;

typedef struct {
    uint8_t split, slot, date_next, value;
    bool active;
} ClockTransfer;
typedef struct {
    volatile uint32_t token, started, renewed;
    volatile uint8_t phase, write, read, visual;
    volatile uint8_t keys[CALC_QUEUE_SIZE];
    BetaCalculatorValue number;
    uint16_t top_dirty, bottom_dirty;
    uint8_t row;
    bool memory_dirty;
} CalculatorScreen;
#define calculator (*(CalculatorScreen *)(uintptr_t)BETA_CALCULATOR_ADDRESS)
_Static_assert(BETA_CALCULATOR_ADDRESS + sizeof(CalculatorScreen) <= BETA_CALCULATOR_END,
               "Calculator state exceeds its audited SRAM slot");
#define clock_transfer (*(ClockTransfer *)(uintptr_t)BETA_CLOCK_FRAME_STATE_ADDRESS)
_Static_assert(BETA_CLOCK_FRAME_STATE_ADDRESS + sizeof(ClockTransfer) <= BETA_CLOCK_FRAME_STATE_END,
               "Clock transfer overlaps its SRAM reservation");

// The old EP3 buffer no longer has a stock owner. The theme store reserves
// its initial bytes up to this address, and the renderer uses a separate slot.
#define THEME_STATE_ADDRESS 0x20000400u
#define THEME_ROW_ADDRESS 0x20000480u
#define THEME_NUM_INDICATOR_ADDRESS 0x200004F8u
#define theme (*(ThemeScreen *)(uintptr_t)THEME_STATE_ADDRESS)
#define theme_row ((uint8_t *)(uintptr_t)THEME_ROW_ADDRESS)
#define theme_num_indicator (*(ThemeIndicator *)(uintptr_t)THEME_NUM_INDICATOR_ADDRESS)
// Former profile event slot. Its data now live in the existing transport buffer.
#define theme_animation (*(ThemeAnimation *)(uintptr_t)0x20007C40u)
_Static_assert(sizeof(ThemeAnimation) <= 0x40u, "LCD animation overlaps resource state");
_Static_assert(sizeof(ThemeIndicator) * THEME_INDICATORS == BETA_THEME_INDICATORS_BYTES,
               "Theme indicator footer must match the NOR format");
_Static_assert(THEME_STATE_ADDRESS + sizeof(ThemeScreen) <= THEME_ROW_ADDRESS,
               "Theme renderer overlaps its row staging buffer");
_Static_assert(THEME_ROW_ADDRESS + 2u * THEME_CLOCK_SPAN_PIXELS <= THEME_NUM_INDICATOR_ADDRESS &&
               THEME_NUM_INDICATOR_ADDRESS + sizeof(ThemeIndicator) <= 0x20000500u,
               "Theme row staging exceeds its SRAM slot");

// Stock startup clears these bytes. The PRNG ends at 0x200027C8.
#define CHORD_DOWN STOCK_BYTE(0x200027C8u)
#define OVERLAY_PENDING STOCK_BYTE(0x200027C9u)
#define OVERLAY_ROW STOCK_BYTE(0x200027CAu)
#define OVERLAY_DIRTY STOCK_BYTE(OVERLAY_DIRTY_ADDRESS)
#define PHYSICAL_FN STOCK_BYTE(0x200027CCu)
#define FN_LOCK STOCK_BYTE(FN_LOCK_ADDRESS)
#define RESET_ARMED STOCK_BYTE(RESET_ARMED_ADDRESS)
#define ESC_CHORD_DOWN STOCK_BYTE(0x200027CFu)
#define DEL_CHORD_DOWN STOCK_BYTE(0x200027D0u)
#define NOTICE_STATE STOCK_BYTE(0x200027D2u)
// Startup workspace between the notice byte and the aligned Fn page word.
#define NOTICE_RESTORE_ROW STOCK_BYTE(0x200027D3u)
#define KEY_EVENT_DOWN STOCK_BYTE(0x20000048u)
#define MATRIX_POSITION STOCK_BYTE(0x20000044u)
#define HELD_FN_ROUTES ((volatile uint8_t *)(uintptr_t)BETA_HELD_FN_ROUTES_ADDRESS)
#define STOCK_KEY_HOLD STOCK_HALF(0x20000078u)
#define LCD_HOLD_TICKS STOCK_BYTE(0x20000227u)
#define STOCK_DIVIDER_PHASE STOCK_BYTE(0x20000006u)
#define LCD_WRITE_INDEX STOCK_BYTE(0x200001F4u)
#define LCD_READ_INDEX STOCK_BYTE(0x200001F5u)
#define LCD_MODE STOCK_BYTE(0x2000021Au)
#define LCD_DMA_READY STOCK_BYTE(0x20000241u)
#define LCD_DMA_TIMER STOCK_BYTE(0x20000242u)
#define SPI0_STATUS STOCK_WORD(0x4001C00Cu)
#define LCD_BACKLIGHT_CLEAR STOCK_WORD(0x40044028u)

__attribute__((used, section(".firmware_identity"))) static const char firmware_version[] = FIRMWARE_VERSION;
enum {
    VERSION_X = (LCD_WIDTH - VERSION_MASK_WIDTH) / 2,
    VERSION_Y = LCD_HEIGHT - VERSION_MASK_HEIGHT - 2,
    RESET_X = (LCD_WIDTH - RESET_MASK_WIDTH) / 2,
    RESET_Y = (LCD_HEIGHT - RESET_MASK_HEIGHT) / 2,
    NOTICE_Y = (LCD_HEIGHT - NOTICE_MASK_HEIGHT) / 2,
};
_Static_assert(VERSION_MASK_WIDTH <= LCD_WIDTH && VERSION_Y >= 103,
               "Version strip overlaps the stock indicators");
_Static_assert(RESET_MASK_WIDTH <= LCD_WIDTH && RESET_MASK_HEIGHT <= LCD_HEIGHT,
               "Reset prompt exceeds the LCD");
_Static_assert(NOTICE_MASK_HEIGHT <= LCD_HEIGHT && LCD_WIDTH % 8 == 0,
               "Notice exceeds the LCD");
_Static_assert(NOTICE_Y >= RESET_Y && NOTICE_Y + NOTICE_MASK_HEIGHT <= RESET_Y + RESET_MASK_HEIGHT,
               "Reset prompt must cover the default notice rows");
_Static_assert((unsigned)LCD_HEIGHT == (unsigned)BETA_NOR_CLEAR_LCD_ROWS,
               "Maintenance must overwrite each visible LCD row");
_Static_assert(VERSION_MASK_WIDTH % 8 == 0 && RESET_MASK_WIDTH % 8 == 0 &&
               (unsigned)LCD_ROW_BYTES <= (unsigned)BETA_NOR_TRANSFER_BYTES,
               "LCD bitmap rows must fit a single NOR read");
_Static_assert(BETA_HELD_FN_ROUTES_ADDRESS + FN_SLOTS <= BETA_MATRIX_SNAPSHOT_ADDRESS,
               "Held Fn routes overlap the matrix snapshot");

static const OverlayMask version_overlay = {
    BETA_VERSION_MASK_OFFSET, VERSION_X, VERSION_Y, VERSION_MASK_WIDTH, VERSION_MASK_HEIGHT,
};
static const OverlayMask reset_overlay = {
    BETA_RESET_MASK_OFFSET, RESET_X, RESET_Y, RESET_MASK_WIDTH, RESET_MASK_HEIGHT,
};

static NoticeRestore restore_main_screen(bool incremental);
static void post_overlay_job(unsigned job);
static void theme_track_tick(void);
static NoticeRestore service_profile(void);
static uint32_t theme_track_storage(void);
static uint32_t theme_track_table(void);
static uint32_t theme_clean_dma_strip(void);
static uint32_t theme_clock_cache(void);
static NoticeRestore finish_clock_transfer(void);
static ThemeRect sprite_area(ThemeRect rect, unsigned index);
static bool erase_notice_ink(unsigned y);
static bool theme_num_layouts(void)
{
    return theme.header[4] >= TRACK_OSD_FORMAT ||
           (theme.header[4] >= TRACK_FORMAT && (beta_theme_features(theme.header) & BETA_THEME_PANEL) != 0);
}

static bool theme_num_layout_pending(void)
{
    return theme_num_layouts() &&
           ((theme_animation.num_row & NUM_ROW_DIRTY) != 0 ||
            ((theme_animation.num_row ^ theme_animation.num_flags) & NUM_ROW_PRESENT) != 0);
}

static bool theme_num_pending(void)
{
    return theme_num_layouts() &&
           (theme_num_layout_pending() || (theme_animation.num_row & NUM_LOCK_DIRTY) != 0);
}

static bool movie_mode(void)
{
    return theme.header_loaded && beta_theme_is_movie(theme.header);
}

bool beta_theme_has_prepared_footer(void)
{
    return theme.loaded && !theme.rejected && !movie_mode() && theme.header[4] >= TRACK_OSD_FORMAT;
}

bool beta_theme_num_layout_selected(void)
{
    return theme.loaded && !theme.rejected && theme_num_layouts() &&
           (theme_animation.num_row & NUM_ROW_PRESENT) != 0;
}

static bool theme_work_pending(void)
{
    if (!beta_theme_ready() || theme.rejected) return false;
    if (movie_mode()) return !theme.loaded || beta_animation_due();
    if (beta_profile_pending() || clock_transfer.active) return true;
    if (theme_animation.phase != SPRITE_IDLE)
        return theme_animation.dirty || theme_animation.request != 0 || theme.track.due;
    return !theme.loaded || theme.full || theme.clock_due || theme.clock_dirty ||
           theme.blink_dirty || theme.colon_dirty || theme.indicators_dirty != 0 ||
           theme_animation.request != 0 || theme_num_pending();
}

unsigned beta_theme_display_status(void)
{
    if (!beta_theme_ready()) return BETA_THEME_DISPLAY_NONE;
    const unsigned status = theme.display_status;
    return status == BETA_THEME_DISPLAY_NONE ? BETA_THEME_DISPLAY_PENDING : status;
}

void single_screen_start(void)
{
    beta_profile_cancel();
    beta_profile_init();
    clock_transfer = (ClockTransfer){0};
    kd_bytes_zero(&theme, sizeof(theme));
    kd_bytes_zero(&theme_animation, sizeof(theme_animation));
    NOTICE_STATE = NOTICE_UNINITIALIZED;
    LCD_BACKLIGHT_CLEAR = 1u << 16;
    STOCK_CALL(0xEFE6u, StockAction)();
    LCD_DMA_READY = 1;
    LCD_DMA_TIMER = 0;
    LCD_MODE = 1;
    OVERLAY_PENDING = OVERLAY_NONE;
    OVERLAY_DIRTY = 0;
    NOTICE_RESTORE_ROW = 0;
    LCD_WRITE_INDEX = 0;
    LCD_READ_INDEX = 0;
    NOTICE_STATE = NOTICE_NEEDS_DRAW;
    LCD_HOLD_TICKS = restore_main_screen(false) == NOTICE_RESTORED ? 0 : 1;
    if (theme_work_pending()) post_overlay_job(RESTORE_JOB);
}

void beta_kd_start(void)
{
    kd_bytes_zero(&calculator, sizeof(calculator));
    beta_game_runtime_init();
    beta_lcd_frame_init();
    beta_profile_init();
    clock_transfer = (ClockTransfer){0};
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot) {
        HELD_FN_ROUTES[slot] = 0;
    }
    beta_nor_bus_init();
    STOCK_CALL(0x6D18u, StockAction)();
    beta_external_init();
    beta_lcd_assets_init();
    beta_theme_init();
    beta_rgb_start();
    beta_fn_transport_init();
    beta_fn_storage_load();
    beta_keymap_init();
    beta_macro_init();
    STOCK_CALL(0xD62u, StockAction)();
}

bool beta_fn_routes_idle(void)
{
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot) {
        if (HELD_FN_ROUTES[slot] != 0) {
            return false;
        }
    }
    return true;
}

static uint32_t lcd_queue_lock(void)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    return mask;
}

static void lcd_queue_unlock(uint32_t mask)
{
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
}

static void invalidate_num_lock(void)
{
    const uint32_t mask = lcd_queue_lock();
    if ((theme_animation.num_row & NUM_ROW_PRESENT) != 0)
        theme_animation.num_row |= NUM_LOCK_DIRTY;
    lcd_queue_unlock(mask);
}

static bool queue_job(unsigned job)
{
    // Keep the capacity check and native bounded enqueue indivisible across
    // the periodic, foreground and interrupt producers of the shared queue.
    const uint32_t mask = lcd_queue_lock();
    const unsigned write = LCD_WRITE_INDEX;
    const unsigned next = write + 1u == LCD_QUEUE_SIZE ? 0 : write + 1u;
    if (write >= LCD_QUEUE_SIZE || next == LCD_READ_INDEX) {
        lcd_queue_unlock(mask);
        return false;
    }
    STOCK_CALL(0xFF10u, StockQueueJob)(job);
    lcd_queue_unlock(mask);
    return true;
}

// Replaces the retired animation call in the SAME native periodic slot0x4DC.
// This is the SysTick-derived2ms foreground path, not a new ISR or timer.
// Only a due HOLD posts a one-shot worker job; no NOR/LCD work occurs here.
void beta_theme_movie_tick(void)
{
    if (beta_game_busy()) {
        if (beta_game_due() && LCD_WRITE_INDEX == LCD_READ_INDEX) post_overlay_job(OVERLAY_JOB);
        return;
    }
    if (calculator.phase != CALC_CLOSED || !movie_mode() || !beta_animation_wake_due()) return;
    const uint32_t mask = lcd_queue_lock();
    if (movie_mode() && theme.loaded && !theme.rejected && beta_theme_ready() &&
        !beta_nor_clear_locked() && STOCK_BYTE(0x200001E6u) == 0 &&
        calculator.phase == CALC_CLOSED &&
        OVERLAY_PENDING == OVERLAY_NONE && OVERLAY_DIRTY == 0 && RESET_ARMED == 0 &&
        beta_animation_wake_due() && queue_job(RESTORE_JOB))
        beta_animation_wake_queued();
    lcd_queue_unlock(mask);
}

static void post_overlay_job(unsigned job)
{
    // A full native queue gets another attempt from the existing LCD timer.
    LCD_HOLD_TICKS = queue_job(job) ? 0 : 1;
}

/* Called under the existing short LCD queue lock. No pixel/SPI work here. */
static void calculator_close(void)
{
    if (calculator.phase == CALC_CLOSED) return;
    calculator.phase = CALC_CLOSED;
    calculator.token = 0;
    calculator.read = calculator.write = 0;
    if (OVERLAY_PENDING == OVERLAY_CALCULATOR) OVERLAY_PENDING = OVERLAY_NONE;
    if (!beta_nor_clear_locked()) post_overlay_job(RESTORE_JOB);
}

void beta_calculator_end_session(void)
{
    if (calculator.phase == CALC_CLOSED) return;
    const uint32_t mask = lcd_queue_lock();
    calculator_close();
    lcd_queue_unlock(mask);
}

static void calculator_expire(uint32_t now)
{
    if (calculator.phase == CALC_CLOSED) return;
    if ((uint32_t)(now - calculator.renewed) >= CALC_LEASE_MS ||
        (calculator.phase != CALC_ACTIVE && PHYSICAL_FN == 0)) {
        calculator_close();
    } else if (calculator.phase == CALC_HOLDING &&
               (uint32_t)(now - calculator.started) >= CALC_HOLD_MS) {
        calculator.phase = CALC_READY;
    }
}

static void calculator_wake(void)
{
    if (OVERLAY_PENDING == OVERLAY_CALCULATOR) return;
    OVERLAY_PENDING = OVERLAY_CALCULATOR;
    theme.timer_armed = false;
    post_overlay_job(OVERLAY_JOB);
}

unsigned beta_calculator_request(uint32_t tx, const uint8_t *body, unsigned size,
                                 uint8_t *reply, unsigned *length)
{
    enum { OK, FORMAT, STALE, RANGE, BUSY };
    if (tx != 0 || size != 8 || body[0] != 1 || body[1] > 6 || body[3] != 0)
        return FORMAT;
    const unsigned action = body[1], key = body[2];
    const uint32_t token = (uint32_t)body[4] | (uint32_t)body[5] << 8 |
                           (uint32_t)body[6] << 16 | (uint32_t)body[7] << 24;
    const bool probe = action == 0 || action == 6;
    if (probe != (token == 0) ||
        (action == 3 ? (key == 0 || key > 22) : key != 0)) return FORMAT;

    const uint32_t mask = lcd_queue_lock();
    const uint32_t now = beta_rgb_tick_time();
    calculator_expire(now);
    unsigned status = OK;
    if (action == 1 && calculator.phase == CALC_CLOSED) {
        if (PHYSICAL_FN == 0) status = STALE;
        else if (RESET_ARMED != 0 || OVERLAY_PENDING != OVERLAY_NONE ||
                 OVERLAY_DIRTY != 0 || NOTICE_STATE == NOTICE_UNINITIALIZED ||
                 STOCK_BYTE(0x200001E6u) != 0 || beta_theme_pending() ||
                 beta_lcd_assets_pending()) status = BUSY;
        else {
            calculator.token = token;
            calculator.started = calculator.renewed = now;
            calculator.visual = calculator.read = calculator.write = 0;
            calculator.phase = CALC_HOLDING;
            if (!movie_mode()) beta_profile_stop();
            calculator_wake();
        }
    } else if (action == 4 && calculator.phase == CALC_CLOSED) {
        /* The matching lease may have expired before an explicit close. */
    } else if (!probe && token != calculator.token) {
        status = STALE;
    } else if (action == 4) {
        calculator_close();
    } else if (action == 5 && calculator.phase != CALC_ACTIVE) {
        if (calculator.phase != CALC_READY || PHYSICAL_FN == 0) status = STALE;
        else {
            calculator.phase = CALC_ACTIVE;
            calculator.renewed = now;
            calculator_wake();
        }
    } else if (action == 3) {
        const unsigned write = calculator.write;
        const unsigned next = (write + 1u) % CALC_QUEUE_SIZE;
        if (calculator.phase != CALC_ACTIVE) status = STALE;
        else if (key == 11 && PHYSICAL_FN != 0) calculator_close();
        else if (next == calculator.read) status = BUSY;
        else {
            calculator.keys[write] = (uint8_t)key;
            calculator.write = (uint8_t)next;
            calculator.renewed = now;
            calculator_wake();
        }
    } else if (action == 2) {
        calculator.renewed = now;
    }
    if (status == OK) {
        const uint32_t current = calculator.token;
        reply[1] = 1;
        reply[2] = calculator.phase;
        reply[3] = PHYSICAL_FN != 0;
        for (unsigned i = 0; i < 4; ++i) reply[4 + i] = (uint8_t)(current >> (8u * i));
        *length = 8;
    }
    lcd_queue_unlock(mask);
    return status;
}

static void wake_theme(bool queued)
{
    if (calculator.phase != CALC_CLOSED || beta_game_busy() ||
        (queued && !theme.timer_armed) || OVERLAY_PENDING != OVERLAY_NONE ||
        OVERLAY_DIRTY != 0 || RESET_ARMED != 0) return;
    if (theme.timer_armed) {
        const uint8_t remaining = LCD_HOLD_TICKS;
        theme.timer_armed = false;
        if (theme_animation.phase != SPRITE_IDLE && theme.header[4] < TRACK_FORMAT) {
            theme_animation.wait += remaining;
        } else if (theme_animation.phase == SPRITE_IDLE) {
            theme.clock_wait += remaining;
            if (theme.blink_offset != 0 && theme.header[4] < 3) theme.blink_wait += remaining;
            if (theme.clock_valid) theme.colon_wait += remaining;
        }
    }
    post_overlay_job(RESTORE_JOB);
}

void beta_theme_event(unsigned index)
{
    if (index >= BETA_THEME_EVENT_COUNT || beta_nor_clear_locked() || !beta_theme_ready() ||
        !theme.loaded || theme.rejected || theme.header[4] < 3) return;
    if (beta_game_busy()) return;
    if (calculator.phase != CALC_CLOSED) {
        if (index >= 13u) theme_animation.muted = index == 13u;
        return;
    }
    if (movie_mode()) {
        if (index < BETA_THEME_MOVIE_PROFILE_COUNT) {
            if (!beta_theme_movie_has_profiles(theme.header)) return;
        } else if (index < 5u || !beta_theme_movie_has_media(theme.header)) return;
        if (index >= 13u) theme_animation.muted = index == 13u;
        if (OVERLAY_PENDING != OVERLAY_NONE || OVERLAY_DIRTY != 0 || RESET_ARMED != 0) return;
        beta_animation_media_event(index);
        // Reuse the existing one-shot wake. An active frame remains owned
        // until DONE; its normal completion path services the newer mailbox.
        beta_theme_movie_tick();
        return;
    }
    if (index >= 13u) theme_animation.muted = index == 13u;
    const bool queued = theme_work_pending();
    if (theme.header[4] >= TRACK_GENERIC_FORMAT ||
        (index < 3u && theme.header[4] >= TRACK_DMA_FORMAT) ||
        (index >= 5u && theme.header[4] >= TRACK_OSD_FORMAT)) {
        // Format 5 is the retired BE DMA representation. Reinstall as format 6.
        if (theme.header[4] < TRACK_FRAME_FORMAT) return;
        theme_animation.request = 0;
        if (theme_animation.phase != SPRITE_IDLE) {
            theme_animation.phase = SPRITE_RESTORE;
            theme_animation.footprint = sprite_area(theme_animation.rect, theme_animation.index);
            theme_animation.cursor = (ThemeCursor){0};
            theme_animation.dirty = true;
            theme.track.due = false;
        }
        const uint32_t storage = theme_track_storage();
        const bool clock = (beta_theme_features(theme.header) & BETA_THEME_PANEL) != 0;
        const uint32_t black = clock ? storage : theme_clean_dma_strip();
        beta_profile_request(index, theme_track_table(), black,
                             black + (clock ? THEME_PIXEL_BYTES : TRACK_STRIP_BYTES),
                             clock, theme.header[4]);
    } else {
        beta_profile_stop();
        theme_animation.request = (uint8_t)(index + 1u);
    }
    wake_theme(queued);
}

void beta_theme_mute_toggle(void)
{
    beta_theme_event(theme_animation.muted ? 14u : 13u);
}

static void theme_eye_target(void)
{
    const unsigned keys = theme.eye_keys;
    theme.eye_target = (keys & EYE_CLOSE) != 0 || (theme.indicator_flags & 1u) != 0 ? 16u :
                       (keys & EYE_CONTROL) != 0 ? 10u : (keys & EYE_SHIFT) != 0 ? 7u : 0u;
    if (theme.eye_target != theme.eye_level || (keys & EYE_TAB) != 0) theme.eye_running = true;
}

static void theme_eye_key(unsigned usage, bool down)
{
    const bool playable = theme.loaded && !theme.rejected && theme.header[4] >= 3 && theme.blink_offset != 0;
    unsigned bit;
    if (usage == 0x2Bu) {
        if (!down || !playable) return;
        bit = EYE_TAB;
        theme.eye_tab_frame = (uint16_t)(STOCK_WORD(0x4005C060u) & 0x7FFu);
    } else if (usage == 0x2Cu) {
        bit = 0x08u;
    } else {
        bit = 1u << (usage - 0xE0u);
    }
    // HID modifier bits are Ctrl, Shift and Alt for both sides.
    if (down) theme.eye_keys |= (uint8_t)bit;
    else theme.eye_keys &= (uint8_t)~bit;
    if (playable) theme_eye_target();
}

void beta_theme_eye_tick(void)
{
    if (beta_lcd_frame_active()) (void)beta_lcd_frame_poll();
    if (calculator.phase != CALC_CLOSED || beta_game_busy()) return;
    if (movie_mode()) {
        // HOLD deadlines use the native one-shot. Keep this older callback
        // only as the existing DMA/metadata and text-overlay wake-up path.
        if (beta_animation_holding() && OVERLAY_PENDING == OVERLAY_NONE &&
            OVERLAY_DIRTY == 0 && RESET_ARMED == 0) return;
        // Reuse the existing native LCD callback. No animation handler, timer,
        // per-row jobs or pixel work is added to the keyboard's main loop.
        if (!theme.rejected && beta_theme_ready() && !beta_nor_clear_locked() &&
            LCD_WRITE_INDEX == LCD_READ_INDEX && LCD_DMA_READY == 1 &&
            (beta_animation_busy() ||
             (RESET_ARMED == 0 && (OVERLAY_DIRTY == 0 || LCD_HOLD_TICKS == 0) &&
              beta_animation_due())))
            post_overlay_job(OVERLAY_PENDING != OVERLAY_NONE ? OVERLAY_JOB : RESTORE_JOB);
        return;
    }
    if ((beta_profile_pending() || clock_transfer.active ||
         theme_animation.num_cursor.x == UINT8_MAX) &&
        LCD_WRITE_INDEX == LCD_READ_INDEX && LCD_DMA_READY == 1 &&
        (OVERLAY_PENDING != OVERLAY_NONE ||
         (RESET_ARMED == 0 && (OVERLAY_DIRTY == 0 || LCD_HOLD_TICKS == 0))))
        post_overlay_job(OVERLAY_PENDING != OVERLAY_NONE ? OVERLAY_JOB : RESTORE_JOB);
    theme_track_tick();
    if (!theme.eye_running) return;
    const unsigned frame = STOCK_WORD(0x4005C060u) & 0x7FFu;
    const unsigned tab_age = (frame - theme.eye_tab_frame) & 0x7FFu;
    if (tab_age >= 323u && (theme.eye_keys & EYE_TAB) != 0) {
        theme.eye_keys &= (uint8_t)~EYE_TAB;
    }
    if (theme.blink_dirty || theme.full || beta_profile_pending() || clock_transfer.active ||
        theme_animation.num_cursor.x == UINT8_MAX || theme_animation.phase != SPRITE_IDLE ||
        OVERLAY_PENDING != OVERLAY_NONE || OVERLAY_DIRTY != 0 || RESET_ARMED != 0 ||
        ((frame - theme.eye_frame) & 0x7FFu) < 32u) return;
    theme.eye_frame = (uint16_t)frame;
    const unsigned level = theme.eye_level;
    unsigned target = theme.eye_target;
    if ((theme.eye_keys & EYE_TAB) != 0) {
        static const uint8_t curve[] = {0, 3, 6, 9, 11, 13, 15, 16, 16, 16, 15, 13, 11, 9, 6, 3, 0};
        const unsigned blink = curve[tab_age * 16u / 323u];
        if (blink > target) target = blink;
    }
    if (level < target) theme.eye_level += (uint8_t)((target - level + 1u) / 2u);
    else if (level > target) theme.eye_level -= (uint8_t)((level - target + 1u) / 2u);
    // A USB indicator callback may have changed the target during this
    // step. Acknowledge the live target atomically, not the older sample.
    const uint32_t mask = lcd_queue_lock();
    theme.eye_running = theme.eye_level != theme.eye_target || (theme.eye_keys & EYE_TAB) != 0;
    lcd_queue_unlock(mask);
    const unsigned pose = (theme.eye_level + 1u) / 2u;
    if (pose == theme.eye_pose) return;
    const bool queued = theme_work_pending();
    theme.eye_pose = (uint8_t)pose;
    theme.blink_dirty = true;
    wake_theme(queued);
}

static bool sprite_panel(void)
{
    return (beta_theme_features(theme.header) & BETA_THEME_PANEL) != 0;
}

static ThemeRect union_rect(ThemeRect a, ThemeRect b);

static ThemeRect sprite_area(ThemeRect rect, unsigned index)
{
    if (sprite_panel()) return (ThemeRect){0, 0, LCD_WIDTH, LCD_HEIGHT};
    if (theme.header[4] < TRACK_FORMAT) return rect;
    if (index >= 5u) {
        const ThemeRect locks = {0, TRACK_STRIP_Y, 104, LCD_HEIGHT - TRACK_STRIP_Y};
        return union_rect(rect, locks);
    }
    if (index < 3u && (beta_theme_features(theme.header) & BETA_THEME_PROFILE_COVER) != 0) {
        const ThemeRect digits = {theme.header[6], theme.header[7],
            4u * (theme.header[8] + theme.header[10]) + theme.header[11], theme.header[9]};
        return union_rect(rect, digits);
    }
    return rect;
}

static void start_overlay(unsigned overlay)
{
    beta_calculator_end_session();
    if (beta_nor_clear_locked() ||
        (overlay != OVERLAY_GAME_HINT && !beta_lcd_assets_ready())) return;
    if (!movie_mode()) beta_profile_stop();
    OVERLAY_ROW = 0;
    // A new overlay can change the range that the next restore will cover.
    NOTICE_RESTORE_ROW = 0;
    theme.patch = (ThemeCursor){0};
    theme.timer_armed = false;
    if (theme_animation.phase != SPRITE_IDLE) {
        theme_animation.phase = SPRITE_RESTORE;
        theme_animation.footprint = sprite_area(theme_animation.rect, theme_animation.index);
        theme_animation.dirty = true;
        theme_animation.cursor = (ThemeCursor){0};
    }
    if (theme.loaded) {
        clock_transfer.date_next = 0;
    theme.clock_due = true;
        if (theme.blink_closed) {
            theme.blink_closed = false;
            theme.blink_dirty = true;
        }
        theme.blink_wait = THEME_BLINK_OPEN_TICKS;
        if (theme.colon_second_phase) {
            theme.colon_second_phase = false;
            theme.colon_dirty = true;
        }
        theme.colon_wait = THEME_COLON_PHASE_TICKS;
    }
    OVERLAY_PENDING = (uint8_t)overlay;
    post_overlay_job(OVERLAY_JOB);
}

static void finish_game(void)
{
    const uint32_t mask = lcd_queue_lock();
    if (OVERLAY_PENDING == OVERLAY_GAME_HINT) OVERLAY_PENDING = OVERLAY_NONE;
    if (beta_game_active()) {
        beta_lcd_frame_cancel();
        beta_macro_game_hid(false);
        theme.patch = (ThemeCursor){0};
        NOTICE_RESTORE_ROW = 0;
        OVERLAY_DIRTY |= OVERLAY_GAME_FRAME;
    }
    beta_game_stop();
    lcd_queue_unlock(mask);
    if (!beta_nor_clear_locked()) post_overlay_job(RESTORE_JOB);
}

void beta_game_end_session(void)
{
    if (beta_game_busy()) finish_game();
}

void beta_game_begin_output(void)
{
    beta_profile_cancel();
    clock_transfer.active = false;
    beta_keymap_release_ordinary();
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot) HELD_FN_ROUTES[slot] = 0;
    STOCK_BYTE(0x200027D1u) = 0;
    ESC_CHORD_DOWN = CHORD_DOWN = DEL_CHORD_DOWN = 0;
    if (theme.eye_keys) {
        theme.eye_keys = 0;
        theme_eye_target();
    }
    beta_macro_game_hid(true);
    OVERLAY_PENDING = OVERLAY_NONE;
    OVERLAY_DIRTY |= OVERLAY_GAME_FRAME;
}

void beta_end_reset_prompt(void)
{
    RESET_ARMED = 0;
    STOCK_KEY_HOLD = 0;
    OVERLAY_PENDING = OVERLAY_NONE;
    theme.timer_armed = false;
    LCD_HOLD_TICKS = 0;
    if (OVERLAY_DIRTY != 0 || NOTICE_STATE == NOTICE_NEEDS_DRAW || theme_work_pending()) {
        post_overlay_job(RESTORE_JOB);
    }
}

// Called only for the raw F1 event. Returning true skips the native key
// action, including on the F1 release when Fn was released first.
static bool version_f1(bool effective_fn)
{
    if (KEY_EVENT_DOWN == 0) {
        const bool consumed = CHORD_DOWN != 0;
        CHORD_DOWN = 0;
        return consumed;
    }

    CHORD_DOWN = effective_fn;
    if (CHORD_DOWN != 0) {
        start_overlay(OVERLAY_VERSION);
    }
    return CHORD_DOWN != 0;
}

static bool take_chord_release(volatile uint8_t *chord_down)
{
    const bool consumed = *chord_down != 0;
    *chord_down = 0;
    return consumed;
}

bool beta_special_key(unsigned usage)
{
    const bool down = KEY_EVENT_DOWN != 0;
    beta_keymap_physical(MATRIX_POSITION, down);
    if (usage == 0xAF) {
        PHYSICAL_FN = down;
        if (!down && (calculator.phase == CALC_HOLDING || calculator.phase == CALC_READY))
            beta_calculator_end_session();
        if (!down && beta_game_holding() && !beta_game_due()) finish_game();
    }
    if (down && usage != 0x0Au && usage != 0xAF && beta_game_holding()) finish_game();
    if (usage == 0x0Au) {
        const bool may_start = calculator.phase == CALC_CLOSED &&
            RESET_ARMED == 0 && !beta_nor_clear_locked();
        const unsigned chord = beta_game_chord(down, PHYSICAL_FN != 0, may_start);
        if (chord == BETA_GAME_HINT) start_overlay(OVERLAY_GAME_HINT);
        else if (chord == BETA_GAME_LEAVE) finish_game();
        if (chord != BETA_GAME_PASS) return true;
    }
    if (beta_game_active()) {
        beta_game_input(usage, down);
        return true;
    }
    const bool effective_fn = PHYSICAL_FN != 0 || FN_LOCK != 0;
    const bool macro_consumed = beta_macro_key(MATRIX_POSITION, down, effective_fn);
    switch (usage) {
    case 0x2B:
    case 0x2C:
    case 0xE0:
    case 0xE1:
    case 0xE2:
    case 0xE4:
    case 0xE5:
    case 0xE6:
        theme_eye_key(usage, down);
        break;
    case 0xAF:
        return true;
    default:
        break;
    }
    if (macro_consumed) return true;
    switch (usage) {
    case 0x29:
        if (!down) {
            return take_chord_release(&ESC_CHORD_DOWN);
        }
        if (ESC_CHORD_DOWN != 0) {
            return true;
        }
        if (!effective_fn) {
            return false;
        }
        ESC_CHORD_DOWN = 1;
        FN_LOCK ^= 1u;
        beta_macro_fn_changed(PHYSICAL_FN != 0 || FN_LOCK != 0);
        return true;
    case 0x4C:
        if (!down) {
            if (RESET_ARMED != 0) {
                beta_end_reset_prompt();
            }
            return take_chord_release(&DEL_CHORD_DOWN);
        }
        if (DEL_CHORD_DOWN != 0) {
            return true;
        }
        if (!effective_fn) {
            return false;
        }
        DEL_CHORD_DOWN = 1;
        RESET_ARMED = 1;
        STOCK_KEY_HOLD = 30; // Same 100 ms countdown as stock Fn+Esc.
        start_overlay(OVERLAY_RESET);
        return true;
    case 0x3A:
        return version_f1(effective_fn);
    default:
        break;
    }

    if (down && !effective_fn) {
        goto ordinary_key;
    }
    const unsigned position = MATRIX_POSITION;
    if (position >= sizeof(fn_matrix_map)) {
        return false;
    }
    const unsigned slot = fn_matrix_map[position];
    if (slot >= FN_SLOTS) {
        return false;
    }
    const unsigned held = HELD_FN_ROUTES[slot];
    if (!down) {
        if (held == 0) {
            return false;
        }
        HELD_FN_ROUTES[slot] = 0;
        (void)beta_fn_action(held, false);
        return true;
    }
    if (held != 0) {
        return true;
    }
    // This slot owns a fixed chord. Legacy objects remain readable and retain
    // their original bytes, even if they used to bind a command to Left Win.
    const unsigned command = slot == RGB_WIN_SLOT ? FN_WIN_LOCK : beta_fn_object()[8 + slot * 2];
    if (command == 0 || command >= 32 || (FN_COMMAND_MASK & (UINT32_C(1) << command)) == 0) {
        goto ordinary_key;
    }
    HELD_FN_ROUTES[slot] = (uint8_t)command;
    (void)beta_fn_action(command, true);
    return true;

ordinary_key:
    // Insert indication follows the effective ordinary usage after remapping.
    return false;
}

void beta_run_reset(void)
{
    beta_end_reset_prompt();
    FN_LOCK = 0;
    beta_fn_actions_factory_reset();
    beta_fn_request_factory_reset();
    beta_rgb_factory();
    beta_macro_factory_reset();
}

static bool lcd_available(void)
{
    const uint32_t clocks = STOCK_WORD(0x4005E000u);
    const bool ready = !beta_lcd_frame_active() && STOCK_BYTE(0x200001E6u) == 0 && (clocks & SPI0_CLOCK) != 0 &&
           (STOCK_WORD(0x4001C000u) & 1u) != 0 &&
           (STOCK_WORD(0x4001C024u) & 1u) == 0 &&
           (STOCK_WORD(0x4001C014u) & DMA_COMPLETE) == 0 &&
           (SPI0_STATUS & SPI_BUSY) == 0 &&
           ((clocks & SPI1_CLOCK) == 0 || (STOCK_WORD(0x4005800Cu) & SPI_BUSY) == 0);
    return ready;
}

static uint16_t changed_cells(const char *before, const char *after)
{
    uint16_t changed = 0;
    for (unsigned i = 0; i < BETA_CALC_TEXT_CELLS; ++i)
        if (before[i] != after[i]) changed |= (uint16_t)(1u << i);
    return changed;
}

static bool calculator_draw_cell(unsigned field, const char *text, uint16_t *dirty)
{
    unsigned cell = 0;
    while ((*dirty & (1u << cell)) == 0) ++cell;
    if (!beta_calculator_cell(field, cell, text[cell])) return false;
    *dirty &= (uint16_t)~(1u << cell);
    return true;
}

static void calculator_draw(void)
{
    enum { ROWS_PER_JOB = 2 };
    const uint32_t mask = lcd_queue_lock();
    calculator_expire(beta_rgb_tick_time());
    if (calculator.phase == CALC_CLOSED || OVERLAY_PENDING != OVERLAY_CALCULATOR) {
        lcd_queue_unlock(mask);
        return;
    }
    if (!lcd_available()) {
        LCD_HOLD_TICKS = 1;
        lcd_queue_unlock(mask);
        return;
    }
    const uint32_t token = calculator.token;
    const unsigned visual = calculator.phase == CALC_ACTIVE ? CALC_ACTIVE : CALC_HOLDING;
    const bool redraw = visual != calculator.visual;
    if (redraw) {
        calculator.visual = (uint8_t)visual;
        calculator.row = visual == CALC_ACTIVE ? 0 : BETA_CALC_PANEL_Y;
    }
    unsigned key = 0;
    if (visual == CALC_ACTIVE && calculator.read != calculator.write) {
        key = calculator.keys[calculator.read];
        calculator.read = (calculator.read + 1u) % CALC_QUEUE_SIZE;
    }
    unsigned row = calculator.row;
    /* A close during pixel transfer must restore even the partly painted panel. */
    if ((OVERLAY_DIRTY & OVERLAY_CALCULATOR_PIXELS) == 0 || (redraw && visual == CALC_ACTIVE)) {
        theme.patch = (ThemeCursor){0};
        NOTICE_RESTORE_ROW = 0;
    }
    OVERLAY_DIRTY |= visual == CALC_ACTIVE ? OVERLAY_CALCULATOR_FULL : OVERLAY_CALCULATOR;
    lcd_queue_unlock(mask);

    bool complete = true;
    const unsigned end = visual == CALC_ACTIVE ? LCD_HEIGHT : BETA_CALC_PANEL_END;
    if (visual == CALC_ACTIVE) {
        char top[BETA_CALC_TEXT_CELLS], bottom[BETA_CALC_TEXT_CELLS];
        if (redraw) {
            kd_bytes_zero(&calculator.number, sizeof(calculator.number));
            calculator.top_dirty = 0;
            calculator.bottom_dirty = 1u << (BETA_CALC_TEXT_CELLS - 1);
            calculator.memory_dirty = false;
        }
        if (key != 0) {
            char old_top[BETA_CALC_TEXT_CELLS], old_bottom[BETA_CALC_TEXT_CELLS];
            const bool old_memory = beta_calculator_has_memory(&calculator.number);
            beta_calculator_text(&calculator.number, old_top, old_bottom);
            beta_calculator_key(&calculator.number, key);
            beta_calculator_text(&calculator.number, top, bottom);
            calculator.top_dirty |= changed_cells(old_top, top);
            calculator.bottom_dirty |= changed_cells(old_bottom, bottom);
            calculator.memory_dirty |= old_memory != beta_calculator_has_memory(&calculator.number);
        } else if (row == end) {
            beta_calculator_text(&calculator.number, top, bottom);
        }
        if (row == end) {
            if (calculator.bottom_dirty != 0)
                complete = calculator_draw_cell(BETA_CALC_RESULT, bottom, &calculator.bottom_dirty);
            else if (calculator.top_dirty != 0)
                complete = calculator_draw_cell(BETA_CALC_EXPRESSION, top, &calculator.top_dirty);
            else if (calculator.memory_dirty) {
                complete = beta_calculator_cell(BETA_CALC_MEMORY, 0,
                    beta_calculator_has_memory(&calculator.number) ? 'M' : 0);
                if (complete) calculator.memory_dirty = false;
            }
        }
    }
    for (unsigned n = 0; n < ROWS_PER_JOB && row < end; ++n) {
        if (visual == CALC_ACTIVE) complete = beta_calculator_screen_row(row);
        else complete = ((beta_theme_ready() && !theme.rejected) || erase_notice_ink(row)) &&
                        beta_calculator_prompt_row(row);
        if (!complete) break;
        ++row;
    }
    const uint32_t receipt = lcd_queue_lock();
    if (calculator.phase != CALC_CLOSED && calculator.token == token &&
        OVERLAY_PENDING == OVERLAY_CALCULATOR) {
        calculator.row = (uint8_t)row;
        if (!complete) LCD_HOLD_TICKS = 1;
        else if (row < end || calculator.read != calculator.write ||
                 (visual == CALC_ACTIVE &&
                  (calculator.top_dirty != 0 || calculator.bottom_dirty != 0 || calculator.memory_dirty)) ||
                 (visual != CALC_ACTIVE && calculator.phase == CALC_ACTIVE))
            post_overlay_job(OVERLAY_JOB);
        else {
            OVERLAY_PENDING = OVERLAY_NONE;
            LCD_HOLD_TICKS = 1;
        }
    }
    lcd_queue_unlock(receipt);
}

void beta_lcd_sleep(void)
{
    beta_calculator_end_session();
    beta_game_end_session();
    beta_profile_cancel();
    clock_transfer.active = false;
    STOCK_CALL(0xF384u, StockAction)();
}

static bool write_mask_bytes(const uint8_t *pixels, unsigned count, unsigned *budget)
{
    for (unsigned byte = 0; byte < count; ++byte) {
        unsigned bits = pixels != NULL ? pixels[byte] : 0;
        for (unsigned column = 0; column < 8; ++column, bits >>= 1) {
            const unsigned color = (bits & 1u) != 0 ? 0xFFu : 0;
            if (!beta_lcd_cpu_byte(color, budget) || !beta_lcd_cpu_byte(color, budget)) {
                return false;
            }
        }
    }
    return true;
}

bool beta_lcd_clear_row(unsigned row)
{
    if (row >= LCD_HEIGHT || !lcd_available()) return false;
    unsigned budget = SPI_POLL_BUDGET;
    if (!beta_lcd_cpu_begin(0, LCD_WIDTH, row, row + 1u, &budget)) return false;
    const bool complete = write_mask_bytes(NULL, LCD_ROW_BYTES, &budget);
    const bool ended = beta_lcd_cpu_end();
    return complete && ended;
}

static bool draw_mask_ink(const uint8_t *pixels, unsigned left, unsigned y, unsigned width,
                          unsigned color, unsigned *budget)
{
    for (unsigned x = 0; x < width;) {
        while (x < width && ((pixels[x / 8u] >> (x & 7u)) & 1u) == 0) ++x;
        const unsigned first = x;
        while (x < width && ((pixels[x / 8u] >> (x & 7u)) & 1u) != 0) ++x;
        if (x == first) break;
        if (!beta_lcd_cpu_begin(left + first, x - first, y, y + 1u, budget)) return false;
        bool complete = true;
        for (unsigned ink = first; ink < x && complete; ++ink)
            complete = beta_lcd_cpu_byte(color, budget) && beta_lcd_cpu_byte(color, budget);
        const bool ended = beta_lcd_cpu_end();
        if (!complete || !ended) return false;
    }
    return true;
}

static bool erase_notice_ink(unsigned y)
{
    if (!beta_lcd_assets_ready() || y < NOTICE_Y || y >= NOTICE_Y + NOTICE_MASK_HEIGHT)
        return true;
    uint8_t pixels[LCD_ROW_BYTES];
    unsigned budget = SPI_POLL_BUDGET;
    const unsigned offset = BETA_NOTICE_MASK_OFFSET + (y - NOTICE_Y) * LCD_ROW_BYTES;
    return beta_lcd_assets_read(offset, pixels, sizeof(pixels)) == BETA_NOR_OK &&
           draw_mask_ink(pixels, 0, y, LCD_WIDTH, 0, &budget);
}

static bool draw_overlay_rows(const OverlayMask *mask, unsigned first, unsigned end)
{
    const unsigned stride = mask->width / 8u;
    const bool hide_notice = mask == &reset_overlay && (!beta_theme_ready() || theme.rejected);
    uint8_t pixels[LCD_ROW_BYTES];
    for (unsigned row = first; row < end; ++row) {
        const unsigned y = mask->y + row;
        unsigned budget = SPI_POLL_BUDGET;
        if (hide_notice && y >= NOTICE_Y && y < NOTICE_Y + NOTICE_MASK_HEIGHT) {
            const unsigned offset = BETA_NOTICE_MASK_OFFSET + (y - NOTICE_Y) * LCD_ROW_BYTES;
            if (beta_lcd_assets_read(offset, pixels, sizeof(pixels)) != BETA_NOR_OK ||
                !draw_mask_ink(pixels, 0, y, LCD_WIDTH, 0, &budget)) return false;
        }
        if (beta_lcd_assets_read(mask->offset + row * stride, pixels, stride) != BETA_NOR_OK ||
            !draw_mask_ink(pixels, mask->x, y, mask->width, 0xFFu, &budget)) return false;
    }
    return true;
}

static bool draw_notice_rows(unsigned first, unsigned end)
{
    const bool has_notice = beta_lcd_assets_ready();
    uint8_t pixels[LCD_ROW_BYTES];
    unsigned row = first;
    while (row < end) {
        unsigned window_end = end;
        const uint8_t *source = NULL;
        if (has_notice) {
            if (row < NOTICE_Y) {
                if (window_end > NOTICE_Y) window_end = NOTICE_Y;
            } else if (row < NOTICE_Y + NOTICE_MASK_HEIGHT) {
                if (beta_lcd_assets_read(BETA_NOTICE_MASK_OFFSET + (row - NOTICE_Y) * LCD_ROW_BYTES,
                                         pixels, sizeof(pixels)) != BETA_NOR_OK) return false;
                source = pixels;
                window_end = row + 1u;
            }
        }
        // A complete black run shares one driver lease. Masked rows read NOR
        // before acquiring that lease. The caller bounds incremental work.
        unsigned budget = SPI_POLL_BUDGET;
        if (!beta_lcd_cpu_begin(0, LCD_WIDTH, row, window_end, &budget)) return false;
        do {
            STOCK_WORD(0x4001000Cu) = 0x5AFA55AAu;
            budget = SPI_POLL_BUDGET;
            if (!write_mask_bytes(source, LCD_ROW_BYTES, &budget)) {
                (void)beta_lcd_cpu_end();
                return false;
            }
        } while (++row < window_end);
        if (!beta_lcd_cpu_end()) return false;
    }
    return true;
}

static ThemeRect theme_field(unsigned offset)
{
    const uint8_t *fields = theme.header + offset;
    return (ThemeRect){fields[0], fields[1], fields[2], fields[3]};
}

static ThemeRect theme_clock_field(unsigned slot)
{
    if (slot >= 4u) return theme_field(slot == 4u ? 16u : 22u);
    ThemeRect rect = theme_field(6);
    rect.x += (uint8_t)(slot * (rect.width + theme.header[10]));
    if (slot >= 2u) rect.x += (uint8_t)(theme.header[11] + theme.header[10]);
    return rect;
}

static unsigned decode_bcd(unsigned value, unsigned limit)
{
    const unsigned digit = value & 15u;
    const unsigned decoded = (value >> 4) * 10u + digit;
    return digit <= 9u && decoded <= limit ? decoded : UINT8_MAX;
}

static void theme_read_clock(void)
{
    theme.clock_due = false;
    theme.clock_wait = 100;
    volatile uint8_t *const rtc = (volatile uint8_t *)(uintptr_t)0x200026C3u;
    const uint8_t old_second = rtc[0];
    rtc[0] = UINT8_MAX;
    STOCK_CALL(0x12C46u, StockRtcRead)(0xA2u, 2, 7);
    const unsigned raw_second = rtc[0];
    if (raw_second == UINT8_MAX) rtc[0] = old_second;
    const unsigned second = decode_bcd(raw_second, 59);
    const unsigned minute = decode_bcd(rtc[1] & 0x7Fu, 59);
    const unsigned hour = decode_bcd(rtc[2] & 0x3Fu, 23);
    const unsigned day = decode_bcd(rtc[3] & 0x3Fu, 31);
    const unsigned month = decode_bcd(rtc[5] & 0x1Fu, 12);
    const unsigned year = decode_bcd(rtc[6], 99);
    if (second == UINT8_MAX || minute == UINT8_MAX || hour == UINT8_MAX ||
        day == 0 || day == UINT8_MAX || month == 0 || month == UINT8_MAX || year == UINT8_MAX) return;

    static const uint8_t month_days[] = {31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31};
    const unsigned leap = (year & 3u) == 0;
    if (day > month_days[month - 1u] + (month == 2u ? leap : 0u)) return;
    // The RTC's weekday is not written by the USB time command. Derive it
    // from the date. January 1, 2000 was Saturday (Sunday = 0).
    unsigned elapsed = 365u * year + (year + 3u) / 4u + day + 5u;
    for (unsigned i = 1; i < month; ++i) elapsed += month_days[i - 1u];
    const unsigned weekday = (elapsed + (month > 2u ? leap : 0u)) % 7u;
    theme.clock_wait = (uint16_t)((60u - second) * 10u);
    unsigned changed = 0;
    if (!theme.clock_valid) {
        theme.colon_wait = THEME_COLON_PHASE_TICKS;
        changed = CLOCK_ALL;
    } else {
        if (theme.hour / 10u != hour / 10u) changed |= CLOCK_HOUR_TENS;
        if (theme.hour % 10u != hour % 10u) changed |= CLOCK_HOUR_ONES;
        if (theme.minute / 10u != minute / 10u) changed |= CLOCK_MINUTE_TENS;
        if (theme.minute % 10u != minute % 10u) changed |= CLOCK_MINUTE_ONES;
        if (theme.weekday != weekday) changed |= CLOCK_WEEKDAY;
        if (theme.day != day || theme.month != month) changed |= CLOCK_DATE;
    }
    if (changed != 0) {
        theme.hour = (uint8_t)hour;
        theme.minute = (uint8_t)minute;
        theme.day = (uint8_t)day;
        theme.month = (uint8_t)month;
        theme.weekday = (uint8_t)weekday;
        theme.clock_valid = true;
        if (!theme.full) {
            theme.clock_dirty |= (uint8_t)changed;
            theme.clock = (ThemeCursor){0};
        }
    }
}

static void theme_arm_timer(void)
{
    theme.timer_armed = false;
    if (movie_mode()) { LCD_HOLD_TICKS = 0; return; }
    if (beta_profile_pending()) { LCD_HOLD_TICKS = 0; return; }
    if (theme_animation.phase != SPRITE_IDLE) {
        if (theme.header[4] >= TRACK_FORMAT) return;
        if (theme_animation.wait == 0 && !theme_animation.dirty) {
            ++theme_animation.phase;
            theme_animation.footprint = sprite_area(theme_animation.rect, theme_animation.index);
            theme_animation.dirty = true;
        }
        const uint32_t mask = lcd_queue_lock();
        if (OVERLAY_PENDING != OVERLAY_NONE || OVERLAY_DIRTY != 0 || RESET_ARMED != 0) {
            lcd_queue_unlock(mask);
            return;
        }
        if (theme_work_pending()) {
            post_overlay_job(RESTORE_JOB);
        } else {
            LCD_HOLD_TICKS = theme_animation.wait;
            theme_animation.wait = 0;
            theme.timer_armed = true;
        }
        lcd_queue_unlock(mask);
        return;
    }
    if (theme.clock_wait == 0) theme.clock_due = true;
    const bool legacy_blink = theme.blink_offset != 0 && theme.header[4] < 3;
    if (legacy_blink && theme.blink_wait == 0) {
        theme.blink_closed = !theme.blink_closed;
        theme.blink_dirty = true;
        theme.blink_wait = theme.blink_closed ? THEME_BLINK_CLOSED_TICKS : THEME_BLINK_OPEN_TICKS;
    }
    if (theme.clock_valid && theme.colon_wait == 0) {
        theme.colon_second_phase = !theme.colon_second_phase;
        theme.colon_dirty = true;
        theme.colon_wait = THEME_COLON_PHASE_TICKS;
    }
    // A USB callback can post a wake while this handler decides to sleep.
    // Recheck and publish counters/countdown in the same metadata-only lock.
    const uint32_t mask = lcd_queue_lock();
    if (OVERLAY_PENDING != OVERLAY_NONE || OVERLAY_DIRTY != 0 || RESET_ARMED != 0) {
        lcd_queue_unlock(mask);
        return;
    }
    if (theme_work_pending()) {
        // An already due phase can survive a deferred LCD restore.
        post_overlay_job(RESTORE_JOB);
        lcd_queue_unlock(mask);
        return;
    }
    unsigned delay = theme.clock_wait > THEME_CLOCK_SLICE_TICKS ?
                     THEME_CLOCK_SLICE_TICKS : theme.clock_wait;
    if (legacy_blink && theme.blink_wait < delay) delay = theme.blink_wait;
    if (theme.clock_valid && theme.colon_wait < delay) delay = theme.colon_wait;
    theme.clock_wait -= (uint16_t)delay;
    if (legacy_blink) theme.blink_wait -= (uint8_t)delay;
    if (theme.clock_valid) theme.colon_wait -= (uint8_t)delay;
    theme.timer_armed = true;
    LCD_HOLD_TICKS = (uint8_t)delay;
    lcd_queue_unlock(mask);
}

typedef struct {
    unsigned x, y, width;
    uint8_t pixels[BETA_NOR_TRANSFER_BYTES];
} ThemeTile;

static unsigned mask_stride(unsigned width)
{
    return (width + 7u) / 8u;
}

static uint32_t theme_masks_end(void)
{
    return THEME_HEADER_BYTES + THEME_PIXEL_BYTES +
           THEME_CLOCK_MASKS * mask_stride(theme.header[8]) * theme.header[9] +
           THEME_WEEKDAY_MASKS * mask_stride(theme.header[18]) * theme.header[19] +
           THEME_DATE_MASKS * mask_stride(theme.header[24]) * theme.header[25];
}

static uint32_t theme_eye_bytes(void)
{
    const unsigned poses = theme.header[4] >= 3 ? BETA_THEME_EYE_FRAMES : 1;
    return (uint32_t)theme.header[30] * theme.header[31] * 2u * poses;
}

static uint32_t theme_indicators_offset(void)
{
    return theme_masks_end() + theme_eye_bytes();
}

static uint32_t theme_strip_offset(void)
{
    return theme_indicators_offset() + BETA_THEME_INDICATORS_BYTES;
}

static uint32_t theme_num_strip(void)
{
    return theme_strip_offset() + (theme.header[4] >= TRACK_OSD_FORMAT ? TRACK_STRIP_BYTES : 0u);
}

static uint32_t theme_num_metadata(void)
{
    return theme_num_strip() + TRACK_STRIP_BYTES;
}

static uint32_t theme_clean_dma_strip(void)
{
    const uint32_t end = theme_num_metadata() + TRACK_NUM_LAYOUT_BYTES;
    return end < TRACK_DMA_TABLE_FLOOR ? TRACK_DMA_TABLE_FLOOR : end;
}

static uint32_t theme_track_storage(void)
{
    if (theme.header[4] >= TRACK_OSD_FORMAT)
        return theme_clean_dma_strip() + 3u * TRACK_STRIP_BYTES;
    const uint32_t offset = theme_strip_offset() + TRACK_STRIP_BYTES +
        ((beta_theme_features(theme.header) & BETA_THEME_PANEL) != 0 ? TRACK_NUM_LAYOUT_BYTES : 0u);
    return theme.header[4] >= TRACK_DMA_FORMAT && offset < TRACK_DMA_TABLE_FLOOR ?
        TRACK_DMA_TABLE_FLOOR : offset;
}

static uint32_t theme_clock_cache(void)
{
    return theme_track_storage() +
        (theme.header[4] >= TRACK_DMA_FORMAT && (beta_theme_features(theme.header) & BETA_THEME_PANEL) != 0 ?
         THEME_PIXEL_BYTES * (theme.header[4] >= TRACK_FRAME_FORMAT ? 2u : 1u) : 0u);
}

static uint32_t theme_track_table(void)
{
    return theme_clock_cache() + (theme.header[4] >= TRACK_OSD_FORMAT ?
        beta_clock_cache_bytes(theme.header, clock_transfer.split) : 0u);
}

static uint32_t theme_raw_offset(ThemeRect rect, unsigned x, unsigned y)
{
    return ((y - rect.y) * rect.width + x - rect.x) * 2u;
}

static BetaNorResult theme_paint_raw(ThemeTile *tile, ThemeRect rect, uint32_t offset)
{
    const unsigned right = (unsigned)rect.x + rect.width;
    const unsigned tile_right = tile->x + tile->width;
    if (tile->y < rect.y || tile->y >= (unsigned)rect.y + rect.height ||
        tile_right <= rect.x || tile->x >= right) return BETA_NOR_OK;
    const unsigned first = tile->x > rect.x ? tile->x : rect.x;
    const unsigned end = tile_right < right ? tile_right : right;
    return beta_theme_read(offset + theme_raw_offset(rect, first, tile->y),
                           tile->pixels + (first - tile->x) * 2u,
                           (end - first) * 2u);
}

static BetaNorResult theme_paint_mask(ThemeTile *tile, ThemeRect glyph, unsigned stride,
                                      uint32_t offset, const uint8_t *color)
{
    const unsigned end = (unsigned)glyph.x + glyph.width;
    const unsigned tile_end = tile->x + tile->width;
    if (tile->y < glyph.y || tile->y >= (unsigned)glyph.y + glyph.height ||
        tile_end <= glyph.x || tile->x >= end) return BETA_NOR_OK;
    const unsigned left = tile->x > glyph.x ? tile->x : glyph.x;
    const unsigned right = tile_end < end ? tile_end : end;
    const unsigned first = (left - glyph.x) / 8u;
    const unsigned count = mask_stride(right - glyph.x) - first;
    uint8_t bits[(THEME_TILE_PIXELS + 14) / 8];
    const BetaNorResult result = beta_theme_read(offset + (tile->y - glyph.y) * stride + first,
                                                bits, count);
    if (result != BETA_NOR_OK) return result;
    for (unsigned x = left; x < right; ++x) {
        const unsigned bit = x - glyph.x;
        if ((bits[bit / 8u - first] & (1u << (bit & 7u))) != 0) {
            tile->pixels[(x - tile->x) * 2u] = color[1];
            tile->pixels[(x - tile->x) * 2u + 1u] = color[0];
        }
    }
    return BETA_NOR_OK;
}

static BetaNorResult theme_paint_clock(ThemeTile *tile, bool digits_visible)
{
    ThemeRect glyph = theme_field(6);
    const unsigned width = glyph.width;
    const unsigned stride = mask_stride(width);
    const unsigned clock_bytes = stride * glyph.height;
    uint32_t offset = THEME_HEADER_BYTES + THEME_PIXEL_BYTES;
    if (digits_visible && tile->y >= glyph.y && tile->y < (unsigned)glyph.y + glyph.height) {
        const uint8_t digits[] = {theme.hour / 10u, theme.hour % 10u, 10,
                                  theme.minute / 10u, theme.minute % 10u};
        for (unsigned i = 0; i < sizeof(digits); ++i) {
            glyph.width = i == 2 ? theme.header[11] : (uint8_t)width;
            if (i != 2 || !theme.colon_second_phase || (beta_theme_features(theme.header) & BETA_THEME_ALTERNATE_COLON) != 0) {
                const bool minute_ink = i > 2 || (i == 2 && theme.colon_second_phase);
                const BetaNorResult result = theme_paint_mask(tile, glyph, stride,
                    offset + digits[i] * clock_bytes, theme.header + (minute_ink ? 14 : 12));
                if (result != BETA_NOR_OK) return result;
            }
            glyph.x += glyph.width + theme.header[10];
        }
    }
    offset += THEME_CLOCK_MASKS * clock_bytes;
    glyph = theme_field(16);
    const unsigned weekday_stride = mask_stride(glyph.width);
    const unsigned weekday_bytes = weekday_stride * glyph.height;
    // Clock themes with the extended weekday mask reserve its last row
    // for the pre-rendered divider. Earlier packages use a 25-row text mask.
    const bool divider = (beta_theme_features(theme.header) & BETA_THEME_WEEKDAY_DIVIDER) != 0 &&
                         (theme.header[4] >= TRACK_GENERIC_FORMAT ||
                          glyph.height == THEME_CLOCK_WEEKDAY_WITH_DIVIDER) &&
                         tile->y == (unsigned)glyph.y + glyph.height - 1u;
    BetaNorResult result = theme_paint_mask(tile, glyph, weekday_stride,
        offset + theme.weekday * weekday_bytes, theme.header + (divider ? 26 : 20));
    if (result != BETA_NOR_OK) return result;
    offset += THEME_WEEKDAY_MASKS * weekday_bytes;
    glyph = theme_field(22);
    const unsigned date_stride = mask_stride(glyph.width);
    const unsigned date_bytes = date_stride * glyph.height;
    result = theme_paint_mask(tile, glyph, date_stride,
        offset + (theme.day - 1u) * date_bytes, theme.header + 26);
    return result == BETA_NOR_OK ? theme_paint_mask(tile, glyph, date_stride,
        offset + (theme.month + 30u) * date_bytes, theme.header + 26) : result;
}

static void theme_paint_indicator(ThemeTile *tile, const ThemeIndicator *indicator)
{
    const unsigned tile_right = tile->x + tile->width;
    const ThemeRect rect = indicator->rect;
    const unsigned right = (unsigned)rect.x + rect.width;
    if (tile->y < rect.y || tile->y >= (unsigned)rect.y + rect.height ||
        tile_right <= rect.x || tile->x >= right) return;
    const unsigned first = tile->x > rect.x ? tile->x : rect.x;
    const unsigned end = tile_right < right ? tile_right : right;
    for (unsigned x = first; x < end; ++x) {
        tile->pixels[(x - tile->x) * 2u] = indicator->color[1];
        tile->pixels[(x - tile->x) * 2u + 1u] = indicator->color[0];
    }
}

static void theme_paint_keyboard_indicators(ThemeTile *tile, uint8_t flags)
{
    for (unsigned i = 0; i < THEME_INDICATORS; ++i) {
        if ((flags & theme_indicator_bits[i]) != 0)
            theme_paint_indicator(tile, &theme.indicators[i]);
    }
}

static void theme_paint_indicators(ThemeTile *tile)
{
    theme_paint_keyboard_indicators(tile, theme.indicator_flags);
    if ((theme_animation.num_row & NUM_ROW_PRESENT) != 0 && (theme_animation.num_flags & NUM_LOCK) != 0)
        theme_paint_indicator(tile, &theme_num_indicator);
}

static BetaNorResult paint_theme_layers(ThemeTile *tile, bool clock, bool hide_locks)
{
    if (theme.blink_closed || theme.eye_pose != 0) {
        const ThemeRect eyes = theme_field(28);
        const unsigned pose = theme.eye_pose != 0 ? theme.eye_pose - 1u : 0u;
        const BetaNorResult result = theme_paint_raw(tile, eyes,
            theme.blink_offset + (uint32_t)pose * eyes.width * eyes.height * 2u);
        if (result != BETA_NOR_OK) return result;
    }
    if (theme.clock_valid) {
        const BetaNorResult result = theme_paint_clock(tile, clock);
        if (result != BETA_NOR_OK) return result;
    }
    if (!hide_locks && (theme.indicator_flags != 0 || (theme_animation.num_flags & NUM_LOCK) != 0))
        theme_paint_indicators(tile);
    return BETA_NOR_OK;
}

static uint32_t theme_background(unsigned x, unsigned y, uint32_t strip)
{
    return strip != 0 && y >= TRACK_STRIP_Y ? strip + ((y - TRACK_STRIP_Y) * LCD_WIDTH + x) * 2u :
           THEME_HEADER_BYTES + (y * LCD_WIDTH + x) * 2u;
}

static BetaNorResult compose_theme_layers(ThemeTile *tile, unsigned x, unsigned y, unsigned width,
                                          bool clock, bool hide_locks, uint32_t strip)
{
    tile->x = x;
    tile->y = y;
    tile->width = width;
    const BetaNorResult result = beta_theme_read(theme_background(x, y, strip), tile->pixels, width * 2u);
    return result == BETA_NOR_OK ? paint_theme_layers(tile, clock, hide_locks) : result;
}

__attribute__((noinline, minsize)) static BetaNorResult draw_game_restore_row(unsigned y)
{
    uint16_t *const row = (uint16_t *)(uintptr_t)BETA_THEME_FAST_BUFFER_ADDRESS;
    const uint32_t strip = (theme_animation.num_row & NUM_ROW_PRESENT) != 0 ? theme_num_strip() : 0;
    BetaNorResult result = beta_theme_read_restore_row(theme_background(0, y, strip));
    if (result != BETA_NOR_OK) return result;
    _Static_assert(LCD_WIDTH % THEME_TILE_PIXELS == 0, "Full LCD row needs whole theme tiles");
    ThemeTile tile;
    tile.y = y;
    tile.width = THEME_TILE_PIXELS;
    for (unsigned x = 0; x < LCD_WIDTH; x += THEME_TILE_PIXELS) {
        tile.x = x;
        const uint8_t *const src = (const uint8_t *)(const void *)(row + x);
        for (unsigned byte = 0; byte < sizeof(tile.pixels); ++byte) tile.pixels[byte] = src[byte];
        result = paint_theme_layers(&tile, true, false);
        if (result != BETA_NOR_OK) return result;
        for (unsigned i = 0; i < THEME_TILE_PIXELS; ++i)
            row[x + i] = (uint16_t)((uint16_t)tile.pixels[i * 2u] << 8 | tile.pixels[i * 2u + 1u]);
    }
    const uint8_t stage = beta_game_trace_current_stage();
    const bool sent = beta_lcd_game_row(y, row);
    beta_game_trace_stage(stage); // Keep the last stage of the game after the theme row.
    return sent ? BETA_NOR_OK : BETA_NOR_BUSY;
}

static BetaNorResult compose_theme_tile(ThemeTile *tile, unsigned x, unsigned y, unsigned width, bool clock)
{
    const uint32_t strip = (theme_animation.num_row & NUM_ROW_PRESENT) != 0 ? theme_num_strip() : 0;
    return compose_theme_layers(tile, x, y, width, clock, false, strip);
}

static BetaNorResult write_theme_row(unsigned x, unsigned y, unsigned width, const uint8_t *pixels)
{
    unsigned budget = SPI_POLL_BUDGET;
    if (!beta_lcd_cpu_begin(x, width, y, y + 1u, &budget)) return BETA_NOR_BUSY;
    bool complete = true;
    for (unsigned i = 0; i < width * 2u; ++i) {
        if (!beta_lcd_cpu_byte(pixels[i], &budget)) { complete = false; break; }
    }
    const bool ended = beta_lcd_cpu_end();
    return complete && ended ? BETA_NOR_OK : BETA_NOR_BUSY;
}

static BetaNorResult draw_theme_span(unsigned x, unsigned y, unsigned width)
{
    ThemeTile tile;
    if (width <= THEME_TILE_PIXELS) {
        const BetaNorResult result = compose_theme_tile(&tile, x, y, width, true);
        return result == BETA_NOR_OK ? write_theme_row(x, y, width, tile.pixels) : result;
    }
    // Stage a changed digit's complete row before opening the LCD window.
    // A deferred NOR read leaves the old row intact and is retried by the worker.
    for (unsigned offset = 0; offset < width;) {
        const unsigned left = width - offset;
        const unsigned count = left < THEME_TILE_PIXELS ? left : THEME_TILE_PIXELS;
        const BetaNorResult result = compose_theme_tile(&tile, x + offset, y, count, true);
        if (result != BETA_NOR_OK) return result;
        for (unsigned i = 0; i < count * 2u; ++i) theme_row[offset * 2u + i] = tile.pixels[i];
        offset += count;
    }
    return write_theme_row(x, y, width, theme_row);
}

static BetaNorResult draw_indicator_span(unsigned x, unsigned y, unsigned width,
                                         uint8_t flags, uint8_t num_flags)
{
    // Freeze pixels as well as the receipt: OFF/ON/OFF during a NOR read
    // must not leave an intermediate ON row acknowledged as the final OFF.
    if (width > THEME_TILE_PIXELS) return BETA_NOR_RANGE;
    ThemeTile tile;
    const bool num = beta_theme_num_layout_selected();
    const uint32_t strip = num ? theme_num_strip() : 0;
    const BetaNorResult result = compose_theme_layers(&tile, x, y, width, true, true, strip);
    if (result != BETA_NOR_OK) return result;
    theme_paint_keyboard_indicators(&tile, flags);
    if (num && (num_flags & NUM_LOCK) != 0) theme_paint_indicator(&tile, &theme_num_indicator);
    return write_theme_row(x, y, width, tile.pixels);
}

static NoticeRestore defer_theme(BetaNorResult result)
{
    if (result == BETA_NOR_BUSY || (result == BETA_NOR_IO && ++theme.failures < 3u))
        return NOTICE_RESTORE_RETRY;
    theme.rejected = true;
    theme.display_status = BETA_THEME_DISPLAY_REJECTED;
    NOTICE_STATE = NOTICE_NEEDS_DRAW;
    NOTICE_RESTORE_ROW = 0;
    return NOTICE_RESTORE_MORE;
}

static unsigned theme_u16(const uint8_t *bytes)
{
    return (unsigned)bytes[0] | (unsigned)bytes[1] << 8;
}

static uint32_t theme_u32(const uint8_t *bytes)
{
    return theme_u16(bytes) | (uint32_t)theme_u16(bytes + 2) << 16;
}

static bool same_rect(ThemeRect a, ThemeRect b)
{
    return a.x == b.x && a.y == b.y && a.width == b.width && a.height == b.height;
}

static ThemeRect union_rect(ThemeRect a, ThemeRect b)
{
    const unsigned x = a.x < b.x ? a.x : b.x, y = a.y < b.y ? a.y : b.y;
    const unsigned ar = a.x + a.width, br = b.x + b.width;
    const unsigned ab = a.y + a.height, bb = b.y + b.height;
    return (ThemeRect){x, y, (ar > br ? ar : br) - x, (ab > bb ? ab : bb) - y};
}

static void theme_track_tick(void)
{
    if (theme.header[4] < TRACK_FORMAT || theme_animation.phase != SPRITE_HOLD || theme.rejected) return;
    unsigned delta = 16u; // Existing RGB frame callback cadence in non-USB modes.
    if (STOCK_BYTE(0x200000F3u) == 0) {
        const unsigned frame = STOCK_WORD(0x4005C060u) & 0x7FFu;
        // Eyes do not advance their renderer while the event owns the LCD.
        // Reuse its last SOF sample to keep actual time across frame wraps.
        delta = (frame - theme.eye_frame) & 0x7FFu;
        theme.eye_frame = (uint16_t)frame;
    }
    const unsigned elapsed = theme.track.elapsed + delta;
    theme.track.elapsed = (uint16_t)(elapsed < theme.track.duration ? elapsed : theme.track.duration);
    if (elapsed >= theme.track.next && !theme_animation.dirty &&
        theme_animation.request == 0 && !theme.track.due) {
        const bool queued = theme_work_pending();
        theme.track.due = true;
        wake_theme(queued);
    }
}

static BetaNorResult load_track_frame(uint32_t address, unsigned count, unsigned frame,
                                      ThemeRect rect, unsigned duration, unsigned *time)
{
    uint8_t entries[2 * TRACK_FRAME_BYTES];
    BetaNorResult result = beta_theme_read(address + frame * TRACK_FRAME_BYTES, entries, sizeof(entries));
    if (result != BETA_NOR_OK) return result;
    const unsigned start_time = theme_u16(entries);
    const unsigned next_time = theme_u16(entries + TRACK_FRAME_BYTES);
    const uint32_t start = theme_u32(entries + 4);
    const uint32_t end = theme_u32(entries + TRACK_FRAME_BYTES + 4);
    const unsigned min_bytes = SPRITE_PALETTE_BYTES + TRACK_ALPHA_BYTES + 2u * (rect.height + 1u);
    if ((frame == 0 && start_time != 0) || start_time >= next_time || next_time > duration ||
        (frame + 1u == count && next_time != duration) ||
        theme_u16(entries + 2) != 0 || theme_u16(entries + TRACK_FRAME_BYTES + 2) != 0 ||
        start < (count + 1u) * TRACK_FRAME_BYTES || end < start ||
        end - start < min_bytes ||
        end - start > UINT16_MAX || end > UINT32_MAX - address)
        return BETA_NOR_RANGE;
    if (frame + 1u < count) {
        uint8_t sentinel[TRACK_FRAME_BYTES];
        result = beta_theme_read(address + count * TRACK_FRAME_BYTES, sentinel, sizeof(sentinel));
        if (result != BETA_NOR_OK) return result;
        if (end >= theme_u32(sentinel + 4)) return BETA_NOR_RANGE;
    }
    {
        result = beta_theme_read(address + start, theme_animation.palette, sizeof(theme_animation.palette));
        if (result != BETA_NOR_OK) return result;
        result = beta_theme_read(address + start + SPRITE_PALETTE_BYTES,
                                 theme.track.alpha, sizeof(theme.track.alpha));
        if (result != BETA_NOR_OK) return result;
    }
    theme_animation.data = address + start;
    theme_animation.bytes = (uint16_t)(end - start);
    theme.track.next = (uint16_t)next_time;
    theme.track.frame = (uint8_t)frame;
    *time = start_time;
    return BETA_NOR_OK;
}

static BetaNorResult load_theme_track(unsigned request)
{
    const uint32_t table = theme_track_table();
    const uint32_t data = table + BETA_THEME_EVENT_COUNT * TRACK_ENTRY_BYTES;
    uint8_t entry[2 * TRACK_ENTRY_BYTES];
    const unsigned index = request - 1u;
    const bool last = index + 1u == BETA_THEME_EVENT_COUNT;
    BetaNorResult result = beta_theme_read(table + index * TRACK_ENTRY_BYTES, entry,
                                         last ? TRACK_ENTRY_BYTES : sizeof(entry));
    if (result != BETA_NOR_OK) return result;
    const ThemeRect rect = {entry[0], entry[1], entry[2], entry[3]};
    const unsigned count = entry[4], repeat = entry[5], duration = theme_u16(entry + 6);
    const uint32_t relative = theme_u32(entry + 8);
    const uint32_t size = beta_theme_payload_size();
    if (data >= size) return BETA_NOR_RANGE;
    const uint32_t limit = last ? size - data : theme_u32(entry + TRACK_ENTRY_BYTES + 8);
    if (rect.width == 0 || rect.height == 0 || (unsigned)rect.x + rect.width > LCD_WIDTH ||
        (unsigned)rect.y + rect.height > LCD_HEIGHT || count == 0 || count > 120u ||
        (repeat != UINT8_MAX && repeat >= count) || duration == 0 || duration > 5000u ||
        relative >= limit || limit > size - data ||
        limit - relative < (count + 1u) * TRACK_FRAME_BYTES) return BETA_NOR_RANGE;

    const ThemeRect area = sprite_area(rect, index);
    const bool replace = theme_animation.phase == SPRITE_HOLD;
    const ThemeRect previous = sprite_area(theme_animation.rect, theme_animation.index);
    const bool level_update = replace && index >= 5u && theme_animation.index >= 5u;
    if (replace && !same_rect(area, previous) && !level_update) {
        theme_animation.phase = SPRITE_RESTORE;
        theme_animation.footprint = previous;
        theme_animation.cursor = (ThemeCursor){0};
        theme_animation.dirty = true;
        theme.track.due = false;
        return BETA_NOR_OK;
    }
    unsigned time;
    const uint32_t address = data + relative;
    uint8_t sentinel[TRACK_FRAME_BYTES];
    result = beta_theme_read(address + count * TRACK_FRAME_BYTES, sentinel, sizeof(sentinel));
    if (result != BETA_NOR_OK) return result;
    if (theme_u16(sentinel) != duration || theme_u16(sentinel + 2) != 0 ||
        theme_u32(sentinel + 4) != limit - relative) return BETA_NOR_RANGE;
    const unsigned first_frame = level_update && repeat != UINT8_MAX ? repeat : 0;
    result = load_track_frame(address, count, first_frame, rect, duration, &time);
    if (result != BETA_NOR_OK) return result;

    // A solid Clock panel or the cleaned avatar label strip is already in
    // place when replacing an active level. Only recompose the card union.
    theme_animation.footprint = replace && (sprite_panel() || level_update) ?
        union_rect(rect, theme_animation.rect) : area;
    theme_animation.rect = rect;
    theme_animation.index = (uint8_t)index;
    theme_animation.phase = SPRITE_HOLD;
    theme_animation.cursor = (ThemeCursor){0};
    theme_animation.dirty = true;
    theme.track.address = address;
    theme.track.count = (uint8_t)count;
    theme.track.duration = (uint16_t)duration;
    theme.track.elapsed = (uint16_t)time;
    if (STOCK_BYTE(0x200000F3u) == 0) theme.eye_frame = (uint16_t)(STOCK_WORD(0x4005C060u) & 0x7FFu);
    theme.track.due = false;
    if (theme_animation.request == request) theme_animation.request = 0;
    return BETA_NOR_OK;
}

static BetaNorResult advance_track_frame(void)
{
    unsigned elapsed = theme.track.elapsed;
    if (elapsed >= theme.track.duration) {
        theme_animation.phase = SPRITE_RESTORE;
        theme_animation.footprint = sprite_area(theme_animation.rect, theme_animation.index);
    } else {
        // Pick the frame for actual elapsed time. Binary search bounds the
        // NOR work even when slow draws or input cause several missed frames.
        unsigned low = theme.track.frame, high = theme.track.count;
        while (low + 1u < high) {
            const unsigned middle = (low + high) / 2u;
            uint8_t stamp[2];
            const BetaNorResult result = beta_theme_read(theme.track.address + middle * TRACK_FRAME_BYTES,
                                                        stamp, sizeof(stamp));
            if (result != BETA_NOR_OK) return result;
            if (theme_u16(stamp) <= elapsed) low = middle;
            else high = middle;
        }
        unsigned time;
        const BetaNorResult result = load_track_frame(theme.track.address, theme.track.count, low,
            theme_animation.rect, theme.track.duration, &time);
        if (result != BETA_NOR_OK) return result;
        if (time > elapsed || theme.track.next <= elapsed) return BETA_NOR_RANGE;
        theme_animation.footprint = theme_animation.rect;
    }
    theme_animation.cursor = (ThemeCursor){0};
    theme_animation.dirty = true;
    theme.track.due = false;
    return BETA_NOR_OK;
}

static BetaNorResult load_theme_sprite(unsigned request)
{
    const uint32_t table = theme_masks_end() + theme_eye_bytes() + BETA_THEME_INDICATORS_BYTES;
    const uint32_t data = table + BETA_THEME_EVENT_COUNT * BETA_THEME_EVENT_ENTRY_BYTES;
    uint8_t entry[BETA_THEME_EVENT_ENTRY_BYTES];
    BetaNorResult result = beta_theme_read(table + (request - 1u) * sizeof(entry), entry, sizeof(entry));
    if (result != BETA_NOR_OK) return result;
    const ThemeRect rect = {entry[0], entry[1], entry[2], entry[3]};
    const unsigned bytes = theme_u16(entry + 6);
    if (rect.width == 0 || rect.height == 0 || (unsigned)rect.x + rect.width > LCD_WIDTH ||
        (unsigned)rect.y + rect.height > LCD_HEIGHT || bytes <= SPRITE_PALETTE_BYTES + 2u * (rect.height + 1u))
        return BETA_NOR_RANGE;
    const unsigned index = request - 1u;
    const ThemeRect area = sprite_area(rect, index);
    const bool replace = theme_animation.phase != SPRITE_IDLE;
    const ThemeRect old_area = sprite_area(theme_animation.rect, theme_animation.index);
    const bool level_update = replace && index >= 5u && theme_animation.index >= 5u;
    if (replace && !same_rect(area, old_area) && !level_update) {
        // Recover the old footprint before showing a differently placed card.
        theme_animation.phase = SPRITE_RESTORE;
        theme_animation.footprint = old_area;
        theme_animation.cursor = (ThemeCursor){0};
        theme_animation.dirty = true;
        return BETA_NOR_OK;
    }
    const uint32_t sprite = data + theme_u16(entry + 4);
    result = beta_theme_read(sprite, theme_animation.palette, sizeof(theme_animation.palette));
    if (result != BETA_NOR_OK) return result;
    const bool update = replace && index >= 5u;
    const bool panel = sprite_panel();
    const bool black_ready = update && panel && theme_animation.phase == SPRITE_HOLD;
    theme_animation.footprint = black_ready || (level_update && !panel) ?
        union_rect(rect, theme_animation.rect) : area;
    theme_animation.rect = rect;
    theme_animation.data = sprite;
    theme_animation.bytes = (uint16_t)bytes;
    theme_animation.index = (uint8_t)index;
    theme_animation.phase = update ? SPRITE_HOLD : SPRITE_ENTER;
    theme_animation.cursor = (ThemeCursor){0};
    theme_animation.dirty = true;
    if (theme_animation.request == request) theme_animation.request = 0;
    return BETA_NOR_OK;
}

static uint16_t half_ink(uint16_t first, uint16_t second)
{
    return (uint16_t)((first & second) + (((first ^ second) & 0xF7DEu) >> 1));
}

static BetaNorResult paint_panel_span(unsigned x, unsigned y, unsigned width, bool fade)
{
    if (!fade) {
        for (unsigned i = 0; i < width * 2u; ++i) theme_row[i] = 0;
    } else {
        ThemeTile tile;
        for (unsigned offset = 0; offset < width;) {
            const unsigned left = width - offset;
            const unsigned count = left < THEME_TILE_PIXELS ? left : THEME_TILE_PIXELS;
            const BetaNorResult result = compose_theme_tile(&tile, x + offset, y, count, true);
            if (result != BETA_NOR_OK) return result;
            for (unsigned i = 0; i < count; ++i) {
                const uint16_t base = (uint16_t)((unsigned)tile.pixels[2u * i] << 8 | tile.pixels[2u * i + 1u]);
                const uint16_t color = half_ink(base, 0);
                theme_row[2u * (offset + i)] = (uint8_t)(color >> 8);
                theme_row[2u * (offset + i) + 1u] = (uint8_t)color;
            }
            offset += count;
        }
    }
    return write_theme_row(x, y, width, theme_row);
}

static bool sprite_revealed(unsigned x, unsigned y, ThemeRect rect)
{
    if (theme_animation.phase == SPRITE_HOLD) return true;
    const unsigned index = theme_animation.index;
    if (index < 3) {
        const unsigned margin = rect.height / 4u;
        return y >= margin && y + margin < rect.height;
    }
    if (index == 3 || index == 4) {
        bool right = (beta_theme_features(theme.header) & BETA_THEME_USB_RIGHT) != 0;
        if (index == 4) right = !right;
        if (theme_animation.phase == SPRITE_LEAVE) right = !right;
        const unsigned margin = rect.width / 3u;
        return right ? x >= margin : x + margin < rect.width;
    }
    return true;
}

static uint16_t blend_track_ink(uint16_t over, uint16_t under, unsigned alpha)
{
    if (alpha == 15u) return over;
    const unsigned remain = 15u - alpha;
    // Round the three 5/6-bit components over the 0..15 opacity scale.
    // The bounded multiply is exact for this range and avoids soft division.
    const unsigned r = ((over >> 11) * alpha + (under >> 11) * remain + 7u) * 34953u >> 19;
    const unsigned g = (((over >> 5) & 63u) * alpha + ((under >> 5) & 63u) * remain + 7u) * 34953u >> 19;
    const unsigned b = ((over & 31u) * alpha + (under & 31u) * remain + 7u) * 34953u >> 19;
    return (uint16_t)(r << 11 | g << 5 | b);
}

static BetaNorResult overlay_sprite_span(uint8_t *pixels, unsigned x, unsigned y, unsigned width, bool prepared)
{
    const ThemeRect rect = theme_animation.rect;
    const unsigned sx = x - rect.x, sy = y - rect.y;
    const bool fade = !prepared && theme_animation.phase != SPRITE_HOLD;
    const bool panel = sprite_panel();
    const unsigned row_table = SPRITE_PALETTE_BYTES + (prepared ? TRACK_ALPHA_BYTES : 0u);
    const unsigned stream = row_table + 2u * (rect.height + 1u);
    BetaNorResult result;
    unsigned packet = theme_animation.packet, end = theme_animation.row_end;
    unsigned run = theme_animation.run_left, ink = theme_animation.run_ink;
    if (sx == 0) {
        uint8_t bounds[4];
        result = beta_theme_read(theme_animation.data + row_table + 2u * sy,
                                 bounds, sizeof(bounds));
        if (result != BETA_NOR_OK) return result;
        packet = theme_u16(bounds);
        end = theme_u16(bounds + 2);
        if (end < packet || end - packet > rect.width || end > theme_animation.bytes - stream)
            return BETA_NOR_RANGE;
        run = end == packet ? rect.width : 0;
        ink = 0;
    }
    uint8_t packets[BETA_NOR_TRANSFER_BYTES];
    unsigned cached = 0, available = 0;
    for (unsigned i = 0; i < width; ++i) {
        if (run == 0) {
            unsigned count = 1;
            for (unsigned byte = 0; byte < count; ++byte) {
                if (packet == end) return BETA_NOR_RANGE;
                if (available == 0) {
                    available = end - packet;
                    if (available > sizeof(packets)) available = sizeof(packets);
                    result = beta_theme_read(theme_animation.data + stream + packet, packets, available);
                    if (result != BETA_NOR_OK) return result;
                    cached = 0;
                }
                const unsigned item = packets[cached++];
                --available;
                ++packet;
                if (byte == 0) {
                    run = (item >> 4) + 1u;
                    ink = item & 15u;
                    if (item == 0xF0u) count = 2;
                } else {
                    if (item > 224u) return BETA_NOR_RANGE;
                    run += item;
                }
            }
        }
        --run;
        const bool visible = ink != 0 && (prepared || sprite_revealed(sx + i, sy, rect));
        if (!visible && (!panel || !fade)) continue;
        uint16_t color = visible ? (uint16_t)theme_u16(theme_animation.palette + 2u * (ink - 1u)) : 0;
        if (fade) {
            const uint16_t underneath = (uint16_t)((unsigned)pixels[2u * i] << 8 | pixels[2u * i + 1u]);
            color = half_ink(color, underneath);
        } else if (prepared) {
            const unsigned palette = ink - 1u;
            const unsigned alpha = (theme.track.alpha[palette / 2u] >> (4u * (palette & 1u))) & 15u;
            if (alpha == 0) continue;
            const uint16_t underneath = (uint16_t)((unsigned)pixels[2u * i] << 8 | pixels[2u * i + 1u]);
            color = blend_track_ink(color, underneath, alpha);
        }
        pixels[2u * i] = (uint8_t)(color >> 8);
        pixels[2u * i + 1u] = (uint8_t)color;
    }
    if (sx + width == rect.width && (packet != end || run != 0)) return BETA_NOR_RANGE;
    result = write_theme_row(x, y, width, pixels);
    if (result == BETA_NOR_OK) {
        theme_animation.packet = (uint16_t)packet;
        theme_animation.row_end = (uint16_t)end;
        theme_animation.run_left = (uint8_t)run;
        theme_animation.run_ink = (uint8_t)ink;
    }
    return result;
}

static BetaNorResult paint_theme_sprite(unsigned x, unsigned y, unsigned width)
{
    const bool fade = theme_animation.phase != SPRITE_HOLD;
    const bool profile = theme_animation.index < 3;
    ThemeTile tile;
    if (sprite_panel() && !fade) {
        for (unsigned i = 0; i < width * 2u; ++i) tile.pixels[i] = 0;
    } else {
        const bool clock = fade || !profile || (beta_theme_features(theme.header) & BETA_THEME_PROFILE_COVER) == 0;
        const BetaNorResult result = compose_theme_tile(&tile, x, y, width, clock);
        if (result != BETA_NOR_OK) return result;
    }
    return overlay_sprite_span(tile.pixels, x, y, width, false);
}

static BetaNorResult paint_track_span(unsigned x, unsigned y, unsigned width, bool content)
{
    if (sprite_panel()) {
        for (unsigned i = 0; i < width * 2u; ++i) theme_row[i] = 0;
    } else {
        const bool profile = theme_animation.index < 3u && (beta_theme_features(theme.header) & BETA_THEME_PROFILE_COVER) != 0;
        const bool hide_locks = theme_animation.index >= 5u;
        const uint32_t strip = hide_locks && y >= TRACK_STRIP_Y ? theme_strip_offset() : 0;
        ThemeTile tile;
        for (unsigned offset = 0; offset < width;) {
            const unsigned left = width - offset;
            const unsigned count = left < THEME_TILE_PIXELS ? left : THEME_TILE_PIXELS;
            const BetaNorResult result = compose_theme_layers(&tile, x + offset, y, count,
                                                              !profile, hide_locks, strip);
            if (result != BETA_NOR_OK) return result;
            for (unsigned i = 0; i < count * 2u; ++i) theme_row[2u * offset + i] = tile.pixels[i];
            offset += count;
        }
    }
    return content ? overlay_sprite_span(theme_row, x, y, width, true) :
                     write_theme_row(x, y, width, theme_row);
}

static NoticeRestore service_profile(void)
{
    const BetaProfileResult result = beta_profile_step();
    if (result == BETA_PROFILE_MORE) return NOTICE_RESTORE_MORE;
    if (result == BETA_PROFILE_WAIT)
        return beta_lcd_frame_active() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
    if (result == BETA_PROFILE_ERROR) {
        // The dedicated owner has already cancelled and released both buses.
        return defer_theme(BETA_NOR_RANGE);
    }
    theme.failures = 0;
    clock_transfer.date_next = 0;
    theme.clock_due = true;
    theme.clock_dirty |= theme.clock_valid ? CLOCK_ALL : 0u;
    theme.colon_dirty |= theme.clock_valid;
    theme.blink_dirty |= theme.blink_offset != 0;
    theme.indicators_dirty |= THEME_INDICATOR_MASK;
    theme.clock = (ThemeCursor){0};
    theme.patch = (ThemeCursor){0};
    theme.indicator = (ThemeCursor){0};
    theme.indicator_slot = 0;
    // Formats7+ restore their matching prepared footer before FINISHED.
    // Preserve the older CPU repair for packages without those footer frames.
    if (theme_num_layouts() && !beta_theme_has_prepared_footer()) {
        const uint32_t mask = lcd_queue_lock();
        if (((theme_animation.num_row | theme_animation.num_flags) & NUM_ROW_PRESENT) != 0) {
            theme_animation.num_row |= NUM_ROW_DIRTY;
            theme_animation.num_cursor = (ThemeCursor){0};
        }
        lcd_queue_unlock(mask);
    }
    invalidate_num_lock();
    return NOTICE_RESTORE_MORE;
}

static NoticeRestore advance_theme_sprite(void)
{
    const bool prepared = theme.header[4] >= TRACK_FORMAT;
    const unsigned request = theme_animation.request;
    if (!theme_animation.dirty && request != 0) {
        const BetaNorResult result = prepared ? load_theme_track(request) : load_theme_sprite(request);
        return result == BETA_NOR_OK ? NOTICE_RESTORE_MORE : defer_theme(result);
    }
    if (prepared && !theme_animation.dirty && theme.track.due) {
        const BetaNorResult result = advance_track_frame();
        return result == BETA_NOR_OK ? NOTICE_RESTORE_MORE : defer_theme(result);
    }
    if (!theme_animation.dirty) return NOTICE_RESTORED;
    const ThemeRect rect = theme_animation.rect, area = theme_animation.footprint;
    const unsigned x = area.x + theme_animation.cursor.x, y = area.y + theme_animation.cursor.y;
    const bool restore = theme_animation.phase == SPRITE_RESTORE;
    unsigned limit = THEME_CLOCK_SPAN_PIXELS;
    unsigned left = area.width - theme_animation.cursor.x;
    bool content = false;
    if (!restore && y >= rect.y && y < (unsigned)rect.y + rect.height) {
        if (x < rect.x) {
            const unsigned gap = rect.x - x;
            if (left > gap) left = gap;
        } else if (x < (unsigned)rect.x + rect.width) {
            content = true;
            if (!prepared) limit = THEME_TILE_PIXELS;
            const unsigned pixels = rect.x + rect.width - x;
            if (left > pixels) left = pixels;
        }
    }
    const unsigned width = left < limit ? left : limit;
    const BetaNorResult result = prepared && !restore ? paint_track_span(x, y, width, content) :
        content ? paint_theme_sprite(x, y, width) :
        restore || !sprite_panel() ? draw_theme_span(x, y, width) :
        paint_panel_span(x, y, width, theme_animation.phase != SPRITE_HOLD);
    if (result != BETA_NOR_OK) return defer_theme(result);
    theme.failures = 0;
    theme_animation.cursor.x += (uint8_t)width;
    if (theme_animation.cursor.x < area.width) return NOTICE_RESTORE_MORE;
    theme_animation.cursor.x = 0;
    if (++theme_animation.cursor.y < area.height) return NOTICE_RESTORE_MORE;
    theme_animation.cursor.y = 0;
    theme_animation.dirty = false;
    if (theme_animation.phase == SPRITE_RESTORE) {
        theme_animation.phase = SPRITE_IDLE;
        theme.clock_due = true;
        theme.track.due = false;
    } else if (prepared) {
        if (theme.track.elapsed >= theme.track.next)
            theme.track.due = true;
    } else {
        theme_animation.wait = theme_animation.phase == SPRITE_HOLD ?
            (theme_animation.index < 3 ? 16u : 14u) : 2u;
    }
    return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
}

static BetaNorResult load_theme_indicators(bool num)
{
    ThemeIndicator layout[THEME_INDICATORS + 1];
    const unsigned count = THEME_INDICATORS + (num ? 1u : 0u);
    const uint32_t offset = num ? theme_num_metadata() : theme_indicators_offset();
    const BetaNorResult result = beta_theme_read(offset, (uint8_t *)layout, count * sizeof(*layout));
    if (result != BETA_NOR_OK) return result;
    for (unsigned i = 0; i < count; ++i) {
        const ThemeRect rect = layout[i].rect;
        if (rect.width == 0 || rect.width > THEME_INDICATOR_SIDE ||
            rect.height == 0 || rect.height > THEME_INDICATOR_SIDE ||
            (unsigned)rect.x + rect.width > LCD_WIDTH ||
            (unsigned)rect.y + rect.height > LCD_HEIGHT ||
            (num && rect.y < TRACK_STRIP_Y)) return BETA_NOR_RANGE;
    }
    for (unsigned i = 0; i < THEME_INDICATORS; ++i) theme.indicators[i] = layout[i];
    if (num) theme_num_indicator = layout[THEME_INDICATORS];
    const uint32_t mask = lcd_queue_lock();
    theme_animation.num_row = (theme_animation.num_row & (NUM_ROW_DIRTY | NUM_LOCK_DIRTY)) |
                              (num ? NUM_ROW_PRESENT | NUM_LOCK_DIRTY : 0u);
    lcd_queue_unlock(mask);
    return BETA_NOR_OK;
}

static BetaNorResult paint_num_active(void)
{
    const ThemeRect rect = theme_num_indicator.rect;
    for (unsigned x = 0; x < rect.width; ++x) {
        theme_row[x * 2u] = theme_num_indicator.color[1];
        theme_row[x * 2u + 1u] = theme_num_indicator.color[0];
    }
    // One bounded small-square job, like the continuous reference glyph job.
    // No scheduling gap is inserted between its rows (at most 16x16 pixels).
    for (unsigned row = 0; row < rect.height; ++row) {
        const BetaNorResult result = write_theme_row(rect.x, rect.y + row, rect.width, theme_row);
        if (result != BETA_NOR_OK) return result;
    }
    return BETA_NOR_OK;
}

static BetaNorResult paint_num_inactive(uint8_t indicators)
{
    const ThemeRect rect = theme_num_indicator.rect;
    ThemeTile tile;
    for (unsigned row = 0; row < rect.height; ++row) {
        // Freeze the requested OFF image for this whole bounded square. Live
        // NUM flags may change (even OFF/ON/OFF) between its rows; they must
        // not leak back into the background composition.
        BetaNorResult result = compose_theme_layers(&tile, rect.x, rect.y + row,
                                                    rect.width, true, true, theme_num_strip());
        if (result != BETA_NOR_OK) return result;
        theme_paint_keyboard_indicators(&tile, indicators);
        result = write_theme_row(rect.x, rect.y + row, rect.width, tile.pixels);
        if (result != BETA_NOR_OK) return result;
    }
    return BETA_NOR_OK;
}

static NoticeRestore restore_theme_num_lock(void)
{
    uint32_t mask = lcd_queue_lock();
    const uint8_t flags = theme_animation.num_flags;
    const uint8_t indicators = theme.indicator_flags;
    if (theme_num_layout_pending()) {
        lcd_queue_unlock(mask);
        return NOTICE_RESTORE_MORE;
    }
    if ((flags & NUM_ROW_PRESENT) == 0) {
        theme_animation.num_row &= (uint8_t)~NUM_LOCK_DIRTY;
        lcd_queue_unlock(mask);
        return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
    }
    lcd_queue_unlock(mask);
    const BetaNorResult result = (flags & NUM_LOCK) != 0 ?
        paint_num_active() : paint_num_inactive(indicators);
    if (result != BETA_NOR_OK) return defer_theme(result);
    theme.failures = 0;
    // Only metadata is protected. A new edge either fails this receipt or
    // runs after unlock and sets the bit again; no LCD/NOR work masks IRQs.
    mask = lcd_queue_lock();
    if (flags == theme_animation.num_flags && !theme_num_layout_pending())
        theme_animation.num_row &= (uint8_t)~NUM_LOCK_DIRTY;
    lcd_queue_unlock(mask);
    return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
}

static bool finish_num_layout(unsigned sent)
{
    const uint32_t mask = lcd_queue_lock();
    const bool current = ((sent ^ theme_animation.num_flags) & NUM_ROW_PRESENT) == 0 &&
                         ((theme_animation.num_row ^ theme_animation.num_flags) & NUM_ROW_PRESENT) == 0;
    if (current) {
        theme_animation.num_row &= (uint8_t)~NUM_ROW_DIRTY;
        if ((sent & NUM_ROW_PRESENT) != 0) theme_animation.num_row |= NUM_LOCK_DIRTY;
        theme.indicators_dirty |= THEME_INDICATOR_MASK;
        theme.indicator_slot = 0;
        theme.indicator = (ThemeCursor){0};
    }
    lcd_queue_unlock(mask);
    return current;
}

static unsigned num_composed_rows(void)
{
    // Prepared NUM strips contain labels/background, never live calendar
    // text or eyes. Compose their intersecting prefix before transferring
    // the remaining label strip; do not erase text and repair it later.
    unsigned end = TRACK_STRIP_Y;
    if (theme.clock_valid) {
        for (unsigned i = 0; i < 3u; ++i) {
            const ThemeRect rect = theme_field(i == 0 ? 6u : i == 1 ? 16u : 22u);
            const unsigned bottom = (unsigned)rect.y + rect.height;
            if (bottom > end) end = bottom;
        }
    }
    if (theme.blink_offset != 0) {
        const ThemeRect eyes = theme_field(28);
        const unsigned bottom = (unsigned)eyes.y + eyes.height;
        if (bottom > end) end = bottom;
    }
    return end < LCD_HEIGHT ? end - TRACK_STRIP_Y : LCD_HEIGHT - TRACK_STRIP_Y;
}

static NoticeRestore restore_theme_num(void)
{
    const unsigned flags = theme_animation.num_flags;
    const bool num = (flags & NUM_ROW_PRESENT) != 0;
    if (theme.header[4] >= TRACK_OSD_FORMAT) {
        if (theme_animation.num_cursor.x == UINT8_MAX) {
            const BetaLcdFrameResult done = beta_lcd_frame_poll();
            if (done == BETA_LCD_FRAME_BUSY) return NOTICE_RESTORE_MORE;
            const unsigned sent = theme_animation.num_cursor.y;
            theme_animation.num_cursor = (ThemeCursor){0};
            if (done != BETA_LCD_FRAME_DONE) return defer_theme(BETA_NOR_IO);
            if (!finish_num_layout(sent)) return NOTICE_RESTORE_MORE;
            theme.failures = 0;
            return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
        }
    }
    if (num != ((theme_animation.num_row & NUM_ROW_PRESENT) != 0)) {
        const BetaNorResult result = load_theme_indicators(num);
        if (result != BETA_NOR_OK) return defer_theme(result);
        theme_animation.num_cursor = (ThemeCursor){0};
        const uint32_t mask = lcd_queue_lock();
        theme_animation.num_row |= NUM_ROW_DIRTY;
        lcd_queue_unlock(mask);
        return NOTICE_RESTORE_MORE;
    }
    const unsigned composed = theme.header[4] >= TRACK_OSD_FORMAT ?
        num_composed_rows() : LCD_HEIGHT - TRACK_STRIP_Y;
    if (theme_animation.num_cursor.y >= composed && composed < LCD_HEIGHT - TRACK_STRIP_Y) {
        const unsigned first = TRACK_STRIP_Y + composed;
        const unsigned bytes = LCD_WIDTH * (LCD_HEIGHT - first) * 2u;
        uint32_t address;
        const uint32_t offset = theme_clean_dma_strip() + TRACK_STRIP_BYTES * (num ? 2u : 1u) +
                                composed * LCD_WIDTH * 2u;
        if (!beta_theme_contiguous_address(offset, bytes, &address))
            return beta_theme_pending() ? NOTICE_RESTORE_RETRY : defer_theme(BETA_NOR_RANGE);
        const BetaNorResult result = beta_lcd_frame_start(0, first, LCD_WIDTH, LCD_HEIGHT - first, address);
        if (result != BETA_NOR_OK) return defer_theme(result);
        theme_animation.num_cursor = (ThemeCursor){UINT8_MAX, (uint8_t)flags};
        return NOTICE_RESTORE_MORE;
    }
    const ThemeCursor cursor = theme_animation.num_cursor;
    const unsigned left = LCD_WIDTH - cursor.x;
    const unsigned width = left < THEME_CLOCK_SPAN_PIXELS ? left : THEME_CLOCK_SPAN_PIXELS;
    const BetaNorResult result = draw_theme_span(cursor.x, TRACK_STRIP_Y + cursor.y, width);
    if (result != BETA_NOR_OK) return defer_theme(result);
    theme.failures = 0;
    // A new presence edge can reset this cursor from the USB callback.
    // Receipt and advance are one metadata-only operation, after the row.
    const uint32_t mask = lcd_queue_lock();
    if (((flags ^ theme_animation.num_flags) & NUM_ROW_PRESENT) != 0) {
        lcd_queue_unlock(mask);
        return NOTICE_RESTORE_MORE;
    }
    theme_animation.num_cursor.x += (uint8_t)width;
    if (theme_animation.num_cursor.x < LCD_WIDTH) {
        lcd_queue_unlock(mask);
        return NOTICE_RESTORE_MORE;
    }
    theme_animation.num_cursor.x = 0;
    if (++theme_animation.num_cursor.y < LCD_HEIGHT - TRACK_STRIP_Y) {
        lcd_queue_unlock(mask);
        return NOTICE_RESTORE_MORE;
    }
    theme_animation.num_cursor.y = 0;
    (void)finish_num_layout(flags);
    lcd_queue_unlock(mask);
    return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
}

static NoticeRestore finish_clock_transfer(void)
{
    const BetaLcdFrameResult result = beta_lcd_frame_poll();
    if (result == BETA_LCD_FRAME_BUSY) return NOTICE_RESTORE_MORE;
    const unsigned slot = clock_transfer.slot;
    clock_transfer.active = false;
    if (result != BETA_LCD_FRAME_DONE) return defer_theme(BETA_NOR_IO);
    // Valid package geometry can overlap a cached clock patch and NUM.
    // Reconstruct the submitted rectangle using pure metadata, after DONE;
    // no new frame owner, persistent state or NOR read is needed here.
    BetaClockFrame frame;
    if (!beta_clock_frame(theme.header, theme_clock_cache(), clock_transfer.split,
                          slot, clock_transfer.value, &frame)) return defer_theme(BETA_NOR_RANGE);
    const ThemeRect num = theme_num_indicator.rect;
    if (frame.x < (unsigned)num.x + num.width && num.x < (unsigned)frame.x + frame.width &&
        frame.y < (unsigned)num.y + num.height && num.y < (unsigned)frame.y + frame.height)
        invalidate_num_lock();
    // Cached patches carry their original background. Any lamp square
    // crossed by that opaque patch must be composed again, not only NUM.
    uint8_t indicators = 0;
    for (unsigned i = 0; i < THEME_INDICATORS; ++i) {
        const ThemeRect rect = theme.indicators[i].rect;
        if (frame.x < (unsigned)rect.x + rect.width && rect.x < (unsigned)frame.x + frame.width &&
            frame.y < (unsigned)rect.y + rect.height && rect.y < (unsigned)frame.y + frame.height)
            indicators |= theme_indicator_bits[i];
    }
    if (indicators != 0) {
        const uint32_t mask = lcd_queue_lock();
        theme.indicators_dirty |= indicators;
        theme.indicator_slot = 0;
        theme.indicator = (ThemeCursor){0};
        lcd_queue_unlock(mask);
    }
    theme.failures = 0;
    if (slot < 4u) theme.clock_dirty &= (uint8_t)~(1u << slot);
    else if (slot == 4u) {
        if (theme.colon_second_phase == clock_transfer.value) theme.colon_dirty = false;
    }
    else if (slot == 5u) theme.clock_dirty &= (uint8_t)~CLOCK_WEEKDAY;
    else if (slot == 6u) clock_transfer.date_next = 1;
    else {
        clock_transfer.date_next = 0;
        theme.clock_dirty &= (uint8_t)~CLOCK_DATE;
    }
    return NOTICE_RESTORE_MORE;
}

static NoticeRestore start_clock_transfer(void)
{
    unsigned slot, value;
    if (theme.clock_dirty != 0) {
        unsigned field = 0;
        while ((theme.clock_dirty & (1u << field)) == 0) ++field;
        if (field < 4u) {
            slot = field;
            value = field == 0 ? theme.hour / 10u : field == 1 ? theme.hour % 10u :
                    field == 2 ? theme.minute / 10u : theme.minute % 10u;
        } else if (field == 4u) { slot = 5; value = theme.weekday; }
        else if (clock_transfer.date_next == 0) { slot = 6; value = theme.day - 1u; }
        else { slot = 7; value = theme.month - 1u; }
    } else { slot = 4; value = theme.colon_second_phase; }
    BetaClockFrame frame;
    if (!beta_clock_frame(theme.header, theme_clock_cache(), clock_transfer.split, slot, value, &frame))
        return defer_theme(BETA_NOR_RANGE);
    const bool compact = theme.header[4] >= TRACK_COMPACT_CLOCK_FORMAT;
    const unsigned raw = 2u * frame.width * frame.height;
    const unsigned stored = compact ? 2u * ((raw + 511u) / 512u) : raw;
    uint32_t address;
    if (!beta_theme_contiguous_address(frame.offset, stored, &address))
        return beta_theme_pending() ? NOTICE_RESTORE_RETRY : defer_theme(BETA_NOR_RANGE);
    BetaNorResult result;
    if (compact) {
        uint32_t pool, pool_bytes, zero;
        if (!beta_theme_dictionary(&pool, &pool_bytes, &zero)) return defer_theme(BETA_NOR_RANGE);
        result = beta_lcd_frame_start_dictionary(frame.x, frame.y, frame.width, frame.height,
                                             address, pool, pool_bytes, zero);
    } else result = beta_lcd_frame_start(frame.x, frame.y, frame.width, frame.height, address);
    if (result != BETA_NOR_OK) return defer_theme(result);
    clock_transfer.slot = (uint8_t)slot;
    clock_transfer.value = (uint8_t)value;
    clock_transfer.active = true;
    return NOTICE_RESTORE_MORE;
}

static NoticeRestore service_movie(void)
{
    const BetaAnimationResult result = beta_animation_step(theme.header, OVERLAY_DIRTY != 0);
    if (result == BETA_ANIMATION_ERROR) {
        beta_profile_cancel();
        return defer_theme(BETA_NOR_RANGE);
    }
    if (result == BETA_ANIMATION_WAIT)
        return beta_lcd_frame_active() ? NOTICE_RESTORE_MORE : NOTICE_RESTORE_RETRY;
    if (result == BETA_ANIMATION_MORE) return NOTICE_RESTORE_MORE;
    OVERLAY_DIRTY = 0;
    if (NOTICE_STATE != NOTICE_VISIBLE) STOCK_CALL(0xF1B6u, StockAction)();
    NOTICE_STATE = NOTICE_VISIBLE;
    theme.loaded = true;
    theme.display_status = BETA_THEME_DISPLAY_DRAWN;
    return NOTICE_RESTORED;
}

static void overlay_restore_rows(unsigned dirty, unsigned *first, unsigned *end)
{
    *first = (dirty & OVERLAY_RESET) != 0 ? RESET_Y : VERSION_Y;
    *end = (dirty & OVERLAY_VERSION) != 0 ? VERSION_Y + VERSION_MASK_HEIGHT :
           RESET_Y + RESET_MASK_HEIGHT;
    if ((dirty & (OVERLAY_CALCULATOR_FULL | OVERLAY_GAME_FRAME)) != 0) {
        *first = 0;
        *end = LCD_HEIGHT;
        return;
    }
    if ((dirty & OVERLAY_GAME_HINT) != 0) {
        const unsigned y = (LCD_HEIGHT - GAME_HINT_MASK_HEIGHT) / 2u;
        if ((dirty & (OVERLAY_RESET | OVERLAY_VERSION)) == 0 || y < *first) *first = y;
        if ((dirty & (OVERLAY_RESET | OVERLAY_VERSION)) == 0 ||
            y + GAME_HINT_MASK_HEIGHT > *end) *end = y + GAME_HINT_MASK_HEIGHT;
        return;
    }
    if ((dirty & OVERLAY_CALCULATOR) == 0) return;
    if ((dirty & (OVERLAY_RESET | OVERLAY_VERSION)) == 0) {
        *first = BETA_CALC_PANEL_Y;
        *end = BETA_CALC_PANEL_END;
    } else {
        if (*first > BETA_CALC_PANEL_Y) *first = BETA_CALC_PANEL_Y;
        if (*end < BETA_CALC_PANEL_END) *end = BETA_CALC_PANEL_END;
    }
}

static NoticeRestore restore_theme_screen(void)
{
    if (clock_transfer.active) return finish_clock_transfer();
    if (!lcd_available()) return NOTICE_RESTORE_RETRY;
    if (!theme.header_loaded) {
        const BetaNorResult result = beta_theme_read(0, theme.header, sizeof(theme.header));
        if (result != BETA_NOR_OK) return defer_theme(result);
        // The store validates the exact package size and all geometry before
        // publishing a slot. Do not use the cached header after invalidation.
        if (theme.header[0] != 'M' || theme.header[1] != 'T' ||
            theme.header[2] != 'H' || theme.header[3] != '1' ||
            (theme.header[4] < 1 || theme.header[4] > TRACK_GENERIC_FORMAT))
            return defer_theme(BETA_NOR_RANGE);
        if (!beta_theme_is_movie(theme.header) && theme.header[30] != 0) {
            theme.blink_offset = theme_masks_end();
            theme.blink_wait = THEME_BLINK_OPEN_TICKS;
        }
        theme.header_loaded = true;
        if (theme.header[4] != 1) return NOTICE_RESTORE_MORE;
        theme.loaded = theme.full = theme.clock_due = true;
        return NOTICE_RESTORE_MORE;
    }
    if (movie_mode()) return service_movie();
    if (!theme.loaded) {
        if (theme.header[4] >= TRACK_OSD_FORMAT && clock_transfer.split == 0) {
            uint8_t metadata[2];
            const BetaNorResult result = beta_theme_read(theme_clock_cache(), metadata, sizeof(metadata));
            if (result != BETA_NOR_OK) return defer_theme(result);
            if (metadata[1] != 0 || beta_clock_cache_bytes(theme.header, metadata[0]) == 0)
                return defer_theme(BETA_NOR_RANGE);
            clock_transfer.split = metadata[0];
            return NOTICE_RESTORE_MORE;
        }
        const bool clock_layouts = theme_num_layouts();
        if (clock_layouts) theme_animation.num_flags = beta_kd_num_flags();
        const bool num = clock_layouts && (theme_animation.num_flags & NUM_ROW_PRESENT) != 0;
        const BetaNorResult result = load_theme_indicators(num);
        if (result != BETA_NOR_OK) return defer_theme(result);
        theme.indicator_flags = beta_rgb_indicator_flags() & THEME_INDICATOR_MASK;
        theme.loaded = theme.full = theme.clock_due = true;
        if (theme.header[4] >= 3 && theme.blink_offset != 0) theme_eye_target();
        return NOTICE_RESTORE_MORE;
    }
    if (theme.header[4] >= TRACK_OSD_FORMAT && theme_animation.num_cursor.x == UINT8_MAX)
        return restore_theme_num();
    if (theme.clock_due && OVERLAY_PENDING == OVERLAY_NONE && (!theme.full || !theme.clock_valid) &&
        theme_animation.phase == SPRITE_IDLE && !beta_profile_pending()) {
        clock_transfer.date_next = 0;
        theme_read_clock();
        return NOTICE_RESTORE_MORE;
    }
    if (beta_profile_pending() && !theme.full && OVERLAY_DIRTY == 0) {
        // Finish a previously visible RLE event before the new frame owner starts.
        if (theme_animation.phase != SPRITE_IDLE) return advance_theme_sprite();
        return service_profile();
    }
    const unsigned dirty = OVERLAY_DIRTY;
    if ((dirty & OVERLAY_GAME_FRAME) != 0 && theme.patch.x == 0 && !beta_theme_pending()) {
        const BetaNorResult result = draw_game_restore_row(theme.patch.y);
        if (result != BETA_NOR_OK) return defer_theme(result);
        theme.failures = 0;
        if (++theme.patch.y < LCD_HEIGHT) return NOTICE_RESTORE_MORE;
        theme.patch.y = 0;
        OVERLAY_DIRTY = 0;
        return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
    }
    const bool full = dirty == 0 && theme.full;
    if (dirty == 0 && !full && (theme_animation.phase != SPRITE_IDLE || theme_animation.request != 0))
        return advance_theme_sprite();
    if (dirty == 0 && !full && theme_num_layout_pending())
        return restore_theme_num();
    if (theme.header[4] >= TRACK_OSD_FORMAT && dirty == 0 && !full && !theme.blink_dirty &&
        (theme.clock_dirty != 0 || theme.colon_dirty)) return start_clock_transfer();
    const bool clock_update = dirty == 0 && !full && !theme.blink_dirty && theme.clock_dirty != 0;
    const bool small_patch = dirty == 0 && !full && !theme.blink_dirty && !clock_update && !theme.colon_dirty;
    // Layout changes precede the clock, but a lock-only square follows all
    // pending cached/CPU clock patches, including the second date half.
    if (small_patch && clock_transfer.date_next == 0 &&
        (theme_animation.num_row & NUM_LOCK_DIRTY) != 0)
        return restore_theme_num_lock();
    const bool indicator = small_patch && theme.indicators_dirty != 0;
    if (small_patch && !indicator) return NOTICE_RESTORED;
    ThemeRect rect;
    ThemeCursor *cursor = &theme.patch;
    unsigned clock_slot = 0;
    const unsigned limit = clock_update || (dirty & (OVERLAY_CALCULATOR_PIXELS | OVERLAY_GAME_FRAME)) != 0 ?
                           THEME_CLOCK_SPAN_PIXELS : THEME_TILE_PIXELS;
    if (dirty != 0) {
        unsigned start, end;
        overlay_restore_rows(dirty, &start, &end);
        rect = (ThemeRect){0, start, LCD_WIDTH, end - start};
    } else if (full) {
        cursor = &theme.frame;
        rect = (ThemeRect){0, 0, LCD_WIDTH, LCD_HEIGHT};
    } else if (theme.blink_dirty) {
        rect = theme_field(28);
    } else if (clock_update) {
        while ((theme.clock_dirty & (1u << clock_slot)) == 0) ++clock_slot;
        cursor = &theme.clock;
        rect = theme_clock_field(clock_slot);
    } else if (theme.colon_dirty) {
        rect = theme_field(6);
        rect.x += 2u * (rect.width + theme.header[10]);
        rect.width = theme.header[11];
    } else {
        if (theme.indicator_slot == 0) {
            for (unsigned i = 0; i < THEME_INDICATORS; ++i) {
                if ((theme.indicators_dirty & theme_indicator_bits[i]) != 0) {
                    theme.indicator_slot = (uint8_t)(i + 1u);
                    break;
                }
            }
        }
        cursor = &theme.indicator;
        rect = theme.indicators[theme.indicator_slot - 1u].rect;
    }
    const unsigned left = rect.width - cursor->x;
    const unsigned width = left < limit ? left : limit;
    const ThemeCursor sent_cursor = *cursor;
    const unsigned sent_indicator = theme.indicator_slot;
    const uint8_t sent_flags = theme.indicator_flags;
    const uint8_t sent_num_flags = theme_animation.num_flags;
    const BetaNorResult result = indicator ?
        draw_indicator_span(rect.x + cursor->x, rect.y + cursor->y, width, sent_flags, sent_num_flags) :
        draw_theme_span(rect.x + cursor->x, rect.y + cursor->y, width);
    if (result != BETA_NOR_OK) return defer_theme(result);
    theme.failures = 0;
    if (indicator) {
        // An indicator edge can reset this cursor while the NOR/LCD span is
        // being composed. Never acknowledge that new edge with an old row.
        const uint32_t mask = lcd_queue_lock();
        if (theme.indicator_slot != sent_indicator || theme.indicator_flags != sent_flags ||
            theme_animation.num_flags != sent_num_flags ||
            cursor->x != sent_cursor.x || cursor->y != sent_cursor.y || theme_num_layout_pending()) {
            lcd_queue_unlock(mask);
            return NOTICE_RESTORE_MORE;
        }
        cursor->x += (uint8_t)width;
        if (cursor->x >= rect.width) {
            cursor->x = 0;
            if (++cursor->y >= rect.height) {
                cursor->y = 0;
                theme.indicators_dirty &= (uint8_t)~theme_indicator_bits[sent_indicator - 1u];
                theme.indicator_slot = 0;
            }
        }
        lcd_queue_unlock(mask);
        return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
    }
    cursor->x += (uint8_t)width;
    if (cursor->x < rect.width) return NOTICE_RESTORE_MORE;
    cursor->x = 0;
    if (++cursor->y < rect.height) return NOTICE_RESTORE_MORE;
    cursor->y = 0;
    if (dirty != 0) {
        OVERLAY_DIRTY = 0;
    } else if (full) {
        theme.full = false;
        theme.colon_dirty = false;
        if (NOTICE_STATE != NOTICE_VISIBLE) STOCK_CALL(0xF1B6u, StockAction)();
        NOTICE_STATE = NOTICE_VISIBLE;
        theme.display_status = BETA_THEME_DISPLAY_DRAWN;
    } else if (theme.blink_dirty) {
        theme.blink_dirty = false;
    } else if (clock_update) {
        theme.clock_dirty &= (uint8_t)~(1u << clock_slot);
    } else {
        theme.colon_dirty = false;
    }
    return theme_work_pending() ? NOTICE_RESTORE_MORE : NOTICE_RESTORED;
}

static NoticeRestore restore_main_screen(bool incremental)
{
    if (incremental && beta_theme_ready() && !theme.rejected)
        return restore_theme_screen();
    const unsigned state = NOTICE_STATE;
    const unsigned dirty = OVERLAY_DIRTY;
    if (state == NOTICE_VISIBLE && dirty == 0) {
        return NOTICE_RESTORED;
    }
    if (state == NOTICE_UNINITIALIZED || !lcd_available()) {
        return NOTICE_RESTORE_RETRY;
    }
    unsigned first = 0;
    unsigned end = LCD_HEIGHT;
    if (state == NOTICE_VISIBLE) {
        overlay_restore_rows(dirty, &first, &end);
    }
    unsigned batch_end = end;
    if (incremental) {
        const unsigned next = NOTICE_RESTORE_ROW;
        if (next > first && next < end) {
            first = next;
        }
        if (end - first > NOTICE_ROWS_PER_JOB) {
            batch_end = first + NOTICE_ROWS_PER_JOB;
        }
    }
    if (!draw_notice_rows(first, batch_end)) {
        return NOTICE_RESTORE_RETRY;
    }
    if (batch_end < end) {
        NOTICE_RESTORE_ROW = (uint8_t)batch_end;
        return NOTICE_RESTORE_MORE;
    }
    NOTICE_RESTORE_ROW = 0;
    OVERLAY_DIRTY = 0;
    NOTICE_STATE = NOTICE_VISIBLE;
    if (state != NOTICE_VISIBLE) {
        STOCK_CALL(0xF1B6u, StockAction)();
    }
    return NOTICE_RESTORED;
}

void beta_show_boot_notice(void)
{
    beta_profile_cancel();
    clock_transfer.active = false;
    if (beta_nor_clear_locked()) return;
    uint32_t exception;
    __asm volatile("mrs %0, ipsr" : "=r"(exception));
    // Native BOOT can call this from USB IRQ. Keep the already drawn static
    // screen; external NOR transactions are foreground-only.
    if (exception != 0) return;
    if (NOTICE_STATE == NOTICE_UNINITIALIZED ||
        (NOTICE_STATE == NOTICE_VISIBLE && OVERLAY_DIRTY == 0) ||
        (STOCK_WORD(0x4005E000u) & SPI0_CLOCK) == 0) {
        return;
    }
    // The shared driver owns readiness, byte drain and LCD CS/DC state.
    if (lcd_available()) {
        (void)restore_main_screen(false);
    }
}

void beta_lcd_assets_changed(void)
{
    if (beta_theme_ready() && theme.loaded && !theme.rejected) return;
    NOTICE_STATE = NOTICE_NEEDS_DRAW;
    NOTICE_RESTORE_ROW = 0;
    post_overlay_job(RESTORE_JOB);
}

void beta_theme_changed(void)
{
    beta_profile_cancel();
    clock_transfer = (ClockTransfer){0};
    const uint8_t held_eyes = theme.eye_keys & (uint8_t)~EYE_TAB;
    kd_bytes_zero(&theme, sizeof(theme));
    theme.eye_keys = held_eyes;
    kd_bytes_zero(&theme_animation, sizeof(theme_animation));
    if (NOTICE_STATE == NOTICE_UNINITIALIZED) return;
    if (!beta_theme_ready()) {
        NOTICE_STATE = NOTICE_NEEDS_DRAW;
        NOTICE_RESTORE_ROW = 0;
    }
    if (OVERLAY_PENDING == OVERLAY_NONE && RESET_ARMED == 0 &&
        (OVERLAY_DIRTY == 0 || LCD_HOLD_TICKS == 0)) post_overlay_job(RESTORE_JOB);
}

void beta_theme_indicators_changed(uint8_t flags)
{
    if (!beta_theme_ready() || !theme.loaded || theme.rejected || movie_mode() || theme.header[4] == 1) return;
    flags &= THEME_INDICATOR_MASK;
    const uint8_t changed = flags ^ theme.indicator_flags;
    if (changed == 0) return;
    const bool queued = theme_work_pending();
    theme.indicator_flags = flags;
    if ((changed & 1u) != 0 && theme.header[4] >= 3 && theme.blink_offset != 0) theme_eye_target();
    theme.indicators_dirty |= changed;
    if (theme.indicator_slot != 0 &&
        (changed & theme_indicator_bits[theme.indicator_slot - 1u]) != 0)
        theme.indicator = (ThemeCursor){0};
    if (theme_animation.phase == SPRITE_IDLE) wake_theme(queued);
}

void beta_theme_num_changed(uint8_t flags)
{
    if (movie_mode()) return;
    flags &= NUM_ROW_PRESENT | NUM_LOCK;
    if ((flags & NUM_ROW_PRESENT) == 0) flags = 0;
    const bool queued = theme_work_pending();
    const uint32_t mask = lcd_queue_lock();
    const uint8_t previous = theme_animation.num_flags;
    if (flags == previous) { lcd_queue_unlock(mask); return; }
    theme_animation.num_flags = flags;
    if (!theme.loaded || theme.rejected || !theme_num_layouts()) {
        lcd_queue_unlock(mask);
        return;
    }
    if (((previous ^ flags) & NUM_ROW_PRESENT) != 0) {
        theme_animation.num_row |= NUM_ROW_DIRTY;
        if (theme_animation.num_cursor.x != UINT8_MAX)
            theme_animation.num_cursor = (ThemeCursor){0};
    } else theme_animation.num_row |= NUM_LOCK_DIRTY;
    lcd_queue_unlock(mask);
    if (theme_animation.phase == SPRITE_IDLE) wake_theme(queued);
}

// Keep the compositor's working stack out of the game callbacks.
static __attribute__((noinline)) void service_screen_overlay(void)
{
    if (movie_mode() && OVERLAY_PENDING != OVERLAY_NONE) {
        bool restored;
        const BetaAnimationResult result = beta_animation_prepare_overlay(theme.header, &restored);
        if (result == BETA_ANIMATION_ERROR) {
            beta_profile_cancel();
            (void)defer_theme(BETA_NOR_RANGE);
            post_overlay_job(RESTORE_JOB);
            return;
        }
        if (result != BETA_ANIMATION_DRAWN) {
            if (result == BETA_ANIMATION_MORE || beta_lcd_frame_active()) post_overlay_job(OVERLAY_JOB);
            else LCD_HOLD_TICKS = 1;
            return;
        }
        // A full GIF restore erased both the media card and any preceding
        // Fn text. Mark that backing clean before drawing the new overlay.
        if (restored) OVERLAY_DIRTY = 0;
    }
    if (movie_mode() && beta_animation_busy()) {
        const BetaAnimationResult result = beta_animation_finish();
        if (result == BETA_ANIMATION_ERROR) {
            beta_profile_cancel();
            (void)defer_theme(BETA_NOR_RANGE);
            post_overlay_job(RESTORE_JOB);
        }
        else if (result == BETA_ANIMATION_WAIT) LCD_HOLD_TICKS = 1;
        else post_overlay_job(OVERLAY_JOB);
        return;
    }
    if (clock_transfer.active) {
        const NoticeRestore result = finish_clock_transfer();
        if (result == NOTICE_RESTORE_MORE) post_overlay_job(OVERLAY_JOB);
        else if (result == NOTICE_RESTORE_RETRY) LCD_HOLD_TICKS = 1;
        else if (OVERLAY_PENDING == OVERLAY_CALCULATOR || beta_game_holding()) post_overlay_job(OVERLAY_JOB);
        return;
    }
    if (theme.header[4] >= TRACK_OSD_FORMAT && theme_animation.num_cursor.x == UINT8_MAX) {
        const NoticeRestore result = restore_theme_num();
        if (result == NOTICE_RESTORE_MORE) post_overlay_job(OVERLAY_JOB);
        else if (result == NOTICE_RESTORE_RETRY) LCD_HOLD_TICKS = 1;
        else if (OVERLAY_PENDING == OVERLAY_CALCULATOR || beta_game_holding()) post_overlay_job(OVERLAY_JOB);
        return;
    }
    if (!movie_mode() && beta_profile_pending()) {
        const NoticeRestore result = theme_animation.phase != SPRITE_IDLE ?
            advance_theme_sprite() : service_profile();
        if (result == NOTICE_RESTORE_MORE) post_overlay_job(OVERLAY_JOB);
        else if (result == NOTICE_RESTORE_RETRY) LCD_HOLD_TICKS = 1;
        else if (OVERLAY_PENDING == OVERLAY_CALCULATOR || beta_game_holding()) post_overlay_job(OVERLAY_JOB);
        return;
    }
    const unsigned overlay = OVERLAY_PENDING;
    if (overlay == OVERLAY_NONE) {
        return;
    }
    if (overlay == OVERLAY_CALCULATOR) {
        const bool themed = beta_theme_ready() && !theme.rejected;
        const bool background_pending = themed ? !theme.loaded || theme.full :
                                        NOTICE_STATE != NOTICE_VISIBLE;
        if (calculator.phase != CALC_ACTIVE && background_pending) {
            /* Complete a theme/notice already being restored before writing
               transparent strokes, so a pending base cannot overwrite them. */
            const NoticeRestore result = restore_main_screen(true);
            if (result == NOTICE_RESTORE_RETRY) LCD_HOLD_TICKS = 1;
            else post_overlay_job(OVERLAY_JOB);
            return;
        }
        calculator_draw();
        return;
    }
    if ((NOTICE_STATE != NOTICE_VISIBLE && (!beta_theme_ready() || theme.rejected)) ||
        (OVERLAY_DIRTY & (OVERLAY_CALCULATOR_PIXELS | OVERLAY_GAME_FRAME)) != 0 ||
        (overlay == OVERLAY_VERSION && (OVERLAY_DIRTY & OVERLAY_RESET) != 0) ||
        (overlay == OVERLAY_GAME_HINT && (OVERLAY_DIRTY & (OVERLAY_VERSION | OVERLAY_RESET)) != 0)) {
        if (restore_main_screen(true) == NOTICE_RESTORE_RETRY) {
            LCD_HOLD_TICKS = 1;
            return;
        }
        post_overlay_job(OVERLAY_JOB);
        return;
    }
    if (!lcd_available()) {
        LCD_HOLD_TICKS = 1;
        return;
    }
    if (overlay == OVERLAY_GAME_HINT) {
        const unsigned row = OVERLAY_ROW;
        const unsigned x = (LCD_WIDTH - GAME_HINT_MASK_WIDTH) / 2u;
        const unsigned y = (LCD_HEIGHT - GAME_HINT_MASK_HEIGHT) / 2u + row;
        const unsigned stride = GAME_HINT_MASK_WIDTH / 8u;
        unsigned budget = SPI_POLL_BUDGET;
        OVERLAY_DIRTY |= OVERLAY_GAME_HINT;
        if (!draw_mask_ink(game_hint_mask + row * stride, x, y,
                           GAME_HINT_MASK_WIDTH, 0xFFu, &budget)) {
            LCD_HOLD_TICKS = 1;
        } else if (row + 1u < GAME_HINT_MASK_HEIGHT) {
            OVERLAY_ROW = (uint8_t)(row + 1u);
            post_overlay_job(OVERLAY_JOB);
        } else OVERLAY_PENDING = OVERLAY_NONE;
        return;
    }
    const OverlayMask *mask = overlay == OVERLAY_RESET ? &reset_overlay : &version_overlay;
    const unsigned first = OVERLAY_ROW;
    unsigned end = first + (overlay == OVERLAY_RESET ? RESET_ROWS_PER_JOB : VERSION_ROWS_PER_JOB);
    if (end > mask->height) {
        end = mask->height;
    }
    OVERLAY_DIRTY |= (uint8_t)overlay;
    if (!draw_overlay_rows(mask, first, end)) {
        LCD_HOLD_TICKS = 1;
        return;
    }
    if (end < mask->height) {
        OVERLAY_ROW = (uint8_t)end;
        post_overlay_job(OVERLAY_JOB);
        return;
    }
    OVERLAY_PENDING = OVERLAY_NONE;
    // Version text has its own timeout. The prompt follows the key hold.
    LCD_HOLD_TICKS = overlay == OVERLAY_VERSION ?
        HOLD_TICKS + (STOCK_DIVIDER_PHASE >= 25u) : 0;
}

void beta_version_expire(void)
{
    if (beta_nor_clear_locked()) return;
    if (calculator.phase != CALC_CLOSED) {
        const uint32_t mask = lcd_queue_lock();
        calculator_expire(beta_rgb_tick_time());
        if (calculator.phase != CALC_CLOSED) {
            if (OVERLAY_PENDING == OVERLAY_CALCULATOR) post_overlay_job(OVERLAY_JOB);
            else LCD_HOLD_TICKS = 1;
        }
        lcd_queue_unlock(mask);
        return;
    }
    theme.timer_armed = false;
    if (OVERLAY_PENDING != OVERLAY_NONE) {
        post_overlay_job(OVERLAY_JOB);
    } else if (RESET_ARMED != 0) {
        return;
    } else if (OVERLAY_DIRTY != 0 || NOTICE_STATE == NOTICE_NEEDS_DRAW || theme_work_pending()) {
        post_overlay_job(RESTORE_JOB);
    } else if (beta_theme_ready() && theme.loaded && !theme.rejected) {
        theme_arm_timer();
    }
}

// Runs from the native LCD worker after dequeue. Launch and the first frame
// get separate jobs so the stock loop can service USB and the watchdog in between.
void beta_overlay_job(void)
{
    if (beta_nor_clear_locked()) return;
    if (!beta_game_due()) {
        if (!beta_game_active()) service_screen_overlay();
        return;
    }
    if (!beta_game_holding()) {
        BETA_GAME_TRACE_WORD = (BETA_GAME_TRACE_WORD &
            ~(BETA_GAME_TRACE_RETRY_FLAG | BETA_GAME_TRACE_CLOSED_FLAG | 0xFFu)) | BETA_GAME_TRACE_FRAME;
        const bool progressed = beta_game_frame();
        if (progressed) beta_game_trace_stage(BETA_GAME_TRACE_FRAME_RETURNED);
        if (progressed && beta_game_due()) post_overlay_job(OVERLAY_JOB);
        return;
    }
    if (beta_lcd_frame_active()) {
        (void)beta_lcd_frame_poll();
        if (beta_lcd_frame_active()) return;
    }
    if (!beta_game_start_allowed()) return;
    BetaNorResult result = beta_game_verify_installed_step();
    if (result == BETA_NOR_OK) result = beta_game_launch();
    if (result == BETA_NOR_OK) post_overlay_job(OVERLAY_JOB);
    else if (result != BETA_NOR_BUSY) finish_game();
}

void beta_version_restore(void)
{
    if (beta_nor_clear_locked()) return;
    if (calculator.phase != CALC_CLOSED || beta_game_busy() || OVERLAY_PENDING != OVERLAY_NONE ||
        LCD_HOLD_TICKS != 0 || RESET_ARMED != 0) {
        return;
    }
    const NoticeRestore result = restore_main_screen(true);
    // An intermediate theme operation can finish before the game frame
    // has been replaced. Keep the restore job alive until that flag clears.
    if (result == NOTICE_RESTORE_MORE ||
        (result == NOTICE_RESTORED && (OVERLAY_DIRTY & OVERLAY_GAME_FRAME) != 0)) {
        post_overlay_job(RESTORE_JOB);
    } else if (result == NOTICE_RESTORE_RETRY) {
        LCD_HOLD_TICKS = 1;
    } else if (beta_theme_ready() && theme.loaded && !theme.rejected) {
        theme_arm_timer();
    }
}

void beta_rtc_write_and_refresh(void)
{
    STOCK_CALL(0x7D40u, StockAction)();
    if (beta_theme_ready() && theme.loaded && !theme.rejected && !movie_mode())
        theme.clock_due = true;
}
