#include "medved_reactive_patterns.h"
#include "num_medved_geometry.h"
#include "reactive_distances.h"

enum {
    MODE_MASK = 96u,
    CROSS = 32u,
    HALF_PITCH = 95u,
    ARRIVAL_STEP_MS = 3u,
    WAVE_MS = 180u,
    LOCAL_MS = 720u,
    WAVE_LIFETIME = 67u * ARRIVAL_STEP_MS + WAVE_MS,
    SOURCE_SHIFT = 10u,
    AGE_MASK = (1u << SOURCE_SHIFT) - 1u,
    SOURCE_MASK = 31u,
    WAVE_FLAG = 1u << 15,
    CAPACITY = MD_RGB_POINTS + MD_REACTION_EXTRA_PULSES,
};
_Static_assert(sizeof(md_reaction_pulse) == 4 && MD_PROFILES == 1,
               "NUM pulses reuse the single active profile and USB cache");
_Static_assert(MD_RGB_POINTS <= SOURCE_MASK + 1u && LOCAL_MS <= AGE_MASK &&
               WAVE_LIFETIME <= AGE_MASK && CAPACITY < 256u, "Pulse state exceeds its fields");
_Static_assert(sizeof(reactive_distances) == MD_RGB_POINTS * (MD_RGB_POINTS - 1u) / 2u,
               "Reactive geometry must match the NUM board");
_Static_assert(sizeof(reactive_pulse) == WAVE_MS + 1u, "Incomplete wave envelope");

#define PULSE_AT(primary, extra, index) \
    ((index) < MD_RGB_POINTS ? &(primary)[index] : &(extra)[(index) - MD_RGB_POINTS])

static unsigned fifo_index(unsigned head, unsigned offset)
{
    const unsigned index = head + offset;
    return index < CAPACITY ? index : index - CAPACITY;
}

static void pulse_push(md_reaction_pulse *primary, md_reaction_pulse *extra, uint16_t *fifo,
                       unsigned slot, uint16_t hue, bool wave)
{
    const unsigned count = *fifo & 255u;
    if (count == CAPACITY) return; // Preserve every running pulse.
    const unsigned index = fifo_index(*fifo >> 8, count);
    *PULSE_AT(primary, extra, index) = (md_reaction_pulse){
        (uint16_t)((slot << SOURCE_SHIFT) | (wave ? WAVE_FLAG : 0)), hue};
    ++*fifo;
}

static void pulse_tick(md_reaction_pulse *primary, md_reaction_pulse *extra,
                       uint16_t *fifo, uint32_t delta)
{
    unsigned count = *fifo & 255u;
    if (count == 0) return;
    unsigned head = *fifo >> 8;
    // The object validator permits one active overlay shape per profile.
    const unsigned span = (PULSE_AT(primary, extra, head)->state & WAVE_FLAG) != 0 ?
        WAVE_LIFETIME : LOCAL_MS;
    while (count != 0) {
        const unsigned age = PULSE_AT(primary, extra, head)->state & AGE_MASK;
        if (delta < span - age) break;
        head = fifo_index(head, 1);
        --count;
    }
    for (unsigned n = 0; n < count; ++n) {
        const unsigned index = fifo_index(head, n);
        PULSE_AT(primary, extra, index)->state += (uint16_t)delta;
    }
    *fifo = (uint16_t)((head << 8) | count);
}

void beta_rgb_reaction_reset(md_device *d, unsigned layers)
{
    if ((layers & MD_REACTION_BASE) != 0) d->pulse_state[0] = 0;
    if ((layers & MD_REACTION_OVERLAY) != 0) d->pulse_state[1] = 0;
}

void beta_rgb_reaction_tick(md_device *d, uint32_t delta)
{
    md_profile *p = &d->profiles[d->selected];
    pulse_tick(p->hit_pulses, d->extra_hit_pulses, &d->pulse_state[0], delta);
    pulse_tick(p->overlay_pulses, d->extra_overlay_pulses, &d->pulse_state[1], delta);
}

static unsigned distance(unsigned a, unsigned b)
{
    return a > b ? a - b : b - a;
}

static bool cross_reaches(md_rgb_point a, md_rgb_point b)
{
    return distance(a.x, b.x) <= HALF_PITCH || distance(a.y, b.y) <= HALF_PITCH;
}

