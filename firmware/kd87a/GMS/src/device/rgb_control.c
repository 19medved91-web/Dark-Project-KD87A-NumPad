#include "rgb_control.h"
#include "rgb_engine.h"
#include "rgb_storage.h"
#include "rgb_bank_map.h"
#include "fn_bindings.h"
#include "sram_layout.h"
#include "crc32.h"
#include "nor_bus.h"
#include "nor_clear.h"
#include "external_layout.h"
#include "windows_lighting.h"
#include "kd_runtime_support.h"
#include "lcd_theme.h"

void beta_theme_eye_tick(void);

#define STOCK_BYTE(address) (*(volatile uint8_t *)(uintptr_t)(address))
#define STOCK_WORD(address) (*(volatile uint32_t *)(uintptr_t)(address))
#define STOCK_ACTION(address) ((void (*)(void))(uintptr_t)((address) | 1u))

enum {
    RGB_BYTES = 2048,
    PROFILE_COUNT = 3,
    STATUS_OK = 0,
    STATUS_FORMAT = 1,
    STATUS_CRC = 2,
    STATUS_RANGE = 4,
    STATUS_BUSY = 5,
    STATUS_NOT_CONFIGURED = 7,
    STATUS_CONFLICT = 8,
    STATUS_IO = 9,
    STATUS_PENDING = 10,
    FN_QUEUE_SIZE = 8,
    JOB_IDLE = 0,
    JOB_RECEIVING,
    JOB_HOST_PROFILE,
    JOB_FACTORY,
    JOB_PROVISION,
    JOB_HOST_WINDOWS,
    JOB_LOCAL_WINDOWS,
    JOB_FINISHING,
    JOB_LOCAL_MASTER,
};

typedef struct {
    uint32_t now, transaction, revision, crc, running_crc;
    uint16_t received;
    uint8_t profile, select, enabled, frame_phase;
    uint8_t fn_read, fn_write, fn_count, fn_queue[FN_QUEUE_SIZE];
    volatile uint8_t job;
    bool ready, saving, factory;
    volatile bool changing_level;
    uint32_t policy_revision;
} RgbControl;

typedef struct {
    uint32_t revision, writing_revision, profiles, requested_profiles;
    uint32_t expected_revision, event_revision, upload_revision;
    uint8_t brightness, speed, retries;
    uint8_t fields, requested_brightness, requested_speed, requested_profile, expected_profile;
    uint8_t fraction[PROFILE_COUNT];
    volatile uint8_t pending;
    volatile bool dirty, mutating;
} RgbLevels;

enum { LIVE_NONE, LIVE_LEVELS, LIVE_PROFILES, LIVE_SELECT, LIVE_POWER };
#define PROFILE_SPEED_MASK UINT32_C(0x000E1C38)
static void schedule_dirty_profiles(void);

#define levels (*(RgbLevels *)(uintptr_t)BETA_RGB_LEVELS_ADDRESS)
_Static_assert(BETA_RGB_LEVELS_ADDRESS + sizeof(RgbLevels) <= BETA_RGB_LEVELS_END &&
               BETA_RGB_LEVELS_END <= BETA_SRAM_END, "Live RGB levels exceed their SRAM slot");

typedef union {
    uint16_t half[128];
    uint32_t words[64];
} PwmPlane;

#define control (*(RgbControl *)(uintptr_t)BETA_RGB_CONTROL_ADDRESS)
#define PWM_FRAME ((PwmPlane *)(uintptr_t)BETA_RGB_PWM_ADDRESS)
#define STOCK_PWM ((volatile uint16_t (*)[147])(uintptr_t)0x200018B2u)

_Static_assert(BETA_RGB_PWM_ADDRESS + 3u * sizeof(PwmPlane) <= BETA_RGB_CONTROL_ADDRESS,
               "PWM staging overlaps RGB control");
_Static_assert(BETA_RGB_CONTROL_ADDRESS + sizeof(RgbControl) <= BETA_NOR_STATE_ADDRESS,
               "RGB control exceeds stock MCU SRAM");
_Static_assert(sizeof(PwmPlane) == 256 && sizeof(*STOCK_PWM) == 294 &&
               BETA_RGB_PWM_ADDRESS % 4 == 0,
               "RGB publication assembly requires the audited plane layout");

