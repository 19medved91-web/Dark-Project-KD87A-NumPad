#include "windows_lighting.h"
#include "medved_lamp_array.h"
#include "kd_lamp_data.h"
#include "rgb_engine.h"
#include "rgb_control.h"
#include "fn_matrix_map.h"
#include "kd_board.h"
#include "sram_layout.h"
#include "kd_runtime_support.h"

typedef struct {
    uint64_t epoch;
    volatile uint32_t revision, policy_revision, generation, rendered_generation;
    md_lamp_read read;
    volatile bool ready, enabled, requested, read_pending, policy_dirty;
    volatile uint8_t current_capture_mask, pending_capture_mask;
    volatile bool capture_pending;
    uint8_t raw_overlay_mask;
    volatile bool raw_windows;
    volatile bool raw_invalid;
    bool published_windows;
    uint8_t current_written[(BETA_RGB_SLOTS + 7u) / 8u];
    uint8_t pending_written[(BETA_RGB_SLOTS + 7u) / 8u];
    uint8_t retries;
} WindowsState;

#define state (*(WindowsState *)(uintptr_t)BETA_WINDOWS_STATE_ADDRESS)
#define lamps (*(md_lamp_array *)(uintptr_t)BETA_WINDOWS_LAMPS_ADDRESS)
#define frame (*(md_frame *)(uintptr_t)BETA_RGB_FRAME_ADDRESS)
#define STOCK_WORD(address) (*(volatile const uint32_t *)(uintptr_t)(address))

enum { CAPTURED_CAPS = 1u, CAPTURED_INSERT = 2u, CAPTURED_WIN = 4u, CAPTURED_FN = 16u,
       CAPTURED_INDICATORS = CAPTURED_CAPS | CAPTURED_INSERT | CAPTURED_WIN | CAPTURED_FN };

_Static_assert(BETA_WINDOWS_LAMPS_ADDRESS % _Alignof(md_lamp_array) == 0 &&
               BETA_WINDOWS_LAMPS_ADDRESS + sizeof(md_lamp_array) <= BETA_WINDOWS_LAMPS_END,
               "LampArray banks exceed their SRAM allocation");
_Static_assert(BETA_WINDOWS_STATE_ADDRESS % _Alignof(WindowsState) == 0 &&
               BETA_WINDOWS_STATE_ADDRESS + sizeof(WindowsState) <= BETA_WINDOWS_STATE_END,
               "Windows ownership state exceeds its SRAM allocation");
_Static_assert(MD_RGB_POINTS == BETA_RGB_SLOTS, "LampArray map differs from the RGB adapter");

static uint32_t lock_interrupts(void)
{
    uint32_t value;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(value) :: "memory");
    return value;
}

static void restore_interrupts(uint32_t value)
{
    __asm volatile("msr primask, %0" :: "r"(value) : "memory");
}

static bool online(void)
{
    return STOCK_WORD(0x200012CCu) == 1u;
}

static bool can_change(void)
{
    return state.ready && state.revision != UINT32_MAX && state.generation != UINT32_MAX;
}

void beta_windows_frame_overlay(uint8_t mask)
{
    state.raw_overlay_mask = mask & CAPTURED_INDICATORS;
}

bool beta_windows_frame_begin(bool windows, uint8_t mask)
{
    const uint32_t interrupts = lock_interrupts();
    if (windows && state.capture_pending) {
        restore_interrupts(interrupts);
        return false;
    }
    state.raw_windows = windows;
    if (!windows) state.raw_invalid = false;
    state.raw_overlay_mask = mask & CAPTURED_INDICATORS;
    restore_interrupts(interrupts);
    return true;
}

/* The foreground finishes any in-flight frame before reaching this handoff.
 * Preserve host updates received since CONTROL, including staged transactions.
 * Carry the autonomous master once as captured RGBI intensity; later host
 * reports replace it, and Windows output never reapplies the MEDVED master. */
