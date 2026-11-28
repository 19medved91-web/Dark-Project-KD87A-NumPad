#ifndef BETA_REACTIVE_PATTERNS_H
#define BETA_REACTIVE_PATTERNS_H

#include "medved.h"

enum { BETA_REACTION_BASE = 1u, BETA_REACTION_OVERLAY = 2u };
enum { BETA_REACTION_CROSS = 32u, BETA_REACTION_MODE_MASK = 96u };

void beta_rgb_reaction_key(md_device *device, uint8_t slot);
void beta_rgb_reaction_tick(md_profile *profile, uint32_t delta);
void beta_rgb_reaction_reset(md_profile *profile, unsigned layers);
md_color beta_rgb_reaction_render(const md_profile *profile, md_color base, unsigned slot, bool overlay);
void beta_rgb_cross_prepare(const md_profile *profile, md_color *colors, unsigned first_slot);
md_color beta_rgb_cross_color(const md_key_config *key, md_color base, md_color winner);

#endif
