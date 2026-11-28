#ifndef MEDVED_STARS_H
#define MEDVED_STARS_H
#include "medved_rgb.h"
#define MD_STAR_MAX (2u*((MD_RGB_POINTS*12u+50u)/100u))
#define MD_STAR_MASK_BYTES ((MD_RGB_POINTS+7u)/8u)
#define MD_STAR_PAIR_BITS (MD_RGB_POINTS*(MD_RGB_POINTS-1u)/2u)
#define MD_STAR_NEIGHBOR_BYTES ((MD_STAR_PAIR_BITS+7u)/8u)
typedef struct {
    uint32_t random;
    uint16_t hues[MD_STAR_MAX], elapsed, hold_ms, pitch;
    uint8_t slots[MD_STAR_MAX], eligible[MD_STAR_MASK_BYTES];
    uint8_t count, requested, pool, spacing, outgoing, incoming, last_added;
    bool fading_out, initial, stationary, time_coalesced;
    /* Symmetric distance predicate: one bit per unordered pair. The diagonal
       is always inside the positive radius for validated distinct points. */
    uint8_t nearby[MD_STAR_NEIGHBOR_BYTES];
} md_stars;
/* Internal owner API: geometry and mask have been validated, state is not aliased with inputs.
 * No physical layout is supplied by this module. Zero eligible points produces an empty state. */
void md_stars_start(md_stars *state, const md_rgb_geometry *geometry,
                    const uint8_t eligible[MD_STAR_MASK_BYTES], uint32_t seed, uint8_t speed);
void md_stars_speed(md_stars *state, uint8_t speed);
/* The same immutable geometry used by start owns the cached neighborhood.
 * At most eight state transitions per call. A larger backlog sets time_coalesced and is dropped. */
void md_stars_tick(md_stars *state, const md_rgb_geometry *geometry, uint32_t elapsed_ms);
/* Read-only intensity and hue for one logical slot. */
uint8_t md_stars_level(const md_stars *state, uint8_t slot, uint16_t *hue);
#endif