static void finish_capture(void)
{
    if (!state.capture_pending) return;
    uint32_t interrupts = lock_interrupts();
    if (!state.capture_pending) {
        restore_interrupts(interrupts);
        return;
    }
    // Reset can clear the host bank during an interrupted Windows fill.
    // Rebuild outside the critical section before merging the new session.
    if (state.raw_invalid) {
        restore_interrupts(interrupts);
        beta_rgb_capture_autonomous();
        interrupts = lock_interrupts();
        if (!state.capture_pending) {
            restore_interrupts(interrupts);
            return;
        }
    }
    // Six master levels map exactly to 0/51/102/153/204/255 intensity.
    // The existing RGBI renderer supplies the /255 scaling, with no new
    // per-channel arithmetic or rescaling of already received host colors.
    const uint8_t capture_intensity = (uint8_t)(beta_rgb_master_brightness() * 51u);
    for (unsigned i = 0; i < BETA_RGB_SLOTS; ++i) {
        const unsigned byte = i >> 3, bit = 1u << (i & 7u);
        const md_color color = frame.colors[i];
        const md_lamp_color captured = {color.r, color.g, color.b, capture_intensity};
        if ((state.current_written[byte] & bit) == 0) lamps.current[i] = captured;
        if ((state.pending_written[byte] & bit) == 0) lamps.staged[i] = captured;
    }
    state.current_capture_mask &= state.raw_overlay_mask;
    state.pending_capture_mask &= state.raw_overlay_mask;
    state.capture_pending = false;
    restore_interrupts(interrupts);
}

static bool set_autonomous(bool autonomous)
{
    if (lamps.autonomous == autonomous) return true;
    const uint8_t report[2] = {MD_LAMP_CONTROL, (uint8_t)autonomous};
    const bool ok = md_lamp_set(&lamps, report, sizeof(report), lamps.current, BETA_RGB_SLOTS) == MD_OK;
    if (ok) {
        // A Windows->autonomous->Windows transition during raw-frame fill
        // already has the correct unscaled colors in the committed host bank.
        // Reuse that bank; never capture a provisional or mixed scratch frame.
        const bool capture = !autonomous && !state.raw_windows;
        if (capture) state.current_capture_mask = CAPTURED_INDICATORS;
        state.pending_capture_mask = state.current_capture_mask;
        for (unsigned i = 0; i < sizeof(state.current_written); ++i) {
            state.current_written[i] = 0;
            state.pending_written[i] = 0;
        }
        state.capture_pending = capture;
    }
    return ok;
}

void beta_windows_init(bool enabled)
{
    kd_bytes_zero(&state, sizeof(state));
    state.epoch = 1;
    state.revision = 1;
    state.policy_revision = 1;
    state.generation = 1;
    state.enabled = enabled;
    state.ready = md_lamp_init(&lamps, &kd_lamp_board_config, state.epoch) == MD_OK;
}

void beta_windows_get_cancel(void)
{
    state.read_pending = false;
}

void beta_windows_reset(void)
{
    beta_windows_get_cancel();
    state.capture_pending = false;
    if (state.raw_windows) state.raw_invalid = true;
    state.raw_windows = false;
    if (!state.ready) return;
    if (!can_change() || state.epoch == UINT64_MAX) {
        state.ready = false;
        return;
    }
    ++state.epoch;
    state.requested = false;
    state.current_capture_mask = state.pending_capture_mask = 0;
    state.ready = md_lamp_reset(&lamps, state.epoch) == MD_OK;
    ++state.revision;
    ++state.generation;
}

bool beta_windows_enabled(void)
{
    return state.ready && state.enabled;
}

bool beta_windows_active(void)
{
    return state.ready && state.enabled && state.requested && online() && !lamps.autonomous;
}

void beta_windows_policy(bool enabled)
{
    const uint32_t interrupts = lock_interrupts();
    bool changed = false;
    if (can_change() && state.policy_revision != UINT32_MAX && state.enabled != enabled) {
        state.enabled = enabled;
        // Host intent remains separate from the explicit source policy. A
        // foreground policy change never captures or copies a lamp bank.
        if (!enabled) {
            lamps.pending = false;
            state.pending_capture_mask = state.current_capture_mask;
        }
        state.policy_dirty = true;
        state.retries = 2;
        ++state.policy_revision;
        ++state.revision;
        ++state.generation;
        changed = true;
    }
    restore_interrupts(interrupts);
    if (changed) beta_rgb_windows_changed();
}

