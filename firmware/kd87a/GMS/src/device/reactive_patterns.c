#include "reactive_patterns.h"
#include "kd_board.h"
#include "reactive_distances.h"

enum {
    MODE_MASK = BETA_REACTION_MODE_MASK,
    CROSS = BETA_REACTION_CROSS,
    HALF_PITCH = REACTIVE_CROSS_HALF_PITCH,
    CROSS_ROWS = sizeof(cross_row_bounds) - 1u,
    ARRIVAL_STEP_MS = 3u,
    WAVE_MS = 180u,
    LOCAL_MS = 720u,
    WAVE_LIFETIME = 216u * ARRIVAL_STEP_MS + WAVE_MS,
    PULSE_CAPACITY = 64u,
    HALF_CAPACITY = PULSE_CAPACITY / 2u,
    QUEUE_STATE = PULSE_CAPACITY + HALF_CAPACITY / sizeof(uint16_t),
};
_Static_assert(QUEUE_STATE < MD_RGB_POINTS, "Pulse FIFO must fit the legacy age and hue arrays");
_Static_assert(sizeof(reactive_distances) == MD_RGB_POINTS * (MD_RGB_POINTS - 1u) / 4u,
               "Packed geometry must match the KD board");
_Static_assert(sizeof(reactive_pulse) == WAVE_MS + 1u, "Incomplete wave envelope");
_Static_assert(sizeof(cross_remote_slots) == MD_RGB_POINTS * (CROSS_ROWS - 1u), "Invalid KD cross table");

/* The old age and hue arrays keep their addresses. The first 64 words in
   each store events. Two 32-byte tails hold the origins. One age word
   stores the FIFO head and count. The base and overlay FIFOs are independent. */
static unsigned pulse_origin(const uint16_t *ages, const uint16_t *hues, unsigned index)
{
    const uint16_t *array = index < HALF_CAPACITY ? ages : hues;
    return ((const uint8_t *)(array + PULSE_CAPACITY))[index % HALF_CAPACITY];
}

static void pulse_push(uint16_t *ages, uint16_t *hues, unsigned slot, uint16_t hue)
{
    const unsigned state = ages[QUEUE_STATE];
    const unsigned count = state & 255u;
    // A full FIFO leaves all running impulses intact.
    if (count == PULSE_CAPACITY) return;
    const unsigned index = ((state >> 8) + count) % PULSE_CAPACITY;
    uint16_t *array = index < HALF_CAPACITY ? ages : hues;
    ((uint8_t *)(array + PULSE_CAPACITY))[index % HALF_CAPACITY] = (uint8_t)slot;
    ages[index] = 0;
    hues[index] = hue;
    ages[QUEUE_STATE] = (uint16_t)(state + 1u);
}

static void pulse_tick(uint16_t *ages, uint32_t delta, unsigned lifetime)
{
    const unsigned state = ages[QUEUE_STATE];
    unsigned count = state & 255u;
    if (count == 0) return;
    unsigned head = state >> 8;
    while (count != 0 && delta >= lifetime - ages[head]) {
        head = (head + 1u) % PULSE_CAPACITY;
        --count;
    }
    for (unsigned n = 0; n < count; ++n) {
        const unsigned index = (head + n) % PULSE_CAPACITY;
        ages[index] = (uint16_t)(ages[index] + delta);
    }
    ages[QUEUE_STATE] = (uint16_t)((head << 8) | count);
}

void beta_rgb_reaction_reset(md_profile *p, unsigned layers)
{
    if ((layers & BETA_REACTION_BASE) != 0) p->hit_age[QUEUE_STATE] = 0;
    if ((layers & BETA_REACTION_OVERLAY) != 0) p->overlay_age[QUEUE_STATE] = 0;
}

void beta_rgb_reaction_tick(md_profile *p, uint32_t delta)
{
    pulse_tick(p->hit_age, delta, LOCAL_MS);
    pulse_tick(p->overlay_age, delta, WAVE_LIFETIME);
}

