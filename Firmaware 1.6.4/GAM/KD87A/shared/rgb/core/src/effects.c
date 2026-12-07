#include "medved.h"
static md_color scale(md_color c, unsigned n, unsigned d) {
    return (md_color){(uint8_t)((c.r * n) / d), (uint8_t)((c.g * n) / d), (uint8_t)((c.b * n) / d)};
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
        base = scale(base, k->brightness, MD_RGB_BRIGHTNESS_MAX);
        if (k->effect == 3 && p->hit_age[i] < 720u) {
            md_color hit = (k->options & 4u) ? md_rgb_hsv_fine(p->hit_hue[i], 94) : k->reaction;
            hit = scale(hit, k->brightness, MD_RGB_BRIGHTNESS_MAX);
            base = md_rgb_reaction_active(base, hit, k->brightness, p->hit_age[i]);
        }
        if ((k->options & 8u) && k->overlay_brightness && p->overlay_age[i] < 720u) {
            md_color hit = (k->options & 16u) ? md_rgb_hsv_fine(p->overlay_hue[i], 94) : k->overlay;
            hit = scale(hit, k->overlay_brightness, MD_RGB_BRIGHTNESS_MAX);
            base = md_rgb_reaction_active(base, hit, k->overlay_brightness, p->overlay_age[i]);
        }
        f->colors[i] = base;
    }
}