static unsigned travel(unsigned first, unsigned second)
{
    if (first == second) return 0;
    if (first > second) { const unsigned swap = first; first = second; second = swap; }
    const unsigned at = first * (2u * MD_RGB_POINTS - first - 1u) / 2u + second - first - 1u;
    return reactive_distances[at] * ARRIVAL_STEP_MS;
}

static uint16_t next_hue(uint16_t *cursor)
{
    unsigned next = *cursor + 13751u;
    if (next >= 36000u) next -= 36000u;
    return *cursor = (uint16_t)next;
}

static bool wave_needs_hue(const md_profile *p, unsigned slot, unsigned mode)
{
    const md_rgb_point origin = num_medved_geometry.points[slot];
    for (unsigned i = 0; i < MD_RGB_POINTS; ++i) {
        const md_key_config *key = &p->keys[i];
        if ((key->options & (MODE_MASK | 25u)) == (mode | 25u) && key->overlay_brightness != 0 &&
            (mode != CROSS || cross_reaches(origin, num_medved_geometry.points[i])))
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
        pulse_push(p->hit_pulses, d->extra_hit_pulses, &d->pulse_state[0], slot, hue, false);
    }
    if ((key->options & 8u) == 0) return;
    const unsigned mode = key->options & MODE_MASK;
    const bool spatial = mode != 0 && d->geometry == &num_medved_geometry;
    const bool colorful = (key->options & 16u) != 0 || (spatial && wave_needs_hue(p, slot, mode));
    const uint16_t hue = colorful ? next_hue(&p->overlay_cursor) : 0;
    pulse_push(p->overlay_pulses, d->extra_overlay_pulses, &d->pulse_state[1], slot, hue, mode != 0);
}

static md_color reaction_color(md_color fixed, bool colorful, uint16_t hue, unsigned brightness)
{
    const md_color c = colorful ? md_rgb_hsv_fine(hue, 94) : fixed;
    const unsigned scale = brightness * 1639u;
    return (md_color){(uint8_t)((c.r * scale) >> 13), (uint8_t)((c.g * scale) >> 13),
                      (uint8_t)((c.b * scale) >> 13)};
}

md_color beta_rgb_reaction_render(const md_device *d, md_color base, unsigned slot, bool overlay)
{
    const unsigned fifo = d->pulse_state[overlay ? 1u : 0u];
    const unsigned count = fifo & 255u;
    if (count == 0) return base;
    const md_profile *p = &d->profiles[d->selected];
    const md_reaction_pulse *primary = overlay ? p->overlay_pulses : p->hit_pulses;
    const md_reaction_pulse *extra = overlay ? d->extra_overlay_pulses : d->extra_hit_pulses;
    const md_key_config *key = &p->keys[slot];
    const unsigned mode = overlay ? key->options & MODE_MASK : 0;
    const unsigned brightness = overlay ? key->overlay_brightness : key->brightness;
    const md_color fixed = overlay ? key->overlay : key->reaction;
    const bool colorful = (key->options & (overlay ? 16u : 4u)) != 0;
    unsigned best = 0;
    uint16_t wave_hue = 0;
    md_color result = base;
    for (unsigned n = 0; n < count; ++n) {
        const unsigned index = fifo_index(fifo >> 8, n);
        const md_reaction_pulse *pulse = PULSE_AT(primary, extra, index);
        const unsigned source = (pulse->state >> SOURCE_SHIFT) & SOURCE_MASK;
        const unsigned age = pulse->state & AGE_MASK;
        if (mode != 0) {
            if (source != slot && (d->geometry != &num_medved_geometry ||
                (mode == CROSS && !cross_reaches(num_medved_geometry.points[source],
                                                num_medved_geometry.points[slot]))))
                continue;
            const unsigned elapsed = age - travel(source, slot);
            if (elapsed < WAVE_MS && reactive_pulse[elapsed] > best) {
                best = reactive_pulse[elapsed];
                wave_hue = pulse->hue;
            }
        } else if (source == slot) {
            const md_color hit = reaction_color(fixed, colorful, pulse->hue, brightness);
            const md_color sample = md_rgb_reaction_active(base, hit, (uint8_t)brightness, (uint16_t)age);
            const unsigned strength = distance(sample.r, base.r) + distance(sample.g, base.g) +
                                      distance(sample.b, base.b);
            if (strength > best) {
                best = strength;
                result = sample;
            }
        }
    }
    // Keep the stronger envelope at a crossing without adding brightness.
    if (mode != 0 && best != 0)
        return md_rgb_mix(base, reaction_color(fixed, colorful, wave_hue, brightness), (uint8_t)best);
    return result;
}
