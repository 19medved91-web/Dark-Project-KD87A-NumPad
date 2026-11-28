#include "key_remap.h"
#include "fn_matrix_map.h"
#include "external_layout.h"
#include "sram_layout.h"
#include "rgb_engine.h"

typedef struct {
    uint8_t map[FN_SLOTS], physical[12], ordinary[12];
    uint32_t revision;
    const uint8_t *pending;
    uint32_t pending_revision;
    uint8_t phase;
} KeyMap;

#define keys (*(KeyMap *)(uintptr_t)BETA_KEYMAP_STATE_ADDRESS)
#define EVENT_USAGE (*(volatile uint8_t *)(uintptr_t)0x20000045u)
#define EVENT_POSITION (*(volatile uint8_t *)(uintptr_t)0x20000044u)
#define EVENT_DOWN (*(volatile uint8_t *)(uintptr_t)0x20000048u)

_Static_assert(FN_SLOTS == 88 && BETA_KEY_OBJECT_BYTES == 8 + FN_SLOTS,
               "Normal key addressing must preserve the existing dense map");
_Static_assert(sizeof(KeyMap) == 128 && BETA_KEYMAP_STATE_ADDRESS + sizeof(KeyMap) <= BETA_KEYMAP_STATE_END,
               "Normal key state exceeds the audited SRAM reservation");

static const uint8_t object_header[8] = {1, 0, FN_SLOTS, 0, 2, 0, 0x44, 0x4B};

static uint32_t lock(void)
{
    uint32_t state;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(state) :: "memory");
    return state;
}
static void unlock(uint32_t state) { __asm volatile("msr primask, %0" :: "r"(state) : "memory"); }

static unsigned slot_at(unsigned position)
{
    return position < sizeof(fn_matrix_map) ? fn_matrix_map[position] : FN_SLOTS;
}
static bool fixed(unsigned slot)
{
    // The three raw stock positions have no key in the existing KD UI.
    return slot == FN_PHYSICAL_SLOT || slot == 6u || slot == 10u || slot == 69u;
}
static bool target_valid(unsigned value)
{
    return (value >= 4u && value <= 0x65u) || (value >= 0xE0u && value <= 0xE7u);
}
static bool idle_locked(void)
{
    for (unsigned i = 0; i < sizeof(keys.physical); ++i)
        if (keys.physical[i] != 0 || keys.ordinary[i] != 0) return false;
    return true;
}
bool beta_keymap_idle(void)
{
    const uint32_t state = lock();
    const bool idle = idle_locked();
    unlock(state);
    return idle && beta_fn_routes_idle();
}
static inline __attribute__((always_inline)) bool ordinary_owner(unsigned usage, unsigned exclude)
{
    _Static_assert(FN_SLOTS % 8 == 0, "Ownership scan requires whole groups");
    for (unsigned first = 0; first < FN_SLOTS; first += 8) {
        unsigned held = keys.ordinary[first / 8];
        for (unsigned slot = first; held; ++slot, held >>= 1) {
            if ((held & 1u) && slot != exclude && keys.map[slot] == usage) return true;
        }
    }
    return false;
}
bool beta_keymap_ordinary_held(unsigned usage)
{
    return usage >= 0x46u && usage <= 0x48u && ordinary_owner(usage, FN_SLOTS);
}
void beta_keymap_physical(unsigned position, bool down)
{
    const unsigned slot = slot_at(position);
    if (slot >= FN_SLOTS) return;
    const unsigned index = slot / 8u, bit = 1u << (slot & 7u);
    if (down) keys.physical[index] |= (uint8_t)bit;
    else keys.physical[index] &= (uint8_t)~bit;
}

void beta_keymap_release_ordinary(void)
{
    for (unsigned i = 0; i < sizeof(keys.ordinary); ++i) keys.ordinary[i] = 0;
}
bool beta_keymap_valid(const uint8_t object[BETA_KEY_OBJECT_BYTES])
{
    if (object == 0) return false;
    for (unsigned i = 0; i < sizeof(object_header); ++i)
        if (object[i] != object_header[i]) return false;
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot) {
        const unsigned value = object[8 + slot];
        if (fixed(slot) ? value != beta_key_default_map[slot] : !target_valid(value)) return false;
    }
    return true;
}
void beta_keymap_read(unsigned offset, uint8_t *out, unsigned count)
{
    for (unsigned i = 0; i < count; ++i) {
        const unsigned at = offset + i;
        out[i] = at < 8u ? object_header[at] : at < BETA_KEY_OBJECT_BYTES ? keys.map[at - 8u] : 0;
    }
}
uint32_t beta_keymap_revision(void) { return keys.revision; }

