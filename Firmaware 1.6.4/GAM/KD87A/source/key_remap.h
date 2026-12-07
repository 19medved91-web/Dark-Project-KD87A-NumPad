#ifndef BETA_KEY_REMAP_H
#define BETA_KEY_REMAP_H

#include "fn_bindings.h"

enum { BETA_KEY_OBJECT_BYTES = 96, BETA_KEY_OBJECT_SELECTOR = 0x103 };
enum { BETA_KEY_NATIVE, BETA_KEY_CONSUMED, BETA_KEY_MAPPED };

void beta_keymap_init(void);
void beta_keymap_physical(unsigned position, bool down);
void beta_keymap_release_ordinary(void);
bool beta_keymap_idle(void);
/* Fn keyboard actions share the native reports with ordinary keys. */
bool beta_keymap_ordinary_held(unsigned usage);
unsigned beta_keymap_route(void);
uint32_t beta_keymap_revision(void);
bool beta_keymap_valid(const uint8_t object[BETA_KEY_OBJECT_BYTES]);
void beta_keymap_read(unsigned offset, uint8_t *out, unsigned count);
beta_fn_storage_result beta_keymap_submit(const uint8_t object[BETA_KEY_OBJECT_BYTES], uint32_t revision);
beta_fn_storage_result beta_keymap_step(void);
beta_fn_storage_result beta_keymap_reset_step(uint8_t object[BETA_KEY_OBJECT_BYTES]);

#endif
