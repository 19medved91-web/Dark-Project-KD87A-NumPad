#include "rgb_engine.h"
#include "rgb_control.h"
#include "fn_matrix_map.h"
#include "fn_state.h"
#include "fn_bindings.h"
#include "kd_board.h"
#include "windows_lighting.h"

enum {
    INDICATOR_CAPS = 1u,
    INDICATOR_INSERT = 2u,
    INDICATOR_WIN = 4u,
    INDICATOR_SCROLL = 8u,
    INDICATOR_FN = 16u,
    RGB_INDICATOR_MASK = INDICATOR_CAPS | INDICATOR_INSERT | INDICATOR_WIN | INDICATOR_FN,
    RGB_HARDWARE_BLANK = 32u,
    GPIO1_BASE = 0x40046000u,
    GPIO3_BASE = 0x4004A000u,
    GPIO_SET = 0x24u,
    GPIO_CLEAR = 0x28u,
    GPIO_CAPS = 1u << 0,
    GPIO_SCROLL = 1u << 18,
    GPIO_WIN = 1u << 15,
};

#define STOCK_BYTE(address) (*(volatile const uint8_t *)(uintptr_t)(address))
#define GPIO_WORD(address) (*(volatile uint32_t *)(uintptr_t)(address))
#define RGB_DEVICE ((md_device *)(uintptr_t)BETA_RGB_DEVICE_ADDRESS)
#define RGB_FRAME ((md_frame *)(uintptr_t)BETA_RGB_FRAME_ADDRESS)
#define RGB_STATIC_PROFILES (*(uint8_t *)(uintptr_t)BETA_RGB_STATIC_PROFILES_ADDRESS)
#define RGB_INSERT_MODE (*(uint8_t *)(uintptr_t)BETA_RGB_INSERT_MODE_ADDRESS)
#define RGB_RENDERED_INDICATORS (*(uint8_t *)(uintptr_t)BETA_RGB_RENDERED_INDICATORS_ADDRESS)

_Static_assert(BETA_RGB_DEVICE_ADDRESS % _Alignof(md_device) == 0 &&
               BETA_RGB_DEVICE_ADDRESS + sizeof(md_device) <= BETA_RGB_DEVICE_END,
               "MEDVED engine is misaligned or exceeds its SRAM range");
_Static_assert(BETA_RGB_DEVICE_ADDRESS + offsetof(md_device, staging) +
               offsetof(md_staging, bytes) == BETA_RGB_STAGING_ADDRESS,
               "MEDVED RGB staging no longer starts at the audited address");
_Static_assert(BETA_RGB_FRAME_ADDRESS + sizeof(md_frame) <= BETA_RGB_STATIC_PROFILES_ADDRESS &&
               BETA_RGB_RENDERED_INDICATORS_ADDRESS < BETA_RGB_PWM_ADDRESS,
               "MEDVED frame exceeds the reserved workspace");
_Static_assert(sizeof(md_color) == 3, "Stock adapter receives RGB8 triplets");
_Static_assert(MD_PROFILES == BETA_RGB_PROFILES && MD_RGB_POINTS == BETA_RGB_SLOTS &&
               MD_OBJECT_MAX == BETA_RGB_OBJECT_BYTES, "Control Center RGB schema changed");
_Static_assert(MD_RGB_BRIGHTNESS_MAX == 5, "MEDVED requires six brightness levels");

bool beta_rgb_init(uint32_t now_ms)
{
    RGB_STATIC_PROFILES = 0;
    RGB_INSERT_MODE = 0;
    RGB_RENDERED_INDICATORS = 0;
    // MVE2 session ownership remains with the stock transport adapter.
    return md_device_init(RGB_DEVICE, MD_KD, BETA_RGB_SLOTS, 1, now_ms) == MD_OK &&
           md_device_set_geometry(RGB_DEVICE, &kd_board_geometry) == MD_OK;
}

void beta_rgb_clear(void)
{
    md_device_clear_rgb(RGB_DEVICE);
    RGB_STATIC_PROFILES = 0;
    RGB_INSERT_MODE = 0;
}

bool beta_rgb_keep_awake(void)
{
    return STOCK_BYTE(0x2000017Fu) == 0 &&
           (beta_windows_active() || (beta_rgb_master_brightness() != 0 && md_device_lit(RGB_DEVICE)));
}

