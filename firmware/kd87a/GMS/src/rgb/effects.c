#include "medved.h"
#include "reactive_patterns.h"
/* Exact floor(product/5), for every RGB8 channel and level 0..5.
   1639/8192 = 1/5 + 3/40960; 4/5 + 1275*3/40960 < 1. */
static inline uint8_t brightness_channel(unsigned product) {
    return (uint8_t)((product * 1639u) >> 13);
}
static md_color scale(md_color c, unsigned n) {
    return (md_color){brightness_channel(c.r * n), brightness_channel(c.g * n),
                      brightness_channel(c.b * n)};
}
static md_color spectrum(unsigned angle) {
    angle %= 360;
    unsigned sector = angle / 60, t = (angle % 60) * 255 / 60;
    switch (sector) {
    case 0:
        return (md_color){255, (uint8_t)t, 0};
    case 1:
        return (md_color){(uint8_t)(255 - t), 255, 0};
    case 2:
        return (md_color){0, 255, (uint8_t)t};
    case 3:
        return (md_color){0, (uint8_t)(255 - t), 255};
    case 4:
        return (md_color){(uint8_t)t, 0, 255};
    default:
        return (md_color){255, 0, (uint8_t)(255 - t)};
    }
}
void md_device_render(const md_device *d, md_frame *f) {
    *f = (md_frame){.boot = d->boot,
                    .generation = d->generation,
                    .render_generation = d->render_generation,
                    .revision = d->profiles[d->selected].revision,
                    .target = MD_DEVICE_TARGET(d),
                    .profile = d->selected,
                    .count = MD_DEVICE_COUNT(d)};
    if (!md_device_lit(d))
        return;
    const md_profile *p = &d->profiles[d->selected];
    bool cross_prepared = false;
    unsigned rank[9]={0};
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
        const md_key_config *k = &p->keys[i];
        if (!(k->options & 1u))
            continue;
        unsigned r = rank[k->effect]++;
        md_color base = {0};
        if (k->effect == 0 || k->effect == 1 || k->effect == 3 || k->effect == 4 ||
            k->effect == 5) {
            uint16_t spatial=p->spatial_phase[i];
            base = md_basic_color(k, p->phase[i], (uint8_t)i, MD_DEVICE_COUNT(d), (uint8_t)r,
                                  p->members[k->effect], spatial);
        } else if (k->effect == 6) {
            uint16_t hue;
            unsigned level = md_stars_level(&p->stars, (uint8_t)i, &hue);
            base = k->palette[r % 3u];
            if (k->options & 2u) {
                base = spectrum(hue);
                base = (md_color){(uint8_t)(15u + md_div255(base.r * 240u)),
                                  (uint8_t)(15u + md_div255(base.g * 240u)),
                                  (uint8_t)(15u + md_div255(base.b * 240u))};
            }
            base = (md_color){(uint8_t)md_div255(base.r*level),(uint8_t)md_div255(base.g*level),(uint8_t)md_div255(base.b*level)};
        } else if (k->effect == 7)
            base = md_ripple_color(&p->ripple, (uint8_t)i);
        else if (k->effect == 2 || k->effect == 8)
            base = md_spatial_color(&p->spatial, (uint8_t)i, k->effect);
        base = scale(base, k->brightness);
        if (k->effect == 3 && k->brightness != 0)
            base = beta_rgb_reaction_render(p, base, i, false);
        if ((k->options & 8u) != 0 && k->overlay_brightness != 0) {
            if ((k->options & BETA_REACTION_MODE_MASK) == BETA_REACTION_CROSS) {
                if (!cross_prepared) {
                    beta_rgb_cross_prepare(p, f->colors, i);
                    cross_prepared = true;
                }
                base = beta_rgb_cross_color(k, base, f->colors[i]);
            } else {
                base = beta_rgb_reaction_render(p, base, i, true);
            }
        }
        f->colors[i] = base;
    }
}
