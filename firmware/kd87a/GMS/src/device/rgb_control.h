#include <stdbool.h>
#include <stdint.h>

void beta_rgb_start(void);
void beta_rgb_stock_tick(void);
void beta_rgb_windows_changed(void);
void beta_rgb_levels_result(uint8_t out[12], uint32_t revision);
unsigned beta_rgb_master_brightness(void);
unsigned beta_rgb_master_speed(void);
uint32_t beta_rgb_profile_delta(unsigned profile, uint32_t elapsed);
unsigned beta_rgb_profiles_state(uint8_t out[32]);
uint32_t beta_rgb_profiles_event_revision(void);
/* Wire adapter marks its existing foreground event producer dirty. */
void beta_rgb_profiles_changed(void);
void beta_rgb_stock_key(void);
void beta_rgb_factory(void);
bool beta_rgb_fn(unsigned command);
bool beta_rgb_busy(void);
bool beta_rgb_persistence_idle(void);
uint32_t beta_rgb_tick_time(void);
void beta_rgb_end_session(void);
unsigned beta_rgb_request(unsigned op, uint32_t transaction, const uint8_t *body,
                          unsigned size, uint8_t *reply, unsigned *length);
void beta_rgb_complete(unsigned status, unsigned profile, uint32_t revision, uint32_t crc);
