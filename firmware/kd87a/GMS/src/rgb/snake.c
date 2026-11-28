#include "medved.h"
uint8_t md_snake_slot(const md_snake *s, uint8_t position) {
    if (!s->count || position >= s->count)
        return UINT8_MAX;
    unsigned index = s->direction >= 2 ? s->count - 1u - position : position;
    return s->paths[s->direction & 1u][index];
}
static void paint(const md_snake *s, md_spatial_cells *cells, const md_key_config *keys) {
    if (!s->count || !s->started)
        return;
    for (unsigned position = 0; position < s->count; position++) {
        unsigned slot = md_snake_slot(s, (uint8_t)position);
        unsigned tail = (s->head + s->count - position) % s->count;
        md_color color = {0};
        const md_key_config *k = &keys[slot];
        if (tail < 7) {
            color = k->options & 2u
                        ? md_rgb_hsv((uint16_t)((position * 360u + s->count / 2u) / s->count), 94)
                        : k->palette[tail % 3u];
            unsigned level = 10000;
            if (tail >= 3) {
                /* Premultiplied illuminated border from the approved CC shader;
                 * UI background/grey unlit key outlines are not LED light. */
                static const uint8_t base[4] = {35, 20, 10, 5}, gain[4] = {58, 45, 24, 10},
                                     opacity[4] = {72, 42, 28, 16};
                unsigned i = tail - 3;
                level = (base[i] + (gain[i] * k->brightness +2u) / 5u) * opacity[i];
            }
            color = (md_color){(uint8_t)((color.r * level + 5000u) / 10000u),
                               (uint8_t)((color.g * level + 5000u) / 10000u),
                               (uint8_t)((color.b * level + 5000u) / 10000u)};
        }
        (void)md_spatial_target(cells, (uint8_t)slot, 8, color);
    }
}
void md_snake_configure(md_snake *s, md_spatial_cells *cells, const md_rgb_geometry *g,
                        const md_key_config *keys, bool rebuild) {
    if (rebuild || !s->count) {
        *s = (md_snake){0};
        uint8_t mask[MD_RGB_MASK_BYTES] = {0};
        for (unsigned i = 0; i < g->count; i++)
            if (keys[i].effect == 8 && (keys[i].options & 1u))
                mask[i / 8u] |= (uint8_t)(1u << (i % 8u));
        s->count = md_rgb_path(g, mask, false, s->paths[0]);
        if (!s->count)
            return;
        (void)md_rgb_path(g, mask, true, s->paths[1]);
        s->controller = s->paths[0][0];
        s->direction = keys[s->controller].direction;
    }
    uint8_t direction = keys[s->controller].direction;
    if (s->direction != direction) {
        uint8_t held = md_snake_slot(s, s->head);
        s->direction = direction;
        for (unsigned i = 0; i < s->count; i++)
            if (md_snake_slot(s, (uint8_t)i) == held) {
                s->head = (uint8_t)i;
                break;
            }
    }
    unsigned interval = 155u + (6u - keys[s->controller].speed) * 55u;
    if (s->interval && s->started)
        s->elapsed = (uint16_t)(s->elapsed * interval / s->interval);
    s->interval = (uint16_t)interval;
    paint(s, cells, keys);
}
void md_snake_tick(md_snake *s, md_spatial_cells *cells, const md_key_config *keys,
                   uint32_t delta) {
    if (!s->count || !delta)
        return;
    for (unsigned steps = 0; steps < 8; steps++) {
        unsigned left = (s->started ? s->interval : 80u) - s->elapsed;
        if (delta < left) {
            md_spatial_advance(cells, 8, delta);
            s->elapsed = (uint16_t)(s->elapsed + delta);
            return;
        }
        md_spatial_advance(cells, 8, left);
        delta -= left;
        s->elapsed = 0;
        if (s->started)
            s->head = (uint8_t)((s->head + 1u) % s->count);
        else
            s->started = true;
        paint(s, cells, keys);
        if (!delta)
            return;
    }
    s->time_coalesced = true;
}