bool beta_windows_policy_dirty(void)
{
    return state.ready && state.policy_dirty;
}

uint32_t beta_windows_policy_revision(void)
{
    return state.policy_revision;
}

void beta_windows_policy_saved(uint32_t revision, bool ok)
{
    const uint32_t interrupts = lock_interrupts();
    if (revision == state.policy_revision) {
        if (ok) state.policy_dirty = false;
        else {
            if (state.retries != 0) --state.retries;
            state.policy_dirty = state.retries != 0;
        }
    }
    const bool pending = state.policy_dirty;
    restore_interrupts(interrupts);
    if (pending) beta_rgb_windows_changed();
}

unsigned beta_windows_get_report(unsigned id, uint8_t out[64])
{
    beta_windows_get_cancel();
    if (!state.ready || !online() || out == 0 || id > UINT8_MAX) return 0;
    if (md_lamp_get(&lamps, (uint8_t)id, out, 64, &state.read) != MD_OK) return 0;
    if (id == MD_LAMP_CONTROL) out[1] = (uint8_t)!beta_windows_active();
    state.read_pending = id == MD_LAMP_RESPONSE;
    return (unsigned)md_lamp_report_size((uint8_t)id);
}

void beta_windows_get_complete(unsigned id)
{
    if (id == MD_LAMP_RESPONSE && state.ready && state.read_pending) {
        state.read_pending = false;
        (void)md_lamp_read_finish(&lamps, &state.read);
    }
}

/* The four indicators may retain captured, already contrasted PWM colors
 * across partial Windows transactions. Overlay each only after the host has
 * supplied its own color for that lamp, following the same staged commit. */
static uint8_t updated_capture_mask(unsigned id, const uint8_t *data, uint8_t mask)
{
    if (mask == 0) return 0;
    static const uint8_t slots[] = {RGB_CAPS_SLOT, RGB_INSERT_SLOT, RGB_WIN_SLOT, FN_ESC_SLOT};
    static const uint8_t bits[] = {CAPTURED_CAPS, CAPTURED_INSERT, CAPTURED_WIN, CAPTURED_FN};
    for (unsigned i = 0; i < sizeof(slots); ++i) {
        const unsigned lamp = kd_board_input_rgb[slots[i]];
        if (id == MD_LAMP_RANGE) {
            if (lamp >= md_get16(data + 2) && lamp <= md_get16(data + 4)) mask &= (uint8_t)~bits[i];
        } else {
            for (unsigned slot = 0; slot < data[1]; ++slot) {
                if (lamp == md_get16(data + 3 + slot * 2u)) mask &= (uint8_t)~bits[i];
            }
        }
    }
    return mask;
}

static void remember_host_colors(unsigned id, const uint8_t *data, bool was_pending, bool committed)
{
    if (!state.capture_pending) return;
    if (!was_pending) {
        for (unsigned i = 0; i < sizeof(state.current_written); ++i)
            state.pending_written[i] = state.current_written[i];
    }
    if (id == MD_LAMP_RANGE) {
        const unsigned last = md_get16(data + 4);
        for (unsigned lamp = md_get16(data + 2); lamp <= last; ++lamp)
            state.pending_written[lamp >> 3] |= (uint8_t)(1u << (lamp & 7u));
    } else {
        for (unsigned slot = 0; slot < data[1]; ++slot) {
            const unsigned lamp = md_get16(data + 3 + slot * 2u);
            state.pending_written[lamp >> 3] |= (uint8_t)(1u << (lamp & 7u));
        }
    }
    if (committed) {
        for (unsigned i = 0; i < sizeof(state.current_written); ++i)
            state.current_written[i] = state.pending_written[i];
    }
}

