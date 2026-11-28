#include <stddef.h>
#include "medved.h"
#include "kd_board.h"
#include "reactive_distances.h"

enum {
    MODE_MASK = 96u,
    CROSS = 32u,
    ARRIVAL_STEP_MS = 3u,
    SPATIAL_PULSE_MS = 180u,
    LOCAL_PULSE_MS = 720u,
    WAVE_LIFETIME_MS = REACTIVE_MAX_DISTANCE * ARRIVAL_STEP_MS + SPATIAL_PULSE_MS,
    CLOCK_MASK = 0x0fffu,
    BASE = 0x1000u,
    OVERLAY = 0x2000u,
    SHAPE_SHIFT = 9u,
    SHAPE_MASK = MODE_MASK << SHAPE_SHIFT,
    REACTION_BYTES = 4u * MD_RGB_POINTS * sizeof(uint16_t),
    CAPACITY = (REACTION_BYTES - 4u) / 7u,
};

/* Reuse the four transient reaction arrays without changing md_profile's ABI.
   Each press owns one record, including the colors for both layers. */
typedef struct {
    uint8_t tag[2], slot, base_hue[2], overlay_hue[2];
} reaction_event;

typedef struct {
    uint8_t clock[2], head, count;
    reaction_event events[CAPACITY];
} reaction_history;

_Static_assert(offsetof(md_profile, overlay_age) == offsetof(md_profile, hit_age) + 170u &&
               offsetof(md_profile, hit_hue) == offsetof(md_profile, hit_age) + 340u &&
               offsetof(md_profile, overlay_hue) == offsetof(md_profile, hit_age) + 510u &&
               offsetof(md_profile, hit_cursor) == offsetof(md_profile, hit_age) + REACTION_BYTES &&
               sizeof(reaction_history) <= REACTION_BYTES && _Alignof(reaction_history) == 1 &&
               sizeof(reaction_event) == 7u,
               "Reaction history must fit the existing profile workspace");
_Static_assert(sizeof(reactive_distances) == MD_RGB_POINTS * (MD_RGB_POINTS - 1u) / 2u &&
               sizeof(reactive_cross_offsets) / sizeof(reactive_cross_offsets[0]) == MD_RGB_POINTS + 1u &&
               sizeof(reactive_pulse) == SPATIAL_PULSE_MS + 1u,
               "Reactive tables must match KD geometry and pulse duration");
_Static_assert(WAVE_LIFETIME_MS >= LOCAL_PULSE_MS && 2u * WAVE_LIFETIME_MS <= CLOCK_MASK,
               "Clock must distinguish live events from expired events after wrap");

static const reaction_history *history(const md_profile *p)
{
    return (const void *)((const uint8_t *)p + offsetof(md_profile, hit_age));
}

static unsigned next_slot(unsigned position)
{
    return position + 1u == CAPACITY ? 0u : position + 1u;
}

static unsigned elapsed(unsigned now, unsigned tag)
{
    return (now - tag) & CLOCK_MASK;
}

static unsigned lifetime(unsigned tag)
{
    return (tag & SHAPE_MASK) != 0 ? WAVE_LIFETIME_MS : LOCAL_PULSE_MS;
}

void beta_rgb_reaction_reset(md_profile *p)
{
    reaction_history *queue = (void *)((uint8_t *)p + offsetof(md_profile, hit_age));
    queue->head = queue->count = 0;
    md_put16(queue->clock, 0);
}

