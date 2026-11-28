#include "medved_spatial.h"
enum {RADAR_TRANSITION_MS=140u,SNAKE_TRANSITION_MS=180u};
_Static_assert(RADAR_TRANSITION_MS<=UINT8_MAX&&SNAKE_TRANSITION_MS<=UINT8_MAX,
               "Exact spatial transition ages fit in one byte");
static unsigned duration(uint8_t owner) { return owner == 2 ? RADAR_TRANSITION_MS : owner == 8 ? SNAKE_TRANSITION_MS : 0u; }
bool md_spatial_assign(md_spatial_cells *c, uint8_t slot, uint8_t owner) {
    if (!c || slot >= MD_RGB_POINTS || (owner && !duration(owner)))
        return false;
    if (c->owner[slot] == owner)
        return true;
    c->from[slot] = c->to[slot] = (md_color){0};
    c->age[slot] = 0;
    c->owner[slot] = owner;
    return true;
}
md_color md_spatial_color(const md_spatial_cells *c, uint8_t slot, uint8_t owner) {
    if (!c || slot >= MD_RGB_POINTS || !duration(owner) || c->owner[slot] != owner)
        return (md_color){0};
    return md_rgb_mix(c->from[slot], c->to[slot],
                      md_rgb_ease(c->age[slot], (uint16_t)duration(owner)));
}
bool md_spatial_target(md_spatial_cells *c, uint8_t slot, uint8_t owner, md_color color) {
    if (!c || slot >= MD_RGB_POINTS || !duration(owner) || c->owner[slot] != owner)
        return false;
    md_color old = c->to[slot];
    if (old.r == color.r && old.g == color.g && old.b == color.b)
        return true;
    c->from[slot] = md_spatial_color(c, slot, owner);
    c->to[slot] = color;
    c->age[slot] = 0;
    return true;
}
void md_spatial_advance(md_spatial_cells *c, uint8_t owner, uint32_t delta) {
    unsigned limit = duration(owner);
    if (!c || !limit)
        return;
    for (unsigned i = 0; i < MD_RGB_POINTS; i++)
        if (c->owner[i] == owner) {
            unsigned remaining = limit - c->age[i];
            c->age[i] = delta >= remaining ? (uint8_t)limit : (uint8_t)(c->age[i] + delta);
        }
}