bool beta_rgb_publish_pwm_guarded(const uint32_t *source, volatile uint16_t *destination,
                                  const volatile uint32_t *generation, uint32_t expected);

static uint32_t lock_interrupts(void)
{
    uint32_t state;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(state) :: "memory");
    return state;
}

static void restore_interrupts(uint32_t state)
{
    __asm volatile("msr primask, %0" :: "r"(state) : "memory");
}

static inline unsigned pwm_duty(unsigned raw, unsigned scale)
{
    // round(raw * 253 / 255) subtracts 0, 1 or 2 at 64 and 192.
    return ((raw - ((raw + 64u) >> 7)) * scale) >> 13;
}

bool beta_rgb_publish_guarded(const uint8_t colors[85][3], uint32_t generation, bool windows)
{
    // Reject an already superseded frame before converting all PWM channels.
    // The atomic recheck below still covers updates during this conversion.
    const volatile uint32_t *const render_generation = beta_windows_render_generation();
    if (*render_generation != generation) {
        return false;
    }
    // Windows RGBI already carries its own device brightness. Select the
    // master from the frame's explicit source before converting any channels.
    // Restore only the native debounced board-switch blank gate. It overrides
    // both owners at the final PWM adapter without changing their settings.
    const unsigned brightness = STOCK_BYTE(0x2000017Fu) != 0 ? 0u :
                                windows ? 5u : levels.brightness;
    // At level 5, scale is 8195 and the excess 3 per duty never rounds up.
    const unsigned scale = brightness * 1639u;
    for (unsigned slot = 0; slot < 85; ++slot) {
        const unsigned address = kd_rgb_pwm_index[slot];
        // For duty <= 253, floor(duty*342/512) equals floor(2*duty/3).
        PWM_FRAME[0].half[address + 1] = (uint16_t)((pwm_duty(colors[slot][0], scale) * 342u) >> 9);
        PWM_FRAME[1].half[address] = (uint16_t)pwm_duty(colors[slot][1], scale);
        PWM_FRAME[2].half[address + 1] = (uint16_t)pwm_duty(colors[slot][2], scale);
    }
    return beta_rgb_publish_pwm_guarded(PWM_FRAME[0].words, STOCK_PWM[0],
                                         render_generation, generation);
}

static uint32_t get32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 |
           (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}

static void put32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) {
        p[i] = (uint8_t)value;
        value >>= 8;
    }
}

void beta_rgb_levels_result(uint8_t out[12], uint32_t revision)
{
    out[0] = 1;
    out[1] = 0;
    out[2] = levels.fields;
    out[3] = 0;
    out[4] = levels.brightness;
    out[5] = levels.speed;
    out[6] = 1; // Applied to RAM. Durability belongs to the background policy journal.
    put32(out + 7, revision);
    out[11] = 0;
}

unsigned beta_rgb_master_brightness(void) { return levels.brightness; }
unsigned beta_rgb_master_speed(void) { return levels.speed; }

static unsigned profile_entry(uint32_t profiles, unsigned profile)
{
    return (profiles >> (7u * profile)) & 127u;
}

static bool profile_power(uint32_t profiles, unsigned profile)
{
    return (profile_entry(profiles, profile) & 64u) != 0;
}

static bool profile_mutable(void)
{
    // Reserve event revisions for already accepted background completions.
    return levels.revision != UINT32_MAX && levels.event_revision < UINT32_MAX - 4u;
}

static void profile_event(void)
{
    if (levels.event_revision != UINT32_MAX) {
        ++levels.event_revision;
        beta_rgb_profiles_changed();
    }
}

uint32_t beta_rgb_profiles_event_revision(void) { return levels.event_revision; }

uint32_t beta_rgb_profile_delta(unsigned profile, uint32_t elapsed)
{
    const unsigned speed = (profile_entry(levels.profiles, profile) >> 3) & 7u;
    // One shared profile clock covers base effects and every reactive age.
    // Preserve sub-millisecond fractions while halving MEDVED time speed/4
    // to speed/8. Raw uptime, input, LCD/GIF, RTC and Windows stay unchanged.
    const unsigned remainder = (elapsed & 7u) * speed + levels.fraction[profile];
    levels.fraction[profile] = (uint8_t)(remainder & 7u);
    return (elapsed >> 3) * speed + (remainder >> 3);
}

