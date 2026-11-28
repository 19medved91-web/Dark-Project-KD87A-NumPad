#ifndef BETA_RGB_STORAGE_H
#define BETA_RGB_STORAGE_H

#include <stdbool.h>
#include <stdint.h>

enum {
    BETA_RGB_PROFILE_COUNT = 3,
    BETA_RGB_PROFILE_BYTES = 2048,
};

typedef enum {
    BETA_RGB_STORAGE_IDLE,
    BETA_RGB_STORAGE_PENDING,
    BETA_RGB_STORAGE_OK,
    BETA_RGB_STORAGE_ERROR,
} beta_rgb_storage_result;

/* Initialize before enabling USB. Getters return defaults on absent records. */
void beta_rgb_storage_init(void);
bool beta_rgb_storage_profile(unsigned index, const uint8_t **data, uint32_t *revision);
bool beta_rgb_storage_selection(unsigned *index, bool *enabled);
bool beta_rgb_storage_windows(void);
/* Three packed 7-bit groups: brightness[2:0], speed[5:3], power[6]. */
uint32_t beta_rgb_storage_profile_controls(void);
bool beta_rgb_storage_busy(void);

/* Foreground only. The caller keeps data immutable through a terminal step. */
bool beta_rgb_storage_submit_profile(unsigned index, const uint8_t *data, uint32_t new_revision,
                                     bool select, bool enabled);
/* Save an already applied profile with its current live revision. */
bool beta_rgb_storage_submit_profiles(unsigned selected, uint32_t controls, bool windows);
bool beta_rgb_storage_submit_factory(void);
beta_rgb_storage_result beta_rgb_storage_step(void);

#endif
