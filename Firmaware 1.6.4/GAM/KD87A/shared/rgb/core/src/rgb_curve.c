#include "medved_rgb.h"
static uint8_t sample(const uint8_t [65],uint16_t,uint16_t,bool);
uint8_t md_rgb_ease(uint16_t elapsed, uint16_t duration) {
    /* CSS ease(.25,.1,.25,1), sampled uniformly in time. */
    static const uint8_t curve[65] = {
        0,   2,   4,   8,   12,  16,  22,  28,  35,  42,  51,  59,  68,  77,  86,  95,  104,
        113, 121, 129, 137, 144, 152, 158, 165, 171, 176, 182, 187, 192, 196, 201, 205, 208,
        212, 216, 219, 222, 225, 227, 230, 232, 234, 237, 238, 240, 242, 243, 245, 246, 247,
        249, 250, 251, 251, 252, 253, 253, 254, 254, 254, 255, 255, 255, 255};
    return sample(curve,elapsed,duration,false);
}
md_color md_rgb_mix(md_color from, md_color to, uint8_t weight) {
    unsigned w = weight;
    return (md_color){(uint8_t)(md_div255(from.r * (255u - w) + to.r * w + 127u)),
                      (uint8_t)(md_div255(from.g * (255u - w) + to.g * w + 127u)),
                      (uint8_t)(md_div255(from.b * (255u - w) + to.b * w + 127u))};
}
md_color md_rgb_hsv(uint16_t degrees,uint8_t saturation_percent) {
    return md_rgb_hsv_fine((uint16_t)((degrees%360u)*100u),saturation_percent);
}
__attribute__((noinline)) static uint8_t sample(const uint8_t table[65], uint16_t elapsed, uint16_t duration,bool rounded) {
    if (elapsed >= duration)
        return 255;
    unsigned scaled = elapsed * 64u, i = scaled / duration, f = scaled % duration;
    return (uint8_t)((table[i] * (duration - f) + table[i + 1u] * f + (rounded?duration/2u:0u)) / duration);
}
uint8_t md_rgb_ease_out(uint16_t elapsed, uint16_t duration) {
    /* CSS cubic-bezier(0, 0, 0.58, 1), uniform time samples. */
    static const uint8_t table[65] = {
        0,   7,   13,  20,  26,  32,  38,  45,  51,  57,  62,  68,  74,  80,  85,  91,  96,
        102, 107, 112, 118, 123, 128, 133, 138, 143, 147, 152, 157, 161, 166, 170, 175, 179,
        183, 187, 191, 195, 199, 202, 206, 210, 213, 216, 219, 223, 226, 228, 231, 234, 236,
        239, 241, 243, 245, 247, 248, 250, 251, 252, 253, 254, 255, 255, 255};
    return sample(table, elapsed, duration,true);
}
uint8_t md_rgb_ease_in_out(uint16_t elapsed, uint16_t duration) {
    /* CSS cubic-bezier(0.42, 0, 0.58, 1), uniform time samples. */
    static const uint8_t table[65] = {
        0,   0,   0,   1,   2,   3,   4,   6,   8,   10,  13,  15,  18,  21,  25,  29,  33,
        37,  42,  47,  52,  57,  63,  69,  75,  81,  87,  94,  100, 107, 114, 121, 128, 134,
        141, 148, 155, 161, 168, 174, 180, 186, 192, 198, 203, 208, 213, 218, 222, 226, 230,
        234, 237, 240, 242, 245, 247, 249, 251, 252, 253, 254, 255, 255, 255};
    return sample(table, elapsed, duration,true);
}
uint16_t md_rgb_period(uint8_t effect, uint8_t speed) {
    if (speed < 1 || speed > 6)
        return 0;
    return (uint16_t)((effect==5?180u:250u)*(35u-3u*speed));
}
md_color md_rgb_reaction_active(md_color current, md_color hit, uint8_t brightness, uint16_t age) {
    uint8_t white = (uint8_t)(51u * brightness);
    if (age < 252)
        return md_rgb_mix((md_color){white, white, white}, hit, md_rgb_ease_out(age, 252));
    return md_rgb_mix(hit, current, md_rgb_ease_out((uint16_t)(age - 252u), 468));
}
md_color md_rgb_reaction(md_color current,md_color hit,uint8_t brightness,uint16_t age){
    return age>=720u?current:md_rgb_reaction_active(current,hit,brightness,age);
}
uint16_t md_rgb_spatial_phase(uint16_t value, uint16_t low, uint16_t high, bool forward) {
    if (high <= low)
        return 0;
    unsigned span = high - low, position = value <= low ? 0 : value >= high ? span : value - low;
    /* A positive clock moves a fixed color toward increasing coordinates when offset decreases. */
    if (forward)
        position = span - position;
    return (uint16_t)((position * 10000u + span / 2u) / span);
}
__attribute__((noinline)) md_color md_rgb_hsv_fine(uint16_t centidegrees, uint8_t saturation) {
    unsigned s = saturation > 100 ? 100 : saturation, angle = centidegrees>=36000u?centidegrees-36000u:centidegrees,
             f = angle % 6000u;
    unsigned base = 255u * (100u - s) * 6000u;
    uint8_t low = (uint8_t)((255u * (100u - s) + 50u) / 100u);
    uint8_t rising = (uint8_t)((base + 255u * s * f + 300000u) / 600000u);
    uint8_t falling = (uint8_t)((base + 255u * s * (6000u - f) + 300000u) / 600000u);
    switch (angle / 6000u) {
    case 0:
        return (md_color){255, rising, low};
    case 1:
        return (md_color){falling, 255, low};
    case 2:
        return (md_color){low, 255, rising};
    case 3:
        return (md_color){low, falling, 255};
    case 4:
        return (md_color){rising, low, 255};
    default:
        return (md_color){255, low, falling};
    }
}