unsigned beta_rgb_profiles_state(uint8_t out[32])
{
    if (!control.ready || levels.mutating) return 0;
    const uint32_t interrupts = lock_interrupts();
    out[0] = STATUS_OK;
    out[1] = 1;
    out[2] = (uint8_t)beta_rgb_selected();
    out[3] = out[4] = 0;
    for (unsigned profile = 0; profile < PROFILE_COUNT; ++profile) {
        const unsigned entry = profile_entry(levels.profiles, profile);
        const uint32_t revision = beta_rgb_revision(profile);
        if (revision != 0) out[3] |= (uint8_t)(1u << profile);
        if ((entry & 64u) != 0) out[4] |= (uint8_t)(1u << profile);
        out[5 + profile] = (uint8_t)(entry & 7u);
        out[8 + profile] = (uint8_t)((entry >> 3) & 7u);
        put32(out + 16 + profile * 4u, revision);
    }
    out[11] = levels.dirty ? 1 : 0;
    put32(out + 12, levels.revision);
    put32(out + 28, levels.event_revision);
    restore_interrupts(interrupts);
    return 32;
}

void beta_rgb_start(void)
{
    control.now = 0;
    kd_bytes_zero(&levels, sizeof(levels));
    levels.revision = 1;
    levels.event_revision = 1;
    levels.brightness = 5;
    levels.speed = 4;
    control.frame_phase = 0;
    control.transaction = 0;
    control.fn_read = 0;
    control.fn_write = 0;
    control.fn_count = 0;
    control.job = JOB_IDLE;
    control.saving = false;
    control.factory = false;
    control.changing_level = false;
    control.ready = beta_rgb_init(0);
    if (!control.ready) {
        return;
    }
    for (unsigned plane = 0; plane < 3; ++plane) {
        for (unsigned word = 0; word < 64; ++word) {
            PWM_FRAME[plane].words[word] = 0;
        }
    }
    STOCK_WORD(0x4001000Cu) = 0x5AFA55AAu;
    beta_rgb_storage_init();
    for (unsigned profile = 0; profile < PROFILE_COUNT; ++profile) {
        STOCK_WORD(0x4001000Cu) = 0x5AFA55AAu;
        const uint8_t *object;
        uint32_t revision;
        if (beta_rgb_storage_profile(profile, &object, &revision)) {
            (void)beta_rgb_restore(profile, object, revision);
        }
    }
    levels.profiles = beta_rgb_storage_profile_controls();
    unsigned profile;
    bool enabled;
    if (beta_rgb_storage_selection(&profile, &enabled)) {
        (void)beta_rgb_restore_policy(profile, enabled);
    }
    const unsigned entry = profile_entry(levels.profiles, beta_rgb_selected());
    levels.brightness = (uint8_t)(entry & 7u);
    levels.speed = (uint8_t)((entry >> 3) & 7u);
    beta_windows_init(beta_rgb_storage_windows());
    beta_rgb_render();
    if (beta_external_provision_pending()) control.job = JOB_PROVISION;
}

void beta_rgb_stock_key(void)
{
    if (control.ready) {
        beta_rgb_key(STOCK_BYTE(0x20000044u), STOCK_BYTE(0x20000048u) != 0);
    }
}

bool beta_rgb_busy(void)
{
    return control.job != JOB_IDLE || control.factory || control.changing_level || levels.pending;
}

bool beta_rgb_persistence_idle(void)
{
    return control.job == JOB_IDLE && !control.factory && !beta_rgb_storage_busy();
}

uint32_t beta_rgb_tick_time(void)
{
    return control.now;
}

static void schedule_dirty_profiles(void)
{
    const uint32_t interrupts = lock_interrupts();
    if (control.job == JOB_IDLE && !control.factory && beta_windows_policy_dirty() &&
        beta_external_settings_ready()) control.job = JOB_LOCAL_WINDOWS;
    if (control.job == JOB_IDLE && !control.factory && levels.dirty && levels.retries != 0 &&
        beta_external_settings_ready()) control.job = JOB_LOCAL_MASTER;
    restore_interrupts(interrupts);
}

void beta_rgb_windows_changed(void)
{
    schedule_dirty_profiles();
}

