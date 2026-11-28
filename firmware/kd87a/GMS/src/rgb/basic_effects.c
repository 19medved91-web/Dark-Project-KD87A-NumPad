#include "medved.h"
/* Exact floor(n/100) with the original rounding term.
   5243/524288 = 1/100 + 12/52428800; 99/100 + 25550*12/52428800 < 1. */
static inline uint8_t percent_channel(unsigned n) {
    return (uint8_t)((n * 5243u) >> 19);
}
static md_color scale(md_color c, unsigned value) {
    return (md_color){percent_channel(c.r * value + 50u),
                      percent_channel(c.g * value + 50u),
                      percent_channel(c.b * value + 50u)};
}
md_color md_basic_color(const md_key_config *k, uint32_t phase, uint8_t index, uint8_t count,
                        uint8_t rank, uint8_t members, uint16_t spatial) {
    unsigned period = md_rgb_period(k->effect, k->speed);
    if (!period || !count || index >= count || spatial > 10000)
        return (md_color){0};
    unsigned order = k->direction == 2 ? count - 1u - index : index;
    unsigned palette = (k->effect == 0 || k->effect == 3) ? 0 : order % 3u;
    md_color base = k->palette[palette];
    if (k->options & 2u) {
        unsigned hue = k->effect == 5 ? order * 36000u / count
                       : members      ? rank * 36000u / members
                                      : 0;
        base = md_rgb_hsv_fine((uint16_t)hue, 94);
    }
    if (phase >= period) phase %= period;
    if (k->effect == 1 || k->effect == 4) {
        unsigned span = period * 58u / 100u;
        // Normalized phase and this offset are both below period.
        phase += (spatial * span + 5000u) / 10000u;
        if (phase >= period)
            phase -= period;
    }
    if (k->effect == 4) {
        static const md_color colors[8] = {{255, 38, 56},  {255, 122, 24}, {255, 213, 31},
                                           {98, 228, 58},  {50, 216, 231}, {37, 130, 255},
                                           {116, 77, 255}, {234, 46, 184}};
        unsigned t = phase * 8u, segment = t / period;
        return md_rgb_mix(colors[segment], colors[(segment + 1u) % 8u],
                          (uint8_t)((t % period * 255u + period / 2u) / period));
    }
    if (k->effect == 1) {
        unsigned low = 20u + 9u * k->brightness;
        unsigned t = phase * 2u, triangle = t < period ? period - t : t - period;
        unsigned alpha = low + ((100u - low) * triangle + period / 2u) / period;
        base = scale(base, alpha);
    } else if (k->effect == 5) {
        unsigned t = phase * 2u;
        uint8_t level =
            t < period
                ? md_rgb_ease_in_out((uint16_t)t, (uint16_t)period)
                : (uint8_t)(255u - md_rgb_ease_in_out((uint16_t)(t - period), (uint16_t)period));
        base = md_rgb_mix((md_color){0},base,level);
    } else if (k->effect == 3)
        base = scale(base, 20u + 9u * k->brightness);
    return base;
}
