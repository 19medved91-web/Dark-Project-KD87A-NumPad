#include "medved.h"
#define TRANSITION_MS 550u
static bool member(const uint8_t *mask, unsigned slot) {
    return (mask[slot / 8u] & (1u << (slot % 8u))) != 0;
}
static void set(uint8_t *mask, unsigned slot, bool value) {
    uint8_t bit = (uint8_t)(1u << (slot % 8u));
    if (value)
        mask[slot / 8u] |= bit;
    else
        mask[slot / 8u] &= (uint8_t)~bit;
}
static bool same(md_color a, md_color b) { return a.r == b.r && a.g == b.g && a.b == b.b; }
static uint32_t random_next(md_ripple *s) {
    uint32_t v = s->random;
    v ^= v << 13;
    v ^= v >> 17;
    v ^= v << 5;
    s->random = v;
    return v;
}
void md_ripple_speed(md_ripple *s, uint8_t speed) {
    if (speed < 1 || speed > 6)
        return;
    unsigned interval = 260u + (6u - speed) * 120u;
    if (s->interval && !s->initial_wait)
        s->elapsed = (uint16_t)(s->elapsed * interval / s->interval);
    s->interval = (uint16_t)interval;
}
void md_ripple_start(md_ripple *s, uint8_t count, uint32_t seed, uint8_t speed) {
    *s = (md_ripple){.random = seed ? seed : 0x7269706cu, .count = count, .initial_wait = true};
    md_ripple_speed(s, speed);
}
md_color md_ripple_color(const md_ripple *s, uint8_t slot) {
    if (slot >= s->count || !member(s->eligible, slot))
        return (md_color){0, 0, 0};
    return md_rgb_mix(s->from[slot], s->to[slot], md_rgb_ease(s->age[slot], TRANSITION_MS));
}
static void retarget(md_ripple *s, unsigned slot, md_color color) {
    if (same(color, s->to[slot]))
        return; /* Same target must not slow an existing fade. */
    s->from[slot] = md_ripple_color(s, (uint8_t)slot);
    s->to[slot] = color;
    s->age[slot] = 0;
}
void md_ripple_configure_slot(md_ripple *s, uint8_t slot, const md_key_config *previous,
                              const md_key_config *next, uint8_t rank) {
    if (slot >= s->count)
        return;
    bool was = member(s->eligible, slot);
    bool active = next->effect == 7 && (next->options & 1u);
    if (!active) {
        if (was)
            s->pool--;
        set(s->eligible, slot, false);
        set(s->palette_slot, slot, false);
        s->from[slot] = s->to[slot] = (md_color){0, 0, 0};
        s->age[slot] = 0;
        if (!s->pool) {
            s->initial_wait = true;
            s->elapsed = 0;
        }
        return;
    }
    if (!was) {
        if (!s->pool) {
            s->initial_wait = true;
            s->elapsed = 0;
        }
        s->pool++;
        set(s->eligible, slot, true);
        set(s->palette_slot, slot, (rank % 2u) != 0);
        md_color color = next->options & 2u ? md_rgb_hsv((uint16_t)(random_next(s) % 360u), 92)
                                            : next->palette[rank % 2u];
        s->from[slot] = s->to[slot] = color;
        s->age[slot] = TRANSITION_MS;
        return;
    }
    if (next->options & 2u) {
        if (previous && (previous->options & 2u))
            return;
        retarget(s, slot, md_rgb_hsv((uint16_t)(random_next(s) % 360u), 92));
    } else
        retarget(s, slot, next->palette[member(s->palette_slot, slot) ? 1 : 0]);
}
static void advance(md_ripple *s, unsigned elapsed) {
    for (unsigned i = 0; i < s->count; i++)
        if (member(s->eligible, i)) {
            unsigned remaining = TRANSITION_MS - s->age[i];
            s->age[i] = elapsed >= remaining ? TRANSITION_MS : (uint16_t)(s->age[i] + elapsed);
        }
}
static void batch(md_ripple *s, const md_key_config *keys) {
    uint8_t candidates[MD_RGB_POINTS];
    unsigned n = 0;
    for (unsigned i = 0; i < s->count; i++)
        if (member(s->eligible, i))
            candidates[n++] = (uint8_t)i;
    /* Discrete 0.01% steps in [22%,40%]. Partial Fisher-Yates, no biased random comparator. */
    unsigned amount = (n * (2200u + random_next(s) % 1801u) + 5000u) / 10000u;
    if (!amount)
        amount = 1;
    for (unsigned i = 0; i < amount; i++) {
        unsigned at = i + random_next(s) % (n - i);
        uint8_t slot = candidates[at];
        candidates[at] = candidates[i];
        candidates[i] = slot;
        const md_key_config *k = &keys[slot];
        md_color color;
        if (k->options & 2u)
            color = md_rgb_hsv((uint16_t)(random_next(s) % 360u), 92);
        else {
            bool second = !member(s->palette_slot, slot);
            set(s->palette_slot, slot, second);
            color = k->palette[second ? 1 : 0];
        }
        retarget(s, slot, color);
    }
}
void md_ripple_tick(md_ripple *s, const md_key_config *keys, uint32_t delta) {
    if (!s->pool || !delta)
        return;
    for (unsigned batches = 0; batches < 8; batches++) {
        unsigned duration = s->initial_wait ? 80u : s->interval;
        unsigned remaining = duration - s->elapsed;
        if (delta < remaining) {
            advance(s, delta);
            s->elapsed = (uint16_t)(s->elapsed + delta);
            return;
        }
        advance(s, remaining);
        delta -= remaining;
        s->elapsed = 0;
        s->initial_wait = false;
        batch(s, keys);
        if (!delta)
            return;
    }
    s->time_coalesced = true;
}
