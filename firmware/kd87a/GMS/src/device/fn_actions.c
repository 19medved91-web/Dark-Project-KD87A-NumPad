#include "fn_bindings.h"
#include "rgb_control.h"
#include "lcd_theme.h"
#include "key_remap.h"
#include "sram_layout.h"

void beta_theme_mute_toggle(void);

#define STOCK_BYTE(address) (*(volatile uint8_t *)(uintptr_t)(address))
#define STOCK_CALL(address) ((void (*)(void))(uintptr_t)((address) | 1u))

enum {
    FN_LIGHT_TOGGLE = 4,
    FN_MUTE = 7,
    FN_VOLUME_DOWN = 8,
    FN_VOLUME_UP = 9,
    FN_PLAY_PAUSE = 10,
    FN_PRINT_SCREEN = 11,
    FN_SCROLL_LOCK = 12,
    FN_PAUSE_KEY = 13,
    FN_BRIGHTER = 15,
    FN_DIMMER = 16,
    FN_SPEED_UP = 17,
    FN_SPEED_DOWN = 21,
    FN_PREVIOUS_TRACK = 22,
    FN_NEXT_TRACK = 23,
    FN_STOP = 24,
    STOCK_GUI_BITS = (1u << 3) | (1u << 7),
};

#define STOCK_KEY_CODE STOCK_BYTE(0x20000045u)
#define STOCK_KEY_DOWN STOCK_BYTE(0x20000048u)
#define STOCK_WIN_LOCK STOCK_BYTE(0x20000050u)
#define STOCK_INPUT_PROFILE STOCK_BYTE(0x2000004Du)
#define STOCK_OS_SWAP STOCK_BYTE(0x2000004Cu)
#define STOCK_FN_LATCH STOCK_BYTE(0x20000049u)
#define STOCK_WHEEL_TIMER STOCK_BYTE(0x20000061u)
#define STOCK_KEY_DIRTY STOCK_BYTE(0x20000062u)
#define STOCK_CONSUMER_LOW STOCK_BYTE(0x2000007Fu)
#define STOCK_CONSUMER_HIGH STOCK_BYTE(0x20000080u)
#define STOCK_HID_MODIFIERS STOCK_BYTE(0x200000A9u)
#define HELD_MEDIA STOCK_BYTE(0x200027D1u)

// The stock consumer handler translates make/break using its usage table.
// Preserve the priority of the original four held commands.
static const struct {
    uint8_t command, key;
} media_bindings[] = {
    {FN_MUTE, 0xB5},
    {FN_VOLUME_DOWN, 0xBA},
    {FN_VOLUME_UP, 0xB9},
    {FN_PLAY_PAUSE, 0xB3},
    {FN_PREVIOUS_TRACK, 0xB1}, // Consumer 0xB6
    {FN_NEXT_TRACK, 0xB0},     // Consumer 0xB5
    {FN_STOP, 0xB2},           // Consumer 0xB7
};
enum { MEDIA_COUNT = sizeof(media_bindings) / sizeof(media_bindings[0]) };
_Static_assert(MEDIA_COUNT <= 8, "Held media commands must fit the existing byte");

static bool captured_command_held(unsigned command)
{
    const volatile uint8_t *const held =
        (const volatile uint8_t *)(uintptr_t)BETA_HELD_FN_ROUTES_ADDRESS;
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot)
        if (held[slot] == command) return true;
    return false;
}

bool beta_fn_keyboard_held(unsigned usage)
{
    return usage >= 0x46u && usage <= 0x48u &&
           captured_command_held(usage - 0x46u + FN_PRINT_SCREEN);
}

static void send_key(uint8_t usage, bool down)
{
    // A Fn break must not clear a still-held ordinary/remapped usage.
    // HELD_FN_ROUTES was already cleared by the raw release dispatcher.
    if (!down && (beta_keymap_ordinary_held(usage) || beta_fn_keyboard_held(usage))) return;
    const uint8_t physical_usage = STOCK_KEY_CODE;
    const uint8_t physical_down = STOCK_KEY_DOWN;
    STOCK_KEY_CODE = usage;
    STOCK_KEY_DOWN = down;
    STOCK_CALL(0x2618u)();
    STOCK_KEY_CODE = physical_usage;
    STOCK_KEY_DOWN = physical_down;
}

static unsigned active_consumer(void)
{
    return (unsigned)STOCK_CONSUMER_LOW | (unsigned)STOCK_CONSUMER_HIGH << 8;
}

static unsigned consumer_usage(uint8_t key)
{
    const uint16_t *stock_consumer_table = (const uint16_t *)(uintptr_t)0x13504u;
    return stock_consumer_table[key - 0xB0u];
}

static bool restore_held_media(void)
{
    for (unsigned i = 0; i < MEDIA_COUNT; ++i) {
        if ((HELD_MEDIA & (1u << i)) != 0) {
            send_key(media_bindings[i].key, true);
            return true;
        }
    }
    return false;
}