void beta_rgb_end_session(void)
{
    levels.pending = false;
    if (control.job == JOB_RECEIVING) {
        control.job = JOB_IDLE;
        control.transaction = 0;
        schedule_dirty_profiles();
    }
}

unsigned beta_rgb_request(unsigned op, uint32_t tx, const uint8_t *body,
                          unsigned size, uint8_t *reply, unsigned *length)
{
    if (!control.ready) {
        return STATUS_NOT_CONFIGURED;
    }
    if (control.factory || control.changing_level || levels.mutating) {
        return STATUS_BUSY;
    }
    switch (op) {
    case 36: {
        const bool extended = size == 12 && body[0] == 2;
        if (tx != 0 || (!extended && (size != 4 || body[0] != 1)) || body[1] == 0 || body[1] > 3)
            return STATUS_FORMAT;
        const unsigned profile = extended ? body[2] : beta_rgb_selected();
        const unsigned brightness = body[extended ? 3 : 2], speed = body[extended ? 4 : 3];
        if (((body[1] & 1u) != 0 ? brightness > 5 : brightness != 0) ||
            ((body[1] & 2u) != 0 ? speed < 1 || speed > 6 : speed != 0) ||
            (extended && (body[5] != 0 || body[6] != 0 || body[7] != 0))) return STATUS_FORMAT;
        if (profile != beta_rgb_selected() || (extended && get32(body + 8) != levels.revision))
            return STATUS_CONFLICT;
        if (levels.pending) return STATUS_BUSY;
        levels.fields = body[1];
        levels.requested_brightness = (uint8_t)brightness;
        levels.requested_speed = (uint8_t)speed;
        levels.requested_profile = (uint8_t)profile;
        levels.expected_profile = (uint8_t)profile;
        levels.expected_revision = levels.revision;
        levels.pending = LIVE_LEVELS;
        return STATUS_PENDING;
    }
    case 38: {
        if (tx != 0 || size != 16 || body[0] != 1 || body[1] > 7 ||
            body[12] >= PROFILE_COUNT || body[13] >= PROFILE_COUNT || body[14] != 0 || body[15] != 0)
            return STATUS_FORMAT;
        uint32_t profiles = 0;
        for (unsigned profile = 0; profile < PROFILE_COUNT; ++profile) {
            if (body[2 + profile] > 5 || body[5 + profile] < 1 || body[5 + profile] > 6)
                return STATUS_FORMAT;
            profiles |= ((uint32_t)body[2 + profile] | ((uint32_t)body[5 + profile] << 3) |
                        ((body[1] & (1u << profile)) != 0 ? 64u : 0u)) << (7u * profile);
        }
        if (get32(body + 8) != levels.revision || body[12] != beta_rgb_selected()) return STATUS_CONFLICT;
        if (levels.pending) return STATUS_BUSY;
        levels.requested_profiles = profiles;
        levels.requested_profile = body[13];
        levels.expected_profile = body[12];
        levels.expected_revision = levels.revision;
        levels.pending = LIVE_PROFILES;
        return STATUS_PENDING;
    }
    case 27: {
        if (size != 16 || tx != 0 || body[0] != 1 || body[1] > 1 || body[2] != 0 || body[3] != 0) {
            return STATUS_FORMAT;
        }
        if ((control.job != JOB_IDLE && control.job != JOB_LOCAL_WINDOWS) ||
            !beta_external_settings_ready()) return STATUS_BUSY;
        uint8_t state[16];
        beta_windows_state(state);
        for (unsigned i = 4; i < 16; ++i) if (state[i] != body[i]) return STATUS_CONFLICT;
        beta_windows_policy(body[1] != 0);
        control.enabled = body[1];
        control.job = JOB_HOST_WINDOWS;
        return STATUS_PENDING;
    }
    case 2:
        if (size != 12 || tx == 0 || body[0] >= PROFILE_COUNT ||
            (body[1] != 0 && body[1] != 1 && body[1] != 3) ||
            (unsigned)(body[2] | body[3] << 8) != RGB_BYTES) {
            return STATUS_FORMAT;
        }
        if (control.job != JOB_IDLE) {
            return STATUS_BUSY;
        }
        if (!profile_mutable()) return STATUS_IO;
        control.revision = get32(body + 8);
        if (control.revision == UINT32_MAX || beta_rgb_revision(body[0]) != control.revision) {
            return STATUS_CONFLICT;
        }
        control.transaction = tx;
        levels.upload_revision = levels.revision;
        control.profile = body[0];
        control.select = body[1] & 1u;
        control.enabled = (body[1] & 2u) != 0;
        control.crc = get32(body + 4);
        control.running_crc = UINT32_MAX;
        control.received = 0;
        control.job = JOB_RECEIVING;
        *length = 5;
        return STATUS_OK;
    case 3: {
        if (size < 3 || control.job != JOB_RECEIVING || tx != control.transaction ||
            (unsigned)(body[0] | body[1] << 8) != control.received ||
            size - 2 > (unsigned)RGB_BYTES - control.received) {
            return STATUS_FORMAT;
        }
        uint8_t *staged = beta_rgb_staging();
        for (unsigned i = 2; i < size; ++i) {
            const uint8_t value = body[i];
            staged[control.received++] = value;
            control.running_crc = beta_crc32_byte(control.running_crc, value);
        }
        *length = 5;
        return STATUS_OK;
    }
    case 4:
        if (size != 0 || control.job != JOB_RECEIVING || tx != control.transaction ||
            control.received != RGB_BYTES) {
            return STATUS_FORMAT;
        }
        if (~control.running_crc != control.crc) {
            return STATUS_CRC;
        }
        control.job = JOB_HOST_PROFILE;
        return STATUS_PENDING;
    case 5: {
        if (size != 3 || tx != 0 || body[0] >= PROFILE_COUNT) {
            return STATUS_FORMAT;
        }
        const unsigned offset = body[1] | body[2] << 8;
        if (offset >= RGB_BYTES) {
            return STATUS_RANGE;
        }
        const uint32_t revision = beta_rgb_revision(body[0]);
        const unsigned count = beta_rgb_read(body[0], offset, reply + 8, 24);
        if (revision == 0 || count == 0) {
            return STATUS_NOT_CONFIGURED;
        }
        reply[1] = body[0];
        reply[2] = body[1];
        reply[3] = body[2];
        put32(reply + 4, revision);
        *length = 8 + count;
        return STATUS_OK;
    }
    case 6:
    case 7: {
        if (size != 1 || tx != 0 || body[0] > (op == 6 ? 2u : 1u)) {
            return STATUS_FORMAT;
        }
        if (levels.pending) return STATUS_BUSY;
        const unsigned profile = op == 6 ? body[0] : beta_rgb_selected();
        if (beta_rgb_revision(profile) == 0) {
            return STATUS_NOT_CONFIGURED;
        }
        levels.requested_profile = (uint8_t)profile;
        levels.expected_profile = (uint8_t)profile;
        levels.requested_brightness = body[0]; // Power boolean for op7 only.
        levels.expected_revision = levels.revision;
        levels.pending = op == 6 ? LIVE_SELECT : LIVE_POWER;
        return STATUS_PENDING;
    }
    case 9:
        if (size != 0 || control.job != JOB_RECEIVING || tx != control.transaction) {
            return STATUS_FORMAT;
        }
        beta_rgb_end_session();
        return STATUS_OK;
    default:
        return STATUS_FORMAT;
    }
}

