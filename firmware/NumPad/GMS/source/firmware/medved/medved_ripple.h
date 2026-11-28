#ifndef MEDVED_RIPPLE_H
#define MEDVED_RIPPLE_H
#include "medved_rgb.h"
struct md_key_config;
typedef struct {
    uint32_t random;
    md_color from[MD_RGB_POINTS], to[MD_RGB_POINTS];
    uint16_t age[MD_RGB_POINTS], elapsed, interval;
    uint8_t eligible[MD_RGB_MASK_BYTES], palette_slot[MD_RGB_MASK_BYTES];
    uint8_t count, pool;
    bool initial_wait, time_coalesced;
} md_ripple;
/* Internal serialized profile-owner API. Configs/count are validated by codec/lifecycle,
 * slots are logical RGB slots. No aliases between state and configuration inputs. */
void md_ripple_start(md_ripple *state, uint8_t count, uint32_t seed, uint8_t speed);
void md_ripple_configure_slot(md_ripple *state, uint8_t slot, const struct md_key_config *previous,
                              const struct md_key_config *next, uint8_t eligible_rank);
void md_ripple_speed(md_ripple *state, uint8_t speed);
/* No more than eight random batches per call; excess time sets a sticky diagnostic. */
void md_ripple_tick(md_ripple *state, const struct md_key_config *keys, uint32_t elapsed_ms);
md_color md_ripple_color(const md_ripple *state, uint8_t slot);
#endif
