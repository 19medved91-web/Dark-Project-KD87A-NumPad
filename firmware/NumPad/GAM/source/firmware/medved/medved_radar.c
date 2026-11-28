#include "medved.h"
static bool active(const md_key_config *key) { return key->effect == 2 && (key->options & 1u); }
static void paint(const md_radar *s, md_spatial_cells *cells, const md_rgb_geometry *g,
                  const md_key_config *keys) {
    if (!s->count || !s->started)
        return;
    unsigned minx = 4095, miny = 4095, maxx = 0, maxy = 0;
    for (unsigned i = 0; i < g->count; i++)
        if (active(&keys[i])) {
            md_rgb_point p = g->points[i];
            if (p.x < minx)
                minx = p.x;
            if (p.x > maxx)
                maxx = p.x;
            if (p.y < miny)
                miny = p.y;
            if (p.y > maxy)
                maxy = p.y;
        }
    unsigned angle = (27000u + s->view_phase * 36000u / s->period) % 36000u;
    for (unsigned i = 0; i < g->count; i++)
        if (active(&keys[i])) {
            const md_key_config *k = &keys[i];
            int x = 2 * (int)g->points[i].x - (int)(minx + maxx);
            int y = 2 * (int)g->points[i].y - (int)(miny + maxy);
            unsigned point = md_rgb_angle((int16_t)x, (int16_t)y);
            unsigned diff = k->direction == 2 ? (point + 36000u - angle) % 36000u
                                              : (angle + 36000u - point) % 36000u;
            md_color color = {0};
            if (diff <= 8200) {
                color = k->options & 2u
                            ? md_rgb_hsv(
                                  (uint16_t)(((angle + 36000u - diff * 55u / 100u) % 36000u + 50u) /
                                             100u),
                                  94)
                            : k->palette[diff <= 1800 ? 0 : 1];
                unsigned level = diff <= 1800   ? 10000u
                                 : diff <= 4800 ? 9000u
                                                : (20u + 9u * k->brightness) * 72u;
                color = (md_color){(uint8_t)((color.r * level + 5000u) / 10000u),
                                   (uint8_t)((color.g * level + 5000u) / 10000u),
                                   (uint8_t)((color.b * level + 5000u) / 10000u)};
            }
            (void)md_spatial_target(cells, (uint8_t)i, 2, color);
        }
}
void md_radar_configure(md_radar *s, md_spatial_cells *cells, const md_rgb_geometry *g,
                        const md_key_config *keys, bool rebuild) {
    unsigned n = 0, first = 0;
    for (unsigned i = 0; i < g->count; i++)
        if (active(&keys[i])) {
            if (!n)
                first = i;
            n++;
        }
    if (!n) {
        *s = (md_radar){0};
        return;
    }
    unsigned period = 14000u - (keys[first].speed - 1u) * 1400u;
    uint8_t direction = keys[first].direction;
    if (rebuild || !s->count)
        *s = (md_radar){.period = (uint16_t)period};
    else {
        s->phase = (uint16_t)(s->phase * period / s->period);
        s->view_phase = (uint16_t)(s->view_phase * period / s->period);
        if (s->started && direction != s->direction)
            s->phase = (uint16_t)((s->view_phase + period + (direction == 2 ? period - 70u : 70u)) %
                                  period);
    }
    s->period = (uint16_t)period;
    s->direction = direction;
    s->count = (uint8_t)n;
    paint(s, cells, g, keys);
}
void md_radar_tick(md_radar *s, md_spatial_cells *cells, const md_rgb_geometry *g,
                   const md_key_config *keys, uint32_t delta) {
    if (!s->count || !delta)
        return;
    for (unsigned transitions = 0; transitions < 8; transitions++) {
        unsigned left = 70u - s->elapsed;
        if (delta < left) {
            md_spatial_advance(cells, 2, delta);
            s->elapsed += (uint8_t)delta;
            return;
        }
        md_spatial_advance(cells, 2, left);
        delta -= left;
        s->elapsed = 0;
        s->started = true;
        s->view_phase = s->phase;
        paint(s, cells, g, keys);
        s->phase = (uint16_t)((s->phase + s->period + (s->direction == 2 ? s->period - 70u : 70u)) %
                              s->period);
        if (!delta)
            return;
    }
    s->time_coalesced = true;
}
