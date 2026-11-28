#ifndef MEDVED_RGB_H
#define MEDVED_RGB_H
#include <stdbool.h>
#include <stdint.h>
#define MD_RGB_POINTS 85u
#define MD_RGB_MASK_BYTES ((MD_RGB_POINTS+7u)/8u)
typedef struct {
    uint8_t r, g, b;
} md_color;
/* Exact floor(n/255), for 0 <= n <= 65535. All color numerators fit.
   Existing LCD arithmetic, shared without a software divide instruction. */
static inline unsigned md_div255(unsigned n) { n++;return (n+(n>>8))>>8; }
/* Logical RGB slot coordinates, not GPIOs or physical LED addresses. Same units on both axes. */
typedef struct {
    uint16_t x, y;
} md_rgb_point;
typedef struct {
    md_rgb_point points[MD_RGB_POINTS];
    uint32_t map_id;
    uint8_t target, count;
    /* Explicit logical row/column groups, never inferred from MCU scan indices.
     * Optional for Stars/Radar; required for the four Snake paths. */
    uint8_t rows[MD_RGB_POINTS], columns[MD_RGB_POINTS];
    bool axes_valid;
} md_rgb_geometry;
bool md_rgb_geometry_valid(const md_rgb_geometry *geometry);
uint16_t md_rgb_angle(int16_t x, int16_t y);
/* KD RGB capacity is85; physical input has its separate88-key map. */
uint8_t md_rgb_path(const md_rgb_geometry *geometry, const uint8_t eligible[MD_RGB_MASK_BYTES],
                     bool vertical, uint8_t path[MD_RGB_POINTS]);
/* Pure bounded color/curve functions; no state, heap or peripheral access. */
uint8_t md_rgb_ease(uint16_t elapsed, uint16_t duration);
md_color md_rgb_mix(md_color from, md_color to, uint8_t weight);
md_color md_rgb_hsv(uint16_t degrees, uint8_t saturation_percent);
uint8_t md_rgb_ease_out(uint16_t elapsed, uint16_t duration);
uint8_t md_rgb_ease_in_out(uint16_t elapsed, uint16_t duration);
uint16_t md_rgb_period(uint8_t effect, uint8_t speed);
/* Exact modular advance for a validated phase<period; common short ticks need no division. */
static inline uint16_t md_rgb_phase_step(uint16_t phase,uint32_t delta,uint16_t period){
 if(phase>=period)phase=(uint16_t)(phase%period);
 uint32_t add=delta<period?delta:delta%period,total=phase+add;
 return (uint16_t)(total>=period?total-period:total);
}
/* current and hit already have their independent brightness applied. */
md_color md_rgb_reaction(md_color current, md_color hit, uint8_t brightness, uint16_t age);
/* Renderer has already established age<720 before preparing hit color. */
md_color md_rgb_reaction_active(md_color current, md_color hit, uint8_t brightness, uint16_t age);
uint16_t md_rgb_spatial_phase(uint16_t value, uint16_t low, uint16_t high, bool forward);
md_color md_rgb_hsv_fine(uint16_t centidegrees, uint8_t saturation);
#endif