uint8_t beta_rgb_indicator_flags(void)
{
    const unsigned profile = STOCK_BYTE(0x2000004Du);
    const unsigned win_lock = STOCK_BYTE(0x20000050u);
    const unsigned host_leds = STOCK_BYTE(0x200012D8u);
    return ((host_leds & 2u) ? INDICATOR_CAPS : 0u) |
           ((host_leds & 4u) ? INDICATOR_SCROLL : 0u) |
           (RGB_INSERT_MODE ? INDICATOR_INSERT : 0u) |
           (STOCK_BYTE(FN_LOCK_ADDRESS) != 0 ? INDICATOR_FN : 0u) |
           (profile < 4 && (win_lock & (1u << profile)) ? INDICATOR_WIN : 0u);
}

static void update_gpio_indicators(uint8_t flags)
{
    const uint32_t port1 = ((flags & INDICATOR_CAPS) ? GPIO_CAPS : 0u) |
                           ((flags & INDICATOR_SCROLL) ? GPIO_SCROLL : 0u);
    const uint32_t port3 = (flags & INDICATOR_WIN) ? GPIO_WIN : 0u;
    // Native sleep can clear the outputs. Use the pins as the current state.
    const uint32_t changed1 = (GPIO_WORD(GPIO1_BASE) ^ port1) & (GPIO_CAPS | GPIO_SCROLL);
    const uint32_t changed3 = (GPIO_WORD(GPIO3_BASE) ^ port3) & GPIO_WIN;
    const uint32_t set1 = changed1 & port1;
    const uint32_t clear1 = changed1 & ~port1;
    if (set1 != 0) GPIO_WORD(GPIO1_BASE + GPIO_SET) = set1;
    if (clear1 != 0) GPIO_WORD(GPIO1_BASE + GPIO_CLEAR) = clear1;
    if (changed3 != 0) GPIO_WORD(GPIO3_BASE + (port3 != 0 ? GPIO_SET : GPIO_CLEAR)) = GPIO_WIN;
}

static uint8_t opposite_component(unsigned value, unsigned low, unsigned high,
                                  unsigned target_low)
{
    // The extrema map directly. Only a channel strictly between them divides.
    if (value == low) return (uint8_t)high;
    if (value == high) return (uint8_t)target_low;
    return (uint8_t)(target_low + (high - value) * (high - target_low) / (high - low));
}

static md_color indicator_color(md_color color)
{
    unsigned high = color.r > color.g ? color.r : color.g;
    unsigned low = color.r < color.g ? color.r : color.g;
    if (color.b > high) high = color.b;
    if (color.b < low) low = color.b;
    if (high == low) {
        return (md_color){(uint8_t)high, (uint8_t)(high / 2u), 0};
    }
    const unsigned target_low = low > high / 4u ? high / 4u : low;
    return (md_color){opposite_component(color.r, low, high, target_low),
                      opposite_component(color.g, low, high, target_low),
                      opposite_component(color.b, low, high, target_low)};
}

static uint8_t publication_flags(uint8_t flags)
{
    // Native foreground input already debounces the board switch into17F.
    // Keep this private redraw bit out of the public host indicator flags.
    return (flags & RGB_INDICATOR_MASK) |
           (STOCK_BYTE(0x2000017Fu) != 0 ? RGB_HARDWARE_BLANK : 0u);
}

static bool publish_with_indicators(uint8_t flags, uint32_t generation, uint8_t skip_indicators,
                                    bool windows)
{
    const uint8_t published_flags = publication_flags(flags);
    const uint8_t overlay_flags = flags & (uint8_t)~skip_indicators;
    md_color *colors = RGB_FRAME->colors;
    if ((overlay_flags & INDICATOR_CAPS) != 0) {
        const unsigned slot = kd_board_input_rgb[RGB_CAPS_SLOT];
        colors[slot] = indicator_color(colors[slot]);
    }
    if ((overlay_flags & INDICATOR_INSERT) != 0) {
        const unsigned slot = kd_board_input_rgb[RGB_INSERT_SLOT];
        colors[slot] = indicator_color(colors[slot]);
    }
    if ((overlay_flags & INDICATOR_WIN) != 0) {
        const unsigned slot = kd_board_input_rgb[RGB_WIN_SLOT];
        colors[slot] = indicator_color(colors[slot]);
    }
    if ((overlay_flags & INDICATOR_FN) != 0) {
        const unsigned slot = kd_board_input_rgb[FN_ESC_SLOT];
        colors[slot] = indicator_color(colors[slot]);
    }
    beta_windows_frame_overlay(RGB_INDICATOR_MASK);
    if (!beta_rgb_publish_guarded((const uint8_t (*)[3])(const void *)RGB_FRAME->colors,
                                  generation, windows)) return false;
    beta_windows_frame_published(generation, windows);
    RGB_RENDERED_INDICATORS = published_flags;
    return true;
}