void beta_rgb_reaction_tick(md_profile *p, uint32_t delta)
{
    reaction_history *queue = (void *)((uint8_t *)p + offsetof(md_profile, hit_age));
    if (queue->count == 0) return;
    if (delta >= WAVE_LIFETIME_MS) {
        beta_rgb_reaction_reset(p);
        return;
    }
    const unsigned now = (md_get16(queue->clock) + delta) & CLOCK_MASK;
    md_put16(queue->clock, (uint16_t)now);
    while (queue->count != 0) {
        const unsigned tag = md_get16(queue->events[queue->head].tag);
        if (elapsed(now, tag) < lifetime(tag)) break;
        queue->head = (uint8_t)next_slot(queue->head);
        --queue->count;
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

typedef struct {
    const uint8_t *begin, *end;
} target_spans;

static target_spans wave_targets(unsigned source, unsigned mode)
{
    static const uint8_t all[] = {0, MD_RGB_POINTS};
    if (mode != CROSS) return (target_spans){all, all + sizeof(all)};
    return (target_spans){reactive_cross_bounds + reactive_cross_offsets[source],
                          reactive_cross_bounds + reactive_cross_offsets[source + 1u]};
}

static uint16_t next_hue(uint16_t *cursor)
{
    unsigned next = *cursor + 13751u;
    if (next >= 36000u) next -= 36000u;
    return *cursor = (uint16_t)next;
}

static uint16_t overlay_hue(md_profile *p, uint8_t slot, unsigned mode)
{
    if ((p->keys[slot].options & 16u) != 0) return next_hue(&p->overlay_cursor);
    if (mode == 0) return 0;
    const target_spans targets = wave_targets(slot, mode);
    for (const uint8_t *span = targets.begin; span != targets.end; span += 2) {
        for (unsigned i = span[0]; i < span[1]; ++i) {
            const md_key_config *key = &p->keys[i];
            if ((key->options & (MODE_MASK | 25u)) == (mode | 25u) && key->overlay_brightness)
                return next_hue(&p->overlay_cursor);
        }
    }
    return 0;
}

void beta_rgb_reaction_key(md_device *d, uint8_t slot)
{
    md_profile *p = &d->profiles[d->selected];
    const md_key_config *key = &p->keys[slot];
    unsigned flags = key->effect == 3 ? BASE : 0;
    const unsigned mode = key->options & MODE_MASK;
    if ((key->options & 8u) != 0 && (mode == 0 || d->geometry == &kd_board_geometry))
        flags |= OVERLAY | (mode << SHAPE_SHIFT);
    if (flags == 0) return;

    reaction_history *queue = (void *)((uint8_t *)p + offsetof(md_profile, hit_age));
    /* Preserve active events if the maximum number of concurrent taps is reached. */
    if (queue->count == CAPACITY) return;
    unsigned tail = queue->head + queue->count;
    if (tail >= CAPACITY) tail -= CAPACITY;
    reaction_event *event = &queue->events[tail];
    md_put16(event->tag, (uint16_t)(md_get16(queue->clock) | flags));
    event->slot = slot;
    md_put16(event->base_hue, (flags & BASE) && (key->options & 4u) ? next_hue(&p->hit_cursor) : 0);
    md_put16(event->overlay_hue, (flags & OVERLAY) ? overlay_hue(p, slot, mode) : 0);
    ++queue->count;
}

static md_color scale(md_color color, unsigned level)
{
    return (md_color){(uint8_t)((color.r * level * 1639u) >> 13),
                      (uint8_t)((color.g * level * 1639u) >> 13),
                      (uint8_t)((color.b * level * 1639u) >> 13)};
}

static void render_wave(const md_profile *p, md_color *colors,
                        const reaction_event *event, unsigned mode, unsigned age)
{
    const unsigned source = event->slot;
    const target_spans targets = wave_targets(source, mode);
    md_color rainbow = {0};
    bool hue_ready = false;
    for (const uint8_t *span = targets.begin; span != targets.end; span += 2) {
        for (unsigned i = span[0]; i < span[1]; ++i) {
            const md_key_config *key = &p->keys[i];
            if ((key->options & (MODE_MASK | 9u)) != (mode | 9u) || !key->overlay_brightness)
                continue;
            /* Unsigned subtraction excludes both future and already expired arrivals. */
            const unsigned pulse_age = age - travel(source, i);
            if (pulse_age >= SPATIAL_PULSE_MS || !reactive_pulse[pulse_age]) continue;
            md_color hit = key->overlay;
            if ((key->options & 16u) != 0) {
                if (!hue_ready) {
                    rainbow = md_rgb_hsv_fine(md_get16(event->overlay_hue), 94);
                    hue_ready = true;
                }
                hit = rainbow;
            }
            colors[i] = md_rgb_mix(colors[i], scale(hit, key->overlay_brightness), reactive_pulse[pulse_age]);
        }
    }
}

bool beta_rgb_reaction_pending(const md_profile *p)
{
    return history(p)->count != 0;
}

void beta_rgb_reaction_render(const md_profile *p, const md_rgb_geometry *geometry, md_color *colors)
{
    /* Spatial events are admitted only for kd_board_geometry in beta_rgb_reaction_key. */
    (void)geometry;
    const reaction_history *queue = history(p);
    const unsigned now = md_get16(queue->clock);
    /* Preserve the base/overlay order, and draw oldest to newest in each layer. */
    for (unsigned layer = BASE; layer <= OVERLAY; layer <<= 1) {
        unsigned at = queue->head;
        for (unsigned n = 0; n < queue->count; ++n, at = next_slot(at)) {
            const reaction_event *event = &queue->events[at];
            const unsigned tag = md_get16(event->tag);
            if ((tag & layer) == 0) continue;
            const unsigned age = elapsed(now, tag);
            const unsigned mode = (tag & SHAPE_MASK) >> SHAPE_SHIFT;
            if (layer == OVERLAY && mode != 0) {
                if (age < WAVE_LIFETIME_MS) render_wave(p, colors, event, mode, age);
                continue;
            }
            if (age >= LOCAL_PULSE_MS) continue;
            const unsigned slot = event->slot;
            const md_key_config *key = &p->keys[slot];
            const bool base = layer == BASE;
            const unsigned level = base ? key->brightness : key->overlay_brightness;
            if (!level || (key->options & 1u) == 0) continue;
            const md_color hit = (key->options & (base ? 4u : 16u)) != 0
                ? md_rgb_hsv_fine(md_get16(base ? event->base_hue : event->overlay_hue), 94)
                : (base ? key->reaction : key->overlay);
            colors[slot] = md_rgb_reaction_active(colors[slot], scale(hit, level), level, (uint16_t)age);
        }
    }
}
