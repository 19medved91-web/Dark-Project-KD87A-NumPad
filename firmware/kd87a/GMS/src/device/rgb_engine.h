#ifndef BETA_RGB_ENGINE_H
#define BETA_RGB_ENGINE_H

#include <stdbool.h>
#include <stdint.h>

enum {
    BETA_RGB_SLOTS = 85,
    BETA_RGB_PROFILES = 3,
    BETA_RGB_OBJECT_BYTES = 2048,
    BETA_RGB_UNCHANGED = 0x100,
};

/* Foreground only. Use the stock foreground clock in milliseconds. */
bool beta_rgb_init(uint32_t now_ms);
void beta_rgb_clear(void);
void beta_rgb_tick(uint32_t now_ms, bool redraw);
/* Settle old rates before changing profile master speeds; no rendering. */
void beta_rgb_flush_time(uint32_t now_ms);
void beta_rgb_render(void);
void beta_rgb_capture_autonomous(void);
void beta_rgb_key(unsigned matrix_position, bool down);
void beta_rgb_insert_press(void);
uint8_t beta_rgb_indicator_flags(void);

/* The transport and storage owner serializes mutations against USB readers. */
unsigned beta_rgb_check(unsigned profile, const uint8_t *object, unsigned length,
                        uint32_t expected_revision);
unsigned beta_rgb_apply(unsigned profile, const uint8_t *object, unsigned length,
                        uint32_t expected_revision, bool select, bool enabled);
bool beta_rgb_restore(unsigned profile, const uint8_t *object, uint32_t revision);
bool beta_rgb_restore_policy(unsigned profile, bool enabled);
uint32_t beta_rgb_revision(unsigned profile);
unsigned beta_rgb_read(unsigned profile, unsigned offset, uint8_t *out, unsigned capacity);
uint8_t *beta_rgb_staging(void);
unsigned beta_rgb_select(unsigned profile);
unsigned beta_rgb_selected(void);
bool beta_rgb_enabled(void);
unsigned beta_rgb_light(bool enabled);

/* The stock PWM adapter is the only hardware writer. */
/* Source is explicit so an ownership IRQ cannot choose a different master. */
bool beta_rgb_publish_guarded(const uint8_t colors[BETA_RGB_SLOTS][3], uint32_t generation,
                              bool windows);
bool beta_rgb_publish_windows(const uint8_t colors[BETA_RGB_SLOTS][3], uint32_t generation,
                               uint8_t skip_indicators);

#endif