bool beta_rgb_publish_windows(const uint8_t colors[BETA_RGB_SLOTS][3], uint32_t generation,
                               uint8_t skip_indicators)
{
    if ((const void *)colors != (const void *)RGB_FRAME->colors) {
        for (unsigned i = 0; i < BETA_RGB_SLOTS; ++i) {
            RGB_FRAME->colors[i] = (md_color){colors[i][0], colors[i][1], colors[i][2]};
        }
    }
    const uint8_t flags = beta_rgb_indicator_flags();
    update_gpio_indicators(flags);
    return publish_with_indicators(flags, generation, skip_indicators, true);
}

static void render_with_indicators(uint8_t flags)
{
    const uint32_t generation = *beta_windows_render_generation();
    if (beta_windows_active()) return;
    (void)beta_windows_frame_begin(false, 0);
    md_device_render(RGB_DEVICE, RGB_FRAME);
    (void)publish_with_indicators(flags, generation, 0, false);
}

void beta_rgb_render(void)
{
    if (beta_windows_render(true)) return;
    render_with_indicators(beta_rgb_indicator_flags());
}

void beta_rgb_capture_autonomous(void)
{
    // Event-only recovery after USB reset interrupted a Windows scratch fill.
    // Leave indicators unprocessed; the host renderer applies them once.
    (void)beta_windows_frame_begin(false, 0);
    md_device_render(RGB_DEVICE, RGB_FRAME);
}

void beta_rgb_insert_press(void)
{
    RGB_INSERT_MODE ^= 1u;
}

void beta_rgb_tick(uint32_t now_ms, bool redraw)
{
    const uint8_t flags = beta_rgb_indicator_flags();
    const bool indicators_changed = publication_flags(flags) != RGB_RENDERED_INDICATORS;
    beta_fn_observe_indicators();
    update_gpio_indicators(flags);
    if (beta_windows_render(redraw || indicators_changed)) {
        // Freeze MEDVED phase while Windows owns the lamps, avoiding catch-up work.
        RGB_DEVICE->last_tick = now_ms;
        return;
    }
    md_device_tick(RGB_DEVICE, now_ms);
    if (redraw || (md_device_lit(RGB_DEVICE) &&
        ((RGB_STATIC_PROFILES & (1u << RGB_DEVICE->selected)) == 0 ||
         indicators_changed)) || beta_windows_medved_redraw()) {
        render_with_indicators(flags);
    }
}

void beta_rgb_flush_time(uint32_t now_ms)
{
    if (beta_windows_active()) RGB_DEVICE->last_tick = now_ms;
    else md_device_tick(RGB_DEVICE, now_ms);
}

void beta_rgb_key(unsigned matrix_position, bool down)
{
    if (!down || matrix_position >= sizeof(fn_matrix_map)) {
        return;
    }
    // Windows owns reactive output. Dormant MEDVED hit ages are frozen,
    // so recording new hits here would replay them after Windows releases.
    if (beta_windows_active()) {
        return;
    }
    const unsigned dense = fn_matrix_map[matrix_position];
    if (dense < MD_KEYS) {
        md_device_key(RGB_DEVICE, kd_board_input_rgb[dense], true);
    }
}

unsigned beta_rgb_check(unsigned profile, const uint8_t *object, unsigned length,
                        uint32_t expected_revision)
{
    return profile < BETA_RGB_PROFILES ?
        md_device_apply_check(RGB_DEVICE, (uint8_t)profile, object, length, expected_revision) : MD_RANGE;
}