static unsigned distance(unsigned a, unsigned b)
{
    return a > b ? a - b : b - a;
}

static unsigned wave_arrival(unsigned source, unsigned slot, unsigned mode, unsigned age)
{
    if (source == slot) return 0;
    const md_rgb_point a = kd_board_geometry.points[source];
    const md_rgb_point b = kd_board_geometry.points[slot];
    const unsigned dx = distance(a.x, b.x);
    const unsigned dy = distance(a.y, b.y);
    const unsigned hi = dx > dy ? dx : dy;
    const unsigned lo = dx > dy ? dy : dx;
    if (mode == CROSS && lo > HALF_PITCH) return WAVE_LIFETIME;
    const unsigned estimate = (hi - (hi >> 4) + ((lo * 5u) >> 4) + 8u) >> 4;
    if (estimate * ARRIVAL_STEP_MS > age) return WAVE_LIFETIME;
    const unsigned first = source < slot ? source : slot;
    const unsigned last = source < slot ? slot : source;
    const unsigned at = first * (2u * MD_RGB_POINTS - first - 1u) / 2u + last - first - 1u;
    const unsigned correction = (reactive_distances[at >> 1] >> ((at & 1u) * 4u)) & 15u;
    return (estimate + correction) * ARRIVAL_STEP_MS;
}

static uint16_t next_hue(uint16_t *cursor)
{
    unsigned next = *cursor + 13751u;
    if (next >= 36000u) next -= 36000u;
    return *cursor = (uint16_t)next;
}

static bool wave_needs_hue(const md_profile *p, unsigned slot, unsigned mode)
{
    const md_rgb_point origin = kd_board_geometry.points[slot];
    for (unsigned i = 0; i < MD_RGB_POINTS; ++i) {
        const md_key_config *key = &p->keys[i];
        if ((key->options & (MODE_MASK | 25u)) != (mode | 25u) || key->overlay_brightness == 0)
            continue;
        const md_rgb_point point = kd_board_geometry.points[i];
        if (mode != CROSS || distance(origin.x, point.x) <= HALF_PITCH ||
            distance(origin.y, point.y) <= HALF_PITCH)
            return true;
    }
    return false;
}

void beta_rgb_reaction_key(md_device *d, uint8_t slot)
{
    md_profile *p = &d->profiles[d->selected];
    const md_key_config *key = &p->keys[slot];
    if (key->effect == 3) {
        const uint16_t hue = (key->options & 4u) != 0 ? next_hue(&p->hit_cursor) : 0;
        pulse_push(p->hit_age, p->hit_hue, slot, hue);
    }
    if ((key->options & 8u) == 0) return;
    const unsigned mode = key->options & MODE_MASK;
    const bool spatial = mode != 0 && d->geometry == &kd_board_geometry;
    const bool colorful = (key->options & 16u) != 0 || (spatial && wave_needs_hue(p, slot, mode));
    const uint16_t hue = colorful ? next_hue(&p->overlay_cursor) : 0;
    pulse_push(p->overlay_age, p->overlay_hue, slot, hue);
}

static md_color reaction_color(md_color fixed, bool colorful, uint16_t hue, unsigned brightness)
{
    const md_color c = colorful ? md_rgb_hsv_fine(hue, 94) : fixed;
    // Same exact floor(channel * level / 5) as the base renderer.
    const unsigned scale = brightness * 1639u;
    return (md_color){(uint8_t)((c.r * scale) >> 13), (uint8_t)((c.g * scale) >> 13),
                      (uint8_t)((c.b * scale) >> 13)};
}

/* The output colors start at zero and are published only after render ends.
   Until their base colors are ready, cross cells hold the winning envelope
   and hue in the same three bytes. Earlier and non-cross cells stay intact. */