void beta_fn_wheel_timeout(void)
{
    const unsigned usage = active_consumer();
    // The native rotation timer has expired. Only its volume report may
    // be replaced. An unrelated consumer command still owns its break.
    if (usage == 0xE9u || usage == 0xEAu) {
        if (!restore_held_media()) send_key(usage == 0xE9u ? 0xB9u : 0xBAu, false);
    }
}

static void send_media(unsigned index, bool down)
{
    const uint8_t bit = (uint8_t)(1u << index);
    const uint8_t key = media_bindings[index].key;
    if (down) {
        STOCK_WHEEL_TIMER = 0;
        HELD_MEDIA |= bit;
        send_key(key, true);
        if (index == 0) beta_theme_mute_toggle();
        else if (index <= 2) beta_theme_event(10u + index);
        return;
    }
    if ((HELD_MEDIA & bit) == 0) {
        return;
    }
    // An async Fn-object replacement may move this command to another slot
    // while the previous slot's captured route is still held.
    if (captured_command_held(media_bindings[index].command)) return;
    HELD_MEDIA &= (uint8_t)~bit;
    // The stock report carries one consumer usage. A release only owns the
    // current usage if it has not since been replaced by another key or wheel.
    if (STOCK_WHEEL_TIMER != 0 || active_consumer() != consumer_usage(key)) {
        return;
    }
    if (!restore_held_media()) send_key(key, false);
}

static void toggle_win_lock(void)
{
    const unsigned profile = STOCK_INPUT_PROFILE;
    if (profile >= 4) {
        return;
    }
    const uint8_t mask = (uint8_t)(1u << profile);
    STOCK_WIN_LOCK ^= mask;
    if ((STOCK_WIN_LOCK & mask) != 0 && (STOCK_HID_MODIFIERS & STOCK_GUI_BITS) != 0) {
        STOCK_HID_MODIFIERS &= (uint8_t)~STOCK_GUI_BITS;
        STOCK_KEY_DIRTY = 1;
    }
}

unsigned beta_fn_system_os(void)
{
    const unsigned profile = STOCK_INPUT_PROFILE;
    // Match the retained native Alt/GUI swap at 0x3B48, including its legacy
    // layout values. Physical Windows and macOS use canonical 0/0 and 1/1.
    return STOCK_OS_SWAP != 0 || profile == 1u || profile == 2u;
}

bool beta_fn_system_set(unsigned field, bool enabled)
{
    // The transport holds PRIMASK across this check and publication. No held
    // ordinary usage may acquire a different Alt/GUI mapping before its break.
    if (field == 1u) {
        if (STOCK_OS_SWAP == (unsigned)enabled && STOCK_INPUT_PROFILE == (unsigned)enabled)
            return true;
        if (!beta_keymap_idle() || STOCK_HID_MODIFIERS != 0) return false;
        STOCK_OS_SWAP = enabled;
        STOCK_INPUT_PROFILE = enabled;
        STOCK_WIN_LOCK = 0;
        if (enabled) STOCK_FN_LATCH = 0;
        // Keep native switch candidate/accepted/count bytes 0x56..0x58 intact:
        // the next accepted physical OS edge remains authoritative.
        return true;
    }
    if (field != 2u || STOCK_INPUT_PROFILE >= 4u) return false;
    const uint8_t mask = (uint8_t)(1u << STOCK_INPUT_PROFILE);
    if (((STOCK_WIN_LOCK & mask) != 0) != enabled)
        (void)beta_fn_action(FN_WIN_LOCK, true);
    return true;
}

void beta_fn_actions_factory_reset(void)
{
    const unsigned held = HELD_MEDIA;
    HELD_MEDIA = 0;
    if (STOCK_WHEEL_TIMER != 0) return;
    for (unsigned i = 0; i < MEDIA_COUNT; ++i) {
        const uint8_t key = media_bindings[i].key;
        if ((held & (1u << i)) != 0 && active_consumer() == consumer_usage(key)) {
            send_key(key, false);
            break;
        }
    }
}

bool beta_fn_action(unsigned command, bool down)
{
    for (unsigned i = 0; i < MEDIA_COUNT; ++i) {
        if (media_bindings[i].command == command) {
            send_media(i, down);
            return true;
        }
    }
    if (command >= FN_PRINT_SCREEN && command <= FN_PAUSE_KEY) {
        send_key((uint8_t)(command - FN_PRINT_SCREEN + 0x46u), down);
        return true;
    }
    if (command == FN_WIN_LOCK) {
        if (down) {
            toggle_win_lock();
        }
        return true;
    }

    switch (command) {
    case 1:
    case 2:
    case 3:
    case FN_LIGHT_TOGGLE:
    case FN_BRIGHTER:
    case FN_DIMMER:
    case FN_SPEED_UP:
    case FN_SPEED_DOWN:
        if (down) {
            (void)beta_rgb_fn(command);
        }
        return true;
    default:
        return false;
    }
}