static bool is_level_command(unsigned command)
{
    return command == 15 || command == 16 || command == 17 || command == 21;
}

static unsigned set_profile_controls(unsigned selected, uint32_t profiles)
{
    const unsigned previous = beta_rgb_selected();
    const unsigned previous_brightness = levels.brightness;
    if (selected != previous && beta_rgb_revision(selected) == 0) return STATUS_NOT_CONFIGURED;
    if (selected == previous && profiles == levels.profiles) {
        if (levels.dirty && levels.retries == 0) { levels.retries = 2; schedule_dirty_profiles(); }
        return STATUS_OK;
    }
    if (!profile_mutable()) return STATUS_IO;
    if (((profiles ^ levels.profiles) & PROFILE_SPEED_MASK) != 0)
        beta_rgb_flush_time(control.now); // Finish elapsed time with all OLD rates.
    const uint32_t interrupts = lock_interrupts();
    const bool enabled = profile_power(profiles, selected);
    if (beta_rgb_revision(selected) != 0 &&
        (selected != previous || enabled != beta_rgb_enabled()) &&
        !beta_rgb_restore_policy(selected, enabled)) {
        restore_interrupts(interrupts);
        return STATUS_IO;
    }
    const unsigned entry = profile_entry(profiles, selected);
    levels.profiles = profiles;
    levels.brightness = (uint8_t)(entry & 7u);
    levels.speed = (uint8_t)((entry >> 3) & 7u);
    ++levels.revision;
    levels.dirty = true;
    levels.retries = 2;
    profile_event();
    restore_interrupts(interrupts);
    if (selected != previous) beta_theme_event(selected);
    else if (levels.brightness != previous_brightness && !beta_windows_active())
        beta_theme_event(5u + levels.brightness);
    schedule_dirty_profiles();
    return STATUS_OK;
}