bool beta_windows_set_report(unsigned id, const uint8_t *data, unsigned count)
{
    beta_windows_get_cancel();
    if (!state.ready || !online() || data == 0 || id > UINT8_MAX) return false;
    const unsigned length = (unsigned)md_lamp_report_size((uint8_t)id);
    if (length == 0 || count < length || count > 64 || data[0] != id) return false;
    for (unsigned i = length; i < count; ++i) if (data[i] != 0) return false;
    if (id == MD_LAMP_CONTROL) {
        if (data[1] > 1) return false;
        const bool requested = data[1] == 0;
        // A repeated claim from the same host ownership interval must not
        // undo an explicit switch back to MEDVED.
        if (state.requested == requested) return true;
        // Autonomous=1 also occurs for temporary release/focus/power events.
        // Only an explicit policy command disables the durable Windows choice.
        const bool policy_changed = requested && !state.enabled;
        if (!can_change() || (policy_changed && state.policy_revision == UINT32_MAX) ||
            !set_autonomous(!requested)) return false;
        state.requested = requested;
        if (policy_changed) {
            state.enabled = true;
            state.policy_dirty = true;
            state.retries = 2;
            ++state.policy_revision;
        }
        ++state.revision;
        ++state.generation;
        if (policy_changed) beta_rgb_windows_changed();
        return true;
    }
    if ((id == MD_LAMP_MULTI || id == MD_LAMP_RANGE) && state.generation == UINT32_MAX) return false;
    const bool autonomous = lamps.autonomous;
    const bool color_update = id == MD_LAMP_MULTI || id == MD_LAMP_RANGE;
    const bool was_pending = lamps.pending;
    const uint8_t capture_mask = lamps.pending ? state.pending_capture_mask : state.current_capture_mask;
    // Validate blocked updates through the same parser without accumulating
    // a stale Windows transaction while MEDVED owns the output.
    if (!state.enabled && color_update) lamps.autonomous = true;
    const uint32_t before = lamps.frame_serial;
    const md_result result = md_lamp_set(&lamps, data, length, 0, 0);
    lamps.autonomous = autonomous;
    if (result == MD_OK && color_update && state.enabled && !autonomous) {
        state.pending_capture_mask = updated_capture_mask(id, data, capture_mask);
        const bool committed = lamps.frame_serial != before;
        if (committed) state.current_capture_mask = state.pending_capture_mask;
        remember_host_colors(id, data, was_pending, committed);
    }
    if (result == MD_OK && lamps.frame_serial != before) {
        ++state.generation;
    }
    return result == MD_OK;
}

const volatile uint32_t *beta_windows_render_generation(void)
{
    return &state.generation;
}

void beta_windows_frame_published(uint32_t generation, bool windows)
{
    state.rendered_generation = generation;
    state.published_windows = windows;
}

bool beta_windows_medved_redraw(void)
{
    return state.published_windows || state.rendered_generation != state.generation;
}

bool beta_windows_render(bool redraw)
{
    finish_capture();
    if (!beta_windows_active()) return false;
    const uint32_t generation = state.generation;
    if (!redraw && state.published_windows && state.rendered_generation == generation) return true;
    const uint8_t capture_mask = state.current_capture_mask;
    // Claim the host bank before touching scratch. A subsequent CONTROL can
    // reuse that committed bank without capturing an interrupted frame fill.
    if (!beta_windows_frame_begin(true, capture_mask)) return true;
    __asm volatile("" ::: "memory");
    for (unsigned i = 0; i < BETA_RGB_SLOTS; ++i) {
        uint8_t *color = (uint8_t *)&frame.colors[i];
        for (unsigned channel = 0; channel < 3; ++channel) {
            const unsigned value = ((const uint8_t *)&lamps.current[i])[channel] * lamps.current[i].intensity;
            color[channel] = (uint8_t)((value + 1u + (value >> 8)) >> 8);
        }
    }
    __asm volatile("" ::: "memory");
    if (generation != state.generation || !beta_windows_active()) return beta_windows_active();
    (void)beta_rgb_publish_windows((const uint8_t (*)[3])(const void *)frame.colors, generation, capture_mask);
    return beta_windows_active();
}

void beta_windows_state(uint8_t out[16])
{
    if (out == 0) return;
    out[0] = 1;
    out[1] = 1;
    const bool connected = online();
    out[2] = (uint8_t)(beta_windows_enabled() | (connected << 1) | ((connected && state.requested) << 2));
    out[3] = beta_windows_active() ? 2 : 1;
    md_put32(out + 4, (uint32_t)state.epoch);
    md_put32(out + 8, (uint32_t)(state.epoch >> 32));
    md_put32(out + 12, state.revision);
}
