#ifndef MEDVED_H
#define MEDVED_H
/* Internal pointer arguments are supplied by the fixed NUM composition.
 * Distinct state/output buffers and borrowed-data lifetimes are caller
 * contracts, established by layout and call-site review. No general pairwise
 * RAM-address classifier runs in these APIs. Wire sizes, ranges, transfer
 * receipts, queue state and operational ownership remain explicit contracts. */
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include "medved_stars.h"
#include "medved_ripple.h"
#include "medved_spatial.h"
#define MD_RGB_SCHEMA 2u
#define MD_RGB_BRIGHTNESS_MAX 5u
#define MD_PROFILES 1u
#define MD_CONFIG_BYTES 24u
#define MD_OBJECT_MAX (8u + MD_RGB_POINTS * MD_CONFIG_BYTES)
#define MD_EFFECTS_IMPLEMENTED 0xa9u
#define MD_EFFECTS_WITH_GEOMETRY 0x56u
#define MD_EFFECTS_WITH_AXES 0x100u
typedef enum {
    MD_OK,
    MD_FORMAT,
    MD_CRC,
    MD_STALE,
    MD_RANGE,
    MD_BUSY,
    MD_UNSUPPORTED,
    MD_NOT_CONFIGURED,
    MD_CONFLICT,
    MD_IO,
    MD_PENDING /* Accepted asynchronous save, not a durable success. */
} md_result;
typedef enum { MD_KD = 1, MD_NUM = 2 } md_target;
/* Options: key enabled, palette spectrum, interactive spectrum, overlay enabled, overlay spectrum.
 */
typedef struct md_key_config {
    uint8_t effect, brightness, speed, direction, options, overlay_brightness;
    md_color palette[3], reaction, overlay;
} md_key_config;
enum { MD_REACTION_CAPACITY = 53 };
typedef struct {
    uint8_t tag[2], slot;
} md_reaction_event;
typedef struct {
    uint16_t clock, base_hue, overlay_hue;
    uint8_t head, count;
    md_reaction_event events[MD_REACTION_CAPACITY];
} md_reactions;
_Static_assert(sizeof(md_reactions) == 4u * MD_RGB_POINTS * sizeof(uint16_t),
               "Reaction history must occupy the original four age/hue arrays");
typedef struct {
    md_key_config keys[MD_RGB_POINTS];
    uint32_t revision, seed;
    uint16_t phase[MD_RGB_POINTS],spatial_phase[MD_RGB_POINTS];
    uint8_t members[9]; /* Derived only when accepted settings/direction change. */
    md_reactions reactions;
    uint16_t hit_cursor, overlay_cursor; /* Independent color sequences. */
    uint8_t speed, brightness; /* Validated profile object levels. */
    bool paused;
    md_stars stars;
    md_ripple ripple;
    md_spatial_cells spatial;
    md_radar radar;
    md_snake snake;
} md_profile;
typedef struct {
    uint8_t bytes[1]; /* Generic wire staging is not linked; the NUM owner supplies object512. */
    uint32_t id, crc, expected_revision, length, received, running_crc;
    uint8_t profile, kind;
    bool active, select, enabled;
} md_staging;
typedef struct {
    uint64_t boot;
    uint32_t generation, last_sequence, render_generation, last_tick, profile_serial;
    md_profile profiles[MD_PROFILES];
    md_staging staging;
    uint8_t last_request[64], last_reply[64];
    uint8_t target, count, selected, loaded;
    bool permitted, wanted, suspended, have_reply, exhausted;
    const md_rgb_geometry *geometry; /* Immutable owner; bound during initialization. */
    const struct md_rgb_commands *rgb_commands; /* Optional durable USB owner, lifetime-stable. */
} md_device;
/* Fixed NUM hardware metadata. This project has no selectable device target. */
#define MD_DEVICE_COUNT(d) 21u
#define MD_DEVICE_TARGET(d) MD_NUM
uint32_t md_get32(const uint8_t *p);
md_result md_config_check(const md_key_config *config);
/* Decode only after md_object_check/md_config_validate_bytes succeeds. */
void md_config_decode(const uint8_t bytes[MD_CONFIG_BYTES],md_key_config *config);
md_result md_config_validate_bytes(const uint8_t bytes[MD_CONFIG_BYTES]);
md_result md_object_check(const uint8_t *bytes, size_t length, uint8_t count);
/* boot must come from a proven non-repeating platform source; zero blocks control. */
md_result md_device_init(md_device *device, md_target target, uint8_t count, uint64_t boot,
                         uint32_t now);
/* Once, before loading RGB. Borrows validated immutable coordinates; the table
   must outlive the device. Does not assert physical mapping. */
md_result md_device_set_geometry(md_device *device, const md_rgb_geometry *geometry);
void md_device_tick(md_device *device, uint32_t now);
bool md_device_lit(const md_device *device);
/* object is immutable and has passed md_object_check for this board. */
md_result md_device_can_apply_validated(const md_device *device, uint8_t profile,
                                        const uint8_t object[MD_OBJECT_MAX], uint32_t expected_revision);
void md_device_commit_profile(md_device *device, uint8_t profile, const uint8_t object[MD_OBJECT_MAX],
                              bool select, bool enabled);
void md_device_key(md_device *device, uint8_t slot, bool down);
void beta_rgb_reaction_reset(md_profile *profile);
void beta_rgb_reaction_tick(md_profile *profile, uint32_t delta);
void beta_rgb_reaction_key(md_device *device, uint8_t slot);
void beta_rgb_reaction_render(const md_profile *profile, const md_rgb_geometry *geometry, md_color *colors);
/* Pure basic-effect projection. spatial is 0..10000, clock remains caller-owned. */
md_color md_basic_color(const md_key_config *key, uint32_t phase, uint8_t index, uint8_t count,
                        uint8_t rank, uint8_t members, uint16_t spatial);
void md_device_render(const md_device *device, md_color colors[MD_RGB_POINTS]);
#endif
