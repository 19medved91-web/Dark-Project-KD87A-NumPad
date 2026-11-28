#include "medved.h"
#include "num_medved_geometry.h"
#include "reactive_distances.h"

enum {
    MODE_MASK = 96u,
    CROSS = 32u,
    HALF_PITCH = 95u,
    ARRIVAL_STEP_MS = 3u,
    WAVE_PULSE_MS = 180u,
    WAVE_LIFETIME_MS = REACTIVE_MAX_DISTANCE * ARRIVAL_STEP_MS + WAVE_PULSE_MS,
    LOCAL_LIFETIME_MS = 720u,
    CLOCK_MASK = 0x07ffu,
    BASE = 0x0800u,
    OVERLAY = 0x1000u,
    BASE_HUE = 0x2000u,
    OVERLAY_HUE = 0x4000u,
};
_Static_assert(sizeof(reactive_distances) == MD_RGB_POINTS * (MD_RGB_POINTS - 1u) / 2u &&
               sizeof(reactive_pulse) == WAVE_PULSE_MS + 1u,
               "Reactive tables must match NUM geometry and pulse duration");
_Static_assert(WAVE_LIFETIME_MS <= LOCAL_LIFETIME_MS && 2u * LOCAL_LIFETIME_MS <= CLOCK_MASK,
               "Reaction clock must distinguish live and expired taps across wrap");

static uint16_t hue_next(unsigned hue)
{
    hue += 13751u;
    if (hue >= 36000u) hue -= 36000u;
    return (uint16_t)hue;
}

static unsigned event_tag(const md_reaction_event *event)
{
    return event->tag[0] | (unsigned)event->tag[1] << 8;
}

static unsigned advance_slot(unsigned at)
{
    return at + 1u == MD_REACTION_CAPACITY ? 0u : at + 1u;
}

static unsigned event_age(const md_reactions *history, unsigned tag)
{
    return (history->clock - tag) & CLOCK_MASK;
}

void beta_rgb_reaction_reset(md_profile *p)
{
    md_reactions *history = &p->reactions;
    history->clock = history->head = history->count = 0;
    history->base_hue = p->hit_cursor;
    history->overlay_hue = p->overlay_cursor;
}

void beta_rgb_reaction_tick(md_profile *p, uint32_t delta)
{
    md_reactions *history = &p->reactions;
    if (!history->count) return;
    if (delta >= LOCAL_LIFETIME_MS) {
        beta_rgb_reaction_reset(p);
        return;
    }
    history->clock = (uint16_t)((history->clock + delta) & CLOCK_MASK);
    while (history->count) {
        const md_reaction_event *event = &history->events[history->head];
        const unsigned tag = event_tag(event);
        const unsigned mode = p->keys[event->slot].options & MODE_MASK;
        const unsigned lifetime = (tag & BASE) || !mode ? LOCAL_LIFETIME_MS : WAVE_LIFETIME_MS;
        if (event_age(history, tag) < lifetime) break;
        /* Retain the palette position immediately before the oldest live tap. */
        if (tag & BASE_HUE) history->base_hue = hue_next(history->base_hue);
        if (tag & OVERLAY_HUE) history->overlay_hue = hue_next(history->overlay_hue);
        history->head = (uint8_t)advance_slot(history->head);
        --history->count;
    }
}

static unsigned travel(unsigned first, unsigned second)
{
    if (first == second) return 0;
    if (first > second) {
        const unsigned swap = first;
        first = second;
        second = swap;
    }
    const unsigned at = first * (2u * MD_RGB_POINTS - first - 1u) / 2u + second - first - 1u;
    return reactive_distances[at] * ARRIVAL_STEP_MS;
}

static bool across(md_rgb_point origin, md_rgb_point target)
{
    const unsigned dx = origin.x > target.x ? origin.x - target.x : target.x - origin.x;
    const unsigned dy = origin.y > target.y ? origin.y - target.y : target.y - origin.y;
    return dx <= HALF_PITCH || dy <= HALF_PITCH;
}

static bool needs_overlay_hue(const md_profile *p, const md_rgb_geometry *g, unsigned slot, unsigned mode)
{
    if (p->keys[slot].options & 16u) return true;
    if (!mode) return false;
    for (unsigned i = 0; i < MD_RGB_POINTS; ++i) {
        const md_key_config *key = &p->keys[i];
        if ((key->options & (MODE_MASK | 25u)) == (mode | 25u) && key->overlay_brightness &&
            (mode != CROSS || across(g->points[slot], g->points[i])))
            return true;
    }
    return false;
}