void beta_rgb_cross_prepare(const md_profile *p, md_color *colors, unsigned first_slot)
{
    const unsigned state = p->overlay_age[QUEUE_STATE];
    const unsigned count = state & 255u;
    for (unsigned n = 0; n < count; ++n) {
        const unsigned index = ((state >> 8) + n) % PULSE_CAPACITY;
        const unsigned source = pulse_origin(p->overlay_age, p->overlay_hue, index);
        const unsigned age = p->overlay_age[index];
        const uint8_t *arm = cross_remote_slots + source * (CROSS_ROWS - 1u);
        for (unsigned row = 0; row < CROSS_ROWS; ++row) {
            unsigned start = cross_row_bounds[row], end = cross_row_bounds[row + 1u];
            if (source < start || source >= end) {
                start = *arm++;
                if (start == UINT8_MAX) continue;
                end = start + 1u;
            }
            if (start < first_slot) start = first_slot;
            for (unsigned slot = start; slot < end; ++slot) {
                const md_key_config *key = &p->keys[slot];
                if ((key->options & (MODE_MASK | 9u)) != (CROSS | 9u) || !key->overlay_brightness)
                    continue;
                const unsigned elapsed = age - wave_arrival(source, slot, CROSS, age);
                if (elapsed >= WAVE_MS) continue;
                const uint8_t strength = reactive_pulse[elapsed];
                if (strength > colors[slot].r) {
                    const uint16_t hue = p->overlay_hue[index];
                    colors[slot] = (md_color){strength, (uint8_t)hue, (uint8_t)(hue >> 8)};
                }
            }
        }
    }
}

md_color beta_rgb_cross_color(const md_key_config *key, md_color base, md_color winner)
{
    if (!winner.r) return base;
    const uint16_t hue = (uint16_t)(winner.g | (winner.b << 8));
    const md_color color = reaction_color(key->overlay, (key->options & 16u) != 0,
                                          hue, key->overlay_brightness);
    return md_rgb_mix(base, color, winner.r);
}

md_color beta_rgb_reaction_render(const md_profile *p, md_color base, unsigned slot, bool overlay)
{
    const uint16_t *ages = overlay ? p->overlay_age : p->hit_age;
    const unsigned state = ages[QUEUE_STATE];
    const unsigned count = state & 255u;
    if (count == 0) return base;
    const uint16_t *hues = overlay ? p->overlay_hue : p->hit_hue;
    const md_key_config *key = &p->keys[slot];
    const unsigned mode = overlay ? key->options & MODE_MASK : 0;
    const unsigned brightness = overlay ? key->overlay_brightness : key->brightness;
    const md_color fixed = overlay ? key->overlay : key->reaction;
    const bool colorful = (key->options & (overlay ? 16u : 4u)) != 0;
    unsigned best = 0;
    uint16_t wave_hue = 0;
    md_color result = base;
    for (unsigned n = 0; n < count; ++n) {
        const unsigned index = ((state >> 8) + n) % PULSE_CAPACITY;
        const unsigned source = pulse_origin(ages, hues, index);
        const unsigned age = ages[index];
        if (mode != 0) {
            const unsigned elapsed = age - wave_arrival(source, slot, mode, age);
            if (elapsed < WAVE_MS && reactive_pulse[elapsed] > best) {
                best = reactive_pulse[elapsed];
                wave_hue = hues[index];
            }
        } else if (source == slot && age < LOCAL_MS) {
            const md_color hit = reaction_color(fixed, colorful, hues[index], brightness);
            const md_color sample = md_rgb_reaction_active(base, hit, (uint8_t)brightness, (uint16_t)age);
            const unsigned strength = distance(sample.r, base.r) + distance(sample.g, base.g) +
                                      distance(sample.b, base.b);
            if (strength > best) {
                best = strength;
                result = sample;
            }
        }
    }
    // A crossing uses the stronger existing envelope. No pulse resets, and
    // LEDs stay within the original brightness and color of a running pulse.
    if (mode != 0 && best != 0)
        return md_rgb_mix(base, reaction_color(fixed, colorful, wave_hue, brightness), (uint8_t)best);
    return result;
}
