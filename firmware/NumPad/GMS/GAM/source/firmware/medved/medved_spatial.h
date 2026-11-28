#ifndef MEDVED_SPATIAL_H
#define MEDVED_SPATIAL_H
#include "medved_rgb.h"
struct md_key_config;
/* One typed cell per logical RGB slot, owned only by Radar(2), Snake(8), or nobody(0).
 * Ripple retains its separate owner/state. Cells are embedded separately in each profile. */
typedef struct {
    md_color from[MD_RGB_POINTS], to[MD_RGB_POINTS];
    uint8_t age[MD_RGB_POINTS]; /* Exact milliseconds, saturated at140/180. */
    uint8_t owner[MD_RGB_POINTS];
} md_spatial_cells;
bool md_spatial_assign(md_spatial_cells *cells, uint8_t slot, uint8_t owner);
bool md_spatial_target(md_spatial_cells *cells, uint8_t slot, uint8_t owner, md_color color);
void md_spatial_advance(md_spatial_cells *cells, uint8_t owner, uint32_t delta);
md_color md_spatial_color(const md_spatial_cells *cells, uint8_t slot, uint8_t owner);
typedef struct {
    uint16_t phase, view_phase, period;
    uint8_t elapsed, count, direction;
    bool started, time_coalesced;
} md_radar;
typedef struct {
    uint8_t paths[2][MD_RGB_POINTS];
    uint16_t elapsed, interval;
    uint8_t count, head, direction, controller;
    bool started, time_coalesced;
} md_snake;
/* Serialized owner APIs, after codec validation and cell assignment by lifecycle. */
void md_radar_configure(md_radar *state, md_spatial_cells *cells, const md_rgb_geometry *geometry,
                        const struct md_key_config *keys, bool rebuild);
void md_radar_tick(md_radar *state, md_spatial_cells *cells, const md_rgb_geometry *geometry,
                   const struct md_key_config *keys, uint32_t delta);
void md_snake_configure(md_snake *state, md_spatial_cells *cells, const md_rgb_geometry *geometry,
                        const struct md_key_config *keys, bool rebuild);
void md_snake_tick(md_snake *state, md_spatial_cells *cells, const struct md_key_config *keys,
                   uint32_t delta);
uint8_t md_snake_slot(const md_snake *state, uint8_t position);
#endif
