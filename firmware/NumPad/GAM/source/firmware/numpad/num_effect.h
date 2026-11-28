#ifndef MEDVED_NUM_EFFECT_H
#define MEDVED_NUM_EFFECT_H
#include <stdbool.h>
#include <stdint.h>
#define NUM_EFFECT_OBJECT_BYTES 512u
void num_effect_init(void);
bool num_effect_validate(const uint8_t object[512]);
/* Only for the immutable flash view accepted by num_effect_validate. */
bool num_effect_apply_validated(const uint8_t object[512],uint32_t now);
bool num_effect_step(uint32_t now,uint8_t frame[21][3]);
void num_effect_levels(uint8_t brightness,uint8_t speed,bool enabled);
/* Existing Windows-owned branch only: freeze MEDVED ages and discard hidden
 * key edges without ticking, rendering, peripheral writes or a new job. */
void num_effect_suspend(uint32_t now);
#endif
