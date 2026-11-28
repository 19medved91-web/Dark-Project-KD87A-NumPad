#ifndef MEDVED_NUM_RGB_STORE_H
#define MEDVED_NUM_RGB_STORE_H
#include <stdint.h>
#define NUM_RGB_OBJECT_BYTES 512u
#define NUM_RGB_SCHEMA 4u
void num_rgb_store_init(void);
void num_rgb_store_service(uint32_t now_ms);
/* Handles RGB schema4 ops10..17 and input-config op21; caller echoes header/nonce. */
uint8_t num_rgb_store_control(const uint8_t request[64],uint8_t reply[64]);
uint8_t num_rgb_store_brightness(void);
uint8_t num_rgb_store_enabled(void);
/* Cached policy; readonly getters never schedule a Flash write. */
uint8_t num_rgb_store_windows_preferred(void);
uint8_t num_rgb_store_policy_pending(void);
void num_rgb_store_windows_preference(uint8_t preferred);
uint8_t num_rgb_store_numlock_inverted(void);
/* Accepted physical edge only. Effective inversion+CAS revision; no Flash
 * scheduling. Returns changed; exhausted revision leaves inversion intact. */
uint8_t num_rgb_store_hardware_inversion(uint8_t inverted);
uint8_t num_rgb_store_key_target(uint8_t index);
/* Recomputed only at cold load or an accepted map-change event. */
uint32_t num_rgb_store_numlock_mask(void);
#endif