static void refresh_static_profile(unsigned profile)
{
    const md_key_config *keys = RGB_DEVICE->profiles[profile].keys;
    bool stable = true;
    for (unsigned i = 0; i < BETA_RGB_SLOTS; ++i) {
        if ((keys[i].options & 1u) != 0 &&
            ((keys[i].effect != 0 && keys[i].brightness != 0) ||
             ((keys[i].options & 8u) != 0 && keys[i].overlay_brightness != 0))) {
            stable = false;
            break;
        }
    }
    const uint8_t bit = (uint8_t)(1u << profile);
    RGB_STATIC_PROFILES = stable ? RGB_STATIC_PROFILES | bit : RGB_STATIC_PROFILES & (uint8_t)~bit;
}

unsigned beta_rgb_apply(unsigned profile, const uint8_t *object, unsigned length,
                        uint32_t expected_revision, bool select, bool enabled)
{
    if (profile >= BETA_RGB_PROFILES) {
        return MD_RANGE;
    }
    const unsigned result = md_device_apply_settings(RGB_DEVICE, (uint8_t)profile, object, length,
                                                      expected_revision, select, enabled);
    if (result == MD_OK) refresh_static_profile(profile);
    return result;
}

bool beta_rgb_restore(unsigned profile, const uint8_t *object, uint32_t revision)
{
    if (revision == 0 || profile >= BETA_RGB_PROFILES || beta_rgb_revision(profile) != 0 ||
        beta_rgb_apply(profile, object, BETA_RGB_OBJECT_BYTES, 0, false, false) != MD_OK) {
        return false;
    }
    RGB_DEVICE->profiles[profile].revision = revision;
    return true;
}

bool beta_rgb_restore_policy(unsigned profile, bool enabled)
{
    if (profile >= BETA_RGB_PROFILES || (RGB_DEVICE->loaded & (1u << profile)) == 0 ||
        RGB_DEVICE->suspended || RGB_DEVICE->exhausted || RGB_DEVICE->render_generation > UINT32_MAX - 2u) {
        return false;
    }
    if (RGB_DEVICE->permitted && RGB_DEVICE->selected == profile && RGB_DEVICE->wanted == enabled) return true;
    RGB_DEVICE->permitted = true;
    return beta_rgb_select(profile) == MD_OK && beta_rgb_light(enabled) == MD_OK;
}

uint32_t beta_rgb_revision(unsigned profile)
{
    return profile < BETA_RGB_PROFILES ? RGB_DEVICE->profiles[profile].revision : 0;
}

unsigned beta_rgb_read(unsigned profile, unsigned offset, uint8_t *out, unsigned capacity)
{
    if (profile >= BETA_RGB_PROFILES || (RGB_DEVICE->loaded & (1u << profile)) == 0 ||
        offset >= BETA_RGB_OBJECT_BYTES || out == NULL) {
        return 0;
    }
    const md_profile *source = &RGB_DEVICE->profiles[profile];
    unsigned remaining = BETA_RGB_OBJECT_BYTES - offset;
    if (remaining > capacity) {
        remaining = capacity;
    }
    const unsigned count = remaining;
    while (remaining != 0) {
        uint8_t piece[MD_CONFIG_BYTES];
        unsigned start, size;
        if (offset < 8) {
            piece[0] = MD_RGB_SCHEMA;
            piece[1] = BETA_RGB_SLOTS;
            piece[2] = source->speed;
            piece[3] = source->brightness;
            md_put32(piece + 4, source->seed);
            start = offset;
            size = 8;
        } else {
            const unsigned position = offset - 8;
            md_config_pack(&source->keys[position / MD_CONFIG_BYTES], piece);
            start = position % MD_CONFIG_BYTES;
            size = MD_CONFIG_BYTES;
        }
        unsigned amount = size - start;
        if (amount > remaining) {
            amount = remaining;
        }
        for (unsigned i = 0; i < amount; ++i) {
            out[i] = piece[start + i];
        }
        remaining -= amount;
        offset += amount;
        out += amount;
    }
    return count;
}

uint8_t *beta_rgb_staging(void)
{
    return RGB_DEVICE->staging.bytes;
}

unsigned beta_rgb_select(unsigned profile)
{
    return profile < BETA_RGB_PROFILES ? md_device_select(RGB_DEVICE, (uint8_t)profile) : MD_RANGE;
}

unsigned beta_rgb_selected(void)
{
    return RGB_DEVICE->selected;
}

bool beta_rgb_enabled(void)
{
    return RGB_DEVICE->wanted;
}

unsigned beta_rgb_light(bool enabled)
{
    return md_device_light(RGB_DEVICE, enabled);
}