void beta_keymap_init(void)
{
    keys = (KeyMap){0};
    keys.revision = 1;
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot) keys.map[slot] = beta_key_default_map[slot];
    uint32_t revision, address;
    uint8_t object[BETA_KEY_OBJECT_BYTES];
    if (beta_external_settings_ready() &&
        beta_settings_journal_latest(beta_external_journal(), BETA_SETTINGS_KEYMAP, &revision, &address) &&
        beta_external_boot_read(address, object, sizeof(object)) && beta_keymap_valid(object)) {
        for (unsigned slot = 0; slot < FN_SLOTS; ++slot) keys.map[slot] = object[8 + slot];
        keys.revision = revision;
    }
}

unsigned beta_keymap_route(void)
{
    const unsigned slot = slot_at(EVENT_POSITION);
    if (slot >= FN_SLOTS || slot == FN_PHYSICAL_SLOT) return BETA_KEY_NATIVE;
    const unsigned byte = slot / 8u, bit = 1u << (slot & 7u);
    const bool down = EVENT_DOWN != 0;
    const unsigned target = keys.map[slot];
    if (down) {
        if ((keys.ordinary[byte] & bit) != 0) return BETA_KEY_CONSUMED;
        keys.ordinary[byte] |= (uint8_t)bit;
    } else {
        // An intercepted Fn make must never synthesize an ordinary break.
        if ((keys.ordinary[byte] & bit) == 0) return BETA_KEY_CONSUMED;
        keys.ordinary[byte] &= (uint8_t)~bit;
    }
    // Native reports are bit sets, not per-physical-key reference counters.
    // Duplicate assignments keep their HID usage held until the last break.
    if (ordinary_owner(target, slot)) return BETA_KEY_CONSUMED;
    // Native usage must survive the last ordinary owner's earlier break.
    if (!down && beta_fn_keyboard_held(target)) return BETA_KEY_CONSUMED;
    if (down && target == 0x49u) beta_rgb_insert_press();
    const bool changed = target != EVENT_USAGE;
    EVENT_USAGE = (uint8_t)target;
    return changed ? BETA_KEY_MAPPED : BETA_KEY_NATIVE;
}

static bool same(const uint8_t *object)
{
    for (unsigned i = 0; i < FN_SLOTS; ++i) if (keys.map[i] != object[8 + i]) return false;
    return true;
}
beta_fn_storage_result beta_keymap_submit(const uint8_t object[BETA_KEY_OBJECT_BYTES], uint32_t revision)
{
    if (keys.phase != 0 || !beta_keymap_valid(object) || !beta_keymap_idle()) return BETA_FN_STORAGE_IO;
    if (same(object)) return BETA_FN_STORAGE_OK;
    if (keys.revision == UINT32_MAX || revision != keys.revision + 1u ||
        !beta_external_settings_ready() ||
        beta_settings_journal_submit(beta_external_journal(), BETA_SETTINGS_KEYMAP, revision, object) != BETA_SETTINGS_PENDING)
        return BETA_FN_STORAGE_IO;
    keys.pending = object;
    keys.pending_revision = revision;
    keys.phase = 1;
    return BETA_FN_STORAGE_PENDING;
}
beta_fn_storage_result beta_keymap_step(void)
{
    if (keys.phase == 0 || keys.pending == 0) return BETA_FN_STORAGE_IO;
    if (keys.phase == 1) {
        const BetaSettingsJournalResult result = beta_settings_journal_step(beta_external_journal());
        if (result == BETA_SETTINGS_PENDING || result == BETA_SETTINGS_BUSY) return BETA_FN_STORAGE_PENDING;
        if (result != BETA_SETTINGS_OK) {
            keys.pending = 0; keys.phase = 0;
            return BETA_FN_STORAGE_IO;
        }
        keys.phase = 2;
    }
    // Input may have resumed during the asynchronous NOR save. Publish only
    // between complete physical keystrokes, with one bounded atomic copy.
    if (!beta_fn_routes_idle()) return BETA_FN_STORAGE_PENDING;
    const uint32_t state = lock();
    if (!idle_locked()) { unlock(state); return BETA_FN_STORAGE_PENDING; }
    for (unsigned i = 0; i < FN_SLOTS; ++i) keys.map[i] = keys.pending[8 + i];
    keys.revision = keys.pending_revision;
    keys.pending = 0; keys.phase = 0;
    unlock(state);
    return BETA_FN_STORAGE_OK;
}
beta_fn_storage_result beta_keymap_reset_step(uint8_t object[BETA_KEY_OBJECT_BYTES])
{
    if (keys.phase != 0) return beta_keymap_step();
    if (!beta_keymap_idle()) return BETA_FN_STORAGE_PENDING;
    for (unsigned i = 0; i < 8u; ++i) object[i] = object_header[i];
    for (unsigned i = 0; i < FN_SLOTS; ++i) object[8 + i] = beta_key_default_map[i];
    return beta_keymap_submit(object, keys.revision == UINT32_MAX ? 0 : keys.revision + 1u);
}