static unsigned set_master(unsigned fields, unsigned brightness, unsigned speed)
{
    const unsigned profile = beta_rgb_selected(), shift = 7u * profile;
    unsigned entry = profile_entry(levels.profiles, profile);
    if ((fields & 1u) != 0) entry = (entry & ~7u) | brightness;
    if ((fields & 2u) != 0) entry = (entry & ~56u) | (speed << 3);
    return set_profile_controls(profile, (levels.profiles & ~(127u << shift)) | ((uint32_t)entry << shift));
}

static void apply_fn_level(unsigned command, bool *redraw)
{
    const unsigned previous_brightness = levels.brightness;
    unsigned status;
    if (command == 15 || command == 16) {
        unsigned brightness = levels.brightness;
        if (command == 15 && brightness < 5) ++brightness;
        if (command == 16 && brightness != 0) --brightness;
        status = set_master(1, brightness, 0);
        if (status == STATUS_OK) beta_fn_brightness_intent(command);
        if (status == STATUS_OK && brightness == previous_brightness && !beta_windows_active())
            beta_theme_event(5u + brightness);
    } else {
        unsigned speed = levels.speed;
        if (command == 17 && speed < 6) ++speed;
        if (command == 21 && speed > 1) --speed;
        status = set_master(2, 0, speed);
    }
    // Speed changes continue on the existing animation tick. Dormant MEDVED
    // controls never force an otherwise unchanged Windows frame to publish.
    const bool changed = status == STATUS_OK && levels.brightness != previous_brightness &&
                         !beta_windows_active();
    *redraw |= changed;
}

static void apply_live_levels(bool *redraw)
{
    if (!levels.pending) return;
    const uint32_t interrupts = lock_interrupts();
    if (control.factory || control.changing_level) {
        restore_interrupts(interrupts);
        return;
    }
    control.changing_level = true;
    restore_interrupts(interrupts);
    const unsigned previous_brightness = levels.brightness, previous_profile = beta_rgb_selected();
    const bool previous_power = beta_rgb_enabled();
    const unsigned pending = levels.pending, profile = levels.requested_profile;
    unsigned status;
    if (pending != LIVE_SELECT && (levels.expected_revision != levels.revision || levels.expected_profile != previous_profile))
        status = STATUS_CONFLICT;
    else if (pending == LIVE_LEVELS)
        status = set_master(levels.fields, levels.requested_brightness, levels.requested_speed);
    else if (pending == LIVE_PROFILES)
        status = set_profile_controls(profile, levels.requested_profiles);
    else {
        uint32_t profiles = levels.profiles;
        if (pending == LIVE_POWER) {
            const uint32_t bit = 64u << (7u * profile);
            profiles = levels.requested_brightness != 0 ? profiles | bit : profiles & ~bit;
        }
        status = beta_rgb_revision(profile) == 0 ? STATUS_NOT_CONFIGURED : set_profile_controls(profile, profiles);
    }
    const uint32_t revision = levels.revision;
    const bool changed = status == STATUS_OK &&
                         (levels.brightness != previous_brightness || beta_rgb_selected() != previous_profile ||
                          beta_rgb_enabled() != previous_power) &&
                         !beta_windows_active();
    // Keep the live mutation owned until its receipt is correlated. A new
    // USB session cannot replace the level parameters during completion.
    beta_rgb_complete(status, beta_rgb_selected(), revision, 0);
    const uint32_t completed = lock_interrupts();
    control.changing_level = false;
    levels.pending = false;
    restore_interrupts(completed);
    *redraw |= changed;
}

