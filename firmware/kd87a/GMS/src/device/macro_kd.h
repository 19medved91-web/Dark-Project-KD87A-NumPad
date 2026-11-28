#ifndef BETA_MACRO_KD_H
#define BETA_MACRO_KD_H
#include <stdbool.h>
#include <stdint.h>
void beta_macro_init(void);
void beta_macro_tick(void);
void beta_macro_usb_reset(void);
void beta_macro_factory_reset(void);
void beta_macro_game_hid(bool entering);
bool beta_macro_key(unsigned position, bool down, bool fn);
void beta_macro_fn_changed(bool fn);
bool beta_macro_storage_busy(void);
bool beta_macro_storage_allowed(void);
unsigned beta_macro_request(const uint8_t *q, unsigned count, uint8_t out[32]);
unsigned beta_macro_keyboard(unsigned ep, const uint8_t *data, unsigned count);
unsigned beta_macro_nkro(unsigned ep, const uint8_t *data, unsigned count);
unsigned beta_macro_consumer(unsigned ep, const uint8_t *data, unsigned count);
unsigned beta_macro_system(unsigned ep, const uint8_t *data, unsigned count);
unsigned beta_macro_mouse(unsigned ep, const uint8_t *data, unsigned count);
#endif
