#include "medved.h"
extern bool beta_rgb_reaction_pending(const md_profile *);
extern void beta_rgb_reaction_render(const md_profile *,const md_rgb_geometry *,md_color *);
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
    _Static_assert(MD_DEVICE_COUNT(d) == MD_RGB_POINTS, "KD renderer must cover every lamp");
    f->boot = d->boot;
    f->generation = d->generation;
    f->render_generation = d->render_generation;
    f->revision = d->profiles[d->selected].revision;
    f->target = MD_DEVICE_TARGET(d);
    f->profile = d->selected;
    f->count = MD_DEVICE_COUNT(d);
    if (!md_device_lit(d)) {
        for (unsigned i = 0; i < MD_RGB_POINTS; ++i) f->colors[i] = (md_color){0};
        return;
    }
    const md_profile *p = &d->profiles[d->selected];
    unsigned rank[9]={0};
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
        const md_key_config *k = &p->keys[i];
        if (!(k->options & 1u)) {
            f->colors[i] = (md_color){0};
            continue;
        }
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
        f->colors[i] = base;
    }
    if (beta_rgb_reaction_pending(p)) beta_rgb_reaction_render(p, d->geometry, f->colors);
}