static void start_fn_selection(unsigned command, bool *redraw)
{
    if (command >= 1 && command <= 4) {
        const unsigned selected = beta_rgb_selected();
        const unsigned profile = command == 4 ? selected : command - 1;
        if (beta_rgb_revision(profile) != 0) {
            const uint32_t profiles = command == 4 ? levels.profiles ^ (64u << (7u * profile)) : levels.profiles;
            if ((profile != selected || profiles != levels.profiles) &&
                set_profile_controls(profile, profiles) == STATUS_OK && !beta_windows_active()) *redraw = true;
        }
    }
}

bool beta_rgb_fn(unsigned command)
{
    if (!control.ready || control.factory || levels.mutating || control.fn_count == FN_QUEUE_SIZE) {
        return false;
    }
    control.fn_queue[control.fn_write] = (uint8_t)command;
    control.fn_write = (control.fn_write + 1u) % FN_QUEUE_SIZE;
    ++control.fn_count;
    return true;
}

void beta_rgb_factory(void)
{
    if (beta_nor_clear_locked()) return;
    if (control.ready && profile_mutable()) {
        levels.pending = false;
        control.fn_read = 0;
        control.fn_write = 0;
        control.fn_count = 0;
        control.factory = true;
        beta_rgb_end_session();
    }
}

static void finish(unsigned job, unsigned status)
{
    const uint32_t interrupts = lock_interrupts();
    if (job == JOB_LOCAL_WINDOWS && control.job == JOB_HOST_WINDOWS) {
        // SET27 joined while the automatic SPI step was completing.
        control.saving = false;
        restore_interrupts(interrupts);
        return;
    }
    control.job = JOB_FINISHING;
    restore_interrupts(interrupts);
    if (job == JOB_HOST_PROFILE || job == JOB_HOST_WINDOWS) {
        beta_rgb_complete(status, control.profile, beta_rgb_revision(control.profile), control.crc);
    }
    if (job == JOB_FACTORY) {
        control.factory = false;
        if (status == STATUS_OK) {
            levels.mutating = true;
            beta_rgb_clear();
            const uint32_t reset = lock_interrupts();
            levels.profiles = beta_rgb_storage_profile_controls();
            levels.brightness = 5;
            levels.speed = 4;
            for (unsigned profile = 0; profile < PROFILE_COUNT; ++profile) levels.fraction[profile] = 0;
            if (levels.revision != UINT32_MAX) ++levels.revision;
            levels.dirty = false;
            levels.writing_revision = 0;
            levels.mutating = false;
            profile_event();
            restore_interrupts(reset);
            const uint32_t interrupts = lock_interrupts();
            beta_windows_policy(false);
            beta_windows_policy_saved(beta_windows_policy_revision(), true);
            restore_interrupts(interrupts);
        }
    }
    if (job == JOB_HOST_WINDOWS || job == JOB_LOCAL_WINDOWS || job == JOB_LOCAL_MASTER) {
        beta_windows_policy_saved(control.policy_revision, status == STATUS_OK);
        if (levels.writing_revision == levels.revision) {
            if (status == STATUS_OK && levels.dirty) {
                const uint32_t committed = lock_interrupts();
                levels.dirty = false;
                profile_event();
                restore_interrupts(committed);
            }
            else if (status != STATUS_OK && levels.retries != 0) --levels.retries;
        }
        levels.writing_revision = 0;
    }
    if ((status == STATUS_OK && job != JOB_LOCAL_MASTER &&
         job != JOB_HOST_WINDOWS && job != JOB_LOCAL_WINDOWS) || job == JOB_FACTORY) {
        beta_rgb_render();
    }
    control.saving = false;
    control.transaction = 0;
    control.job = JOB_IDLE;
    schedule_dirty_profiles();
}