void beta_rgb_reaction_key(md_device *d, uint8_t slot)
{
    md_profile *p = &d->profiles[d->selected];
    md_reactions *history = &p->reactions;
    const md_key_config *key = &p->keys[slot];
    const unsigned mode = key->options & MODE_MASK;
    unsigned tag = key->effect == 3 ? BASE : 0;
    if ((key->options & 8u) && (!mode || d->geometry == &num_medved_geometry)) tag |= OVERLAY;
    /* Preserve existing pulses at saturation. A new press cannot evict one. */
    if (!tag || history->count == MD_REACTION_CAPACITY) return;
    if ((tag & BASE) && (key->options & 4u)) {
        p->hit_cursor = hue_next(p->hit_cursor);
        tag |= BASE_HUE;
    }
    if ((tag & OVERLAY) && needs_overlay_hue(p, d->geometry, slot, mode)) {
        p->overlay_cursor = hue_next(p->overlay_cursor);
        tag |= OVERLAY_HUE;
    }
    unsigned tail = history->head + history->count;
    if (tail >= MD_REACTION_CAPACITY) tail -= MD_REACTION_CAPACITY;
    md_reaction_event *event = &history->events[tail];
    tag |= history->clock;
    event->tag[0] = (uint8_t)tag;
    event->tag[1] = (uint8_t)(tag >> 8);
    event->slot = slot;
    ++history->count;
}

static md_color scale(md_color color, unsigned level)
{
    return (md_color){(uint8_t)((color.r * level * 1639u) >> 13),
                      (uint8_t)((color.g * level * 1639u) >> 13),
                      (uint8_t)((color.b * level * 1639u) >> 13)};
}

static void render_wave(const md_profile *p, const md_rgb_geometry *g, md_color *colors,
                        unsigned source, unsigned mode, unsigned age, uint16_t hue)
{
    const md_rgb_point origin = g->points[source];
    md_color rainbow = {0};
    bool hue_ready = false;
    for (unsigned i = 0; i < MD_RGB_POINTS; ++i) {
        const md_key_config *key = &p->keys[i];
        if ((key->options & (MODE_MASK | 9u)) != (mode | 9u) || !key->overlay_brightness) continue;
        const unsigned pulse_age = age - travel(source, i);
        if (pulse_age >= WAVE_PULSE_MS || !reactive_pulse[pulse_age] ||
            (mode == CROSS && !across(origin, g->points[i]))) continue;
        md_color hit = key->overlay;
        if (key->options & 16u) {
            if (!hue_ready) {
                rainbow = md_rgb_hsv_fine(hue, 94);
                hue_ready = true;
            }
            hit = rainbow;
        }
        colors[i] = md_rgb_mix(colors[i], scale(hit, key->overlay_brightness), reactive_pulse[pulse_age]);
    }
}

void beta_rgb_reaction_render(const md_profile *p, const md_rgb_geometry *g, md_color *colors)
{
    const md_reactions *history = &p->reactions;
    if (!history->count) return;
    /* Base first, overlay second. Within a layer, newer taps blend over older ones. */
    for (unsigned layer = BASE; layer <= OVERLAY; layer <<= 1) {
        const bool base = layer == BASE;
        const unsigned hue_bit = base ? BASE_HUE : OVERLAY_HUE;
        uint16_t hue = base ? history->base_hue : history->overlay_hue;
        unsigned at = history->head;
        for (unsigned n = 0; n < history->count; ++n, at = advance_slot(at)) {
            const md_reaction_event *event = &history->events[at];
            const unsigned tag = event_tag(event);
            if (!(tag & layer)) continue;
            if (tag & hue_bit) hue = hue_next(hue);
            const unsigned age = event_age(history, tag);
            const unsigned slot = event->slot;
            const md_key_config *key = &p->keys[slot];
            const unsigned mode = key->options & MODE_MASK;
            if (!base && mode) {
                if (age < WAVE_LIFETIME_MS) render_wave(p, g, colors, slot, mode, age, hue);
                continue;
            }
            const unsigned level = base ? key->brightness : key->overlay_brightness;
            if (age >= LOCAL_LIFETIME_MS || !level || !(key->options & 1u)) continue;
            const md_color hit = (tag & hue_bit) ? md_rgb_hsv_fine(hue, 94) : (base ? key->reaction : key->overlay);
            colors[slot] = md_rgb_reaction_active(colors[slot], scale(hit, level), level, (uint16_t)age);
        }
    }
}
