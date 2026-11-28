#ifndef MEDVED_NUM_REACTIVE_PATTERNS_H
#define MEDVED_NUM_REACTIVE_PATTERNS_H

#include "medved.h"

enum { MD_REACTION_BASE = 1u, MD_REACTION_OVERLAY = 2u };

void beta_rgb_reaction_key(md_device *device, uint8_t slot);
void beta_rgb_reaction_tick(md_device *device, uint32_t delta);
void beta_rgb_reaction_reset(md_device *device, unsigned layers);
md_color beta_rgb_reaction_render(const md_device *device, md_color base, unsigned slot, bool overlay);

#endif