static void save_step(void)
{
    if (control.job == JOB_PROVISION) {
        beta_external_provision_step();
        if (!beta_external_provision_pending()) {
            control.job = JOB_IDLE;
            schedule_dirty_profiles();
        }
        return;
    }
    if (control.job == JOB_IDLE && control.factory) {
        control.job = JOB_FACTORY;
    }
    const unsigned job = control.job;
    if (job == JOB_IDLE || job == JOB_RECEIVING) {
        return;
    }
    if (!control.saving) {
        bool accepted;
        control.policy_revision = beta_windows_policy_revision();
        if (job == JOB_HOST_PROFILE) {
            const uint8_t *object = beta_rgb_staging();
            const unsigned status = beta_rgb_check(control.profile, object, RGB_BYTES, control.revision);
            if (status != STATUS_OK) {
                finish(job, status);
                return;
            }
            accepted = beta_rgb_storage_submit_profile(control.profile, object, control.revision + 1,
                                                       control.select, control.enabled);
        } else if (job == JOB_FACTORY) {
            accepted = beta_rgb_storage_submit_factory();
        } else if (job == JOB_HOST_WINDOWS || job == JOB_LOCAL_WINDOWS || job == JOB_LOCAL_MASTER) {
            levels.writing_revision = levels.revision;
            accepted = beta_rgb_storage_submit_profiles(beta_rgb_selected(), levels.profiles, beta_windows_enabled());
        } else {
            finish(job, STATUS_IO);
            return;
        }
        if (!accepted) {
            finish(job, STATUS_IO);
            return;
        }
        control.saving = true;
        return;
    }
    const beta_rgb_storage_result result = beta_rgb_storage_step();
    if (result == BETA_RGB_STORAGE_PENDING) {
        return;
    }
    if (result != BETA_RGB_STORAGE_OK) {
        finish(job, STATUS_IO);
        return;
    }
    unsigned status = STATUS_OK;
    if (job == JOB_HOST_WINDOWS) {
        if (beta_windows_enabled() != (control.enabled != 0)) {
            finish(job, STATUS_CONFLICT);
            return;
        }
        if (control.policy_revision != beta_windows_policy_revision()) {
            // A host command may join an older automatic save. Confirm its own snapshot.
            control.saving = false;
            return;
        }
    }
    if (job == JOB_HOST_PROFILE) {
        levels.mutating = true;
        status = beta_rgb_apply(control.profile, beta_rgb_staging(), RGB_BYTES,
                                control.revision, false, false);
        const bool object_applied = status == STATUS_OK;
        if (status == STATUS_OK) {
            if (control.select && levels.upload_revision == levels.revision) {
                const uint32_t bit = 64u << (7u * control.profile);
                const uint32_t profiles = control.enabled ? levels.profiles | bit : levels.profiles & ~bit;
                status = set_profile_controls(control.profile, profiles);
            }
            const unsigned selected = beta_rgb_selected();
            if (status == STATUS_OK && beta_rgb_revision(selected) != 0 &&
                !beta_rgb_restore_policy(selected, profile_power(levels.profiles, selected))) status = STATUS_IO;
            const uint32_t interrupts = lock_interrupts();
            beta_windows_policy(false);
            beta_windows_policy_saved(beta_windows_policy_revision(), true);
            restore_interrupts(interrupts);
        }
        const uint32_t published = lock_interrupts();
        levels.mutating = false;
        if (object_applied) profile_event();
        restore_interrupts(published);
    }
    finish(job, status);
}

void beta_rgb_stock_tick(void)
{
    const bool fn_transport = beta_fn_transport_tick();
    if (!control.ready) {
        return;
    }
    control.now += 2;
    if (beta_nor_clear_locked()) return;
    bool redraw = false;
    apply_live_levels(&redraw);
    if (!control.factory && control.fn_count != 0) {
        const unsigned command = control.fn_queue[control.fn_read];
        if (is_level_command(command)) apply_fn_level(command, &redraw);
        else start_fn_selection(command, &redraw);
        control.fn_read = (control.fn_read + 1u) % FN_QUEUE_SIZE;
        --control.fn_count;
    }
    if (++control.frame_phase == 8) {
        control.frame_phase = 0;
        beta_rgb_tick(control.now, redraw);
        beta_theme_eye_tick();
    } else if (redraw) {
        beta_rgb_render();
    }
    if (!fn_transport && (control.job >= JOB_HOST_PROFILE || control.factory) &&
        (((STOCK_WORD(0x200012D4u) & (1u << 15)) == 0 && STOCK_BYTE(0x200000C1u) == 0) ||
         beta_nor_owned())) {
        save_step();
    }
    // Stock state 29 owns factory completion, not the effect renderer.
    if (STOCK_BYTE(0x20000161u) == 29 && !control.factory) {
        STOCK_ACTION(0xB824u)();
        if (STOCK_BYTE(0x20000161u) != 29) {
            beta_rgb_render();
        }
    }
}
