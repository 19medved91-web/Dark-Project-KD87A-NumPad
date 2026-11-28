#ifndef MEDVED_H
#define MEDVED_H
/* Internal pointer arguments are supplied by the fixed KD composition.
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
#define MEDVED_VERSION "0.2.92"
#define MD_RGB_SCHEMA 2u
#define MD_RGB_BRIGHTNESS_MAX 5u
#define MD_KEYS 88u
#define MD_PROFILES 3u
#define MD_PROFILE_MASK ((1u<<MD_PROFILES)-1u)
#define MD_CONFIG_BYTES 24u
#define MD_OBJECT_MAX (8u + MD_RGB_POINTS * MD_CONFIG_BYTES)
#define MD_PACKET_BYTES 64u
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
typedef enum { MD_KD = 1 } md_target;
#define MD_NUM_PEER 2u /* Wire identity of the separately reported peer. */
typedef enum {
    MD_USB_RESET,
    MD_USB_DECONFIGURED,
    MD_PHYSICAL_DETACH,
    MD_HOST_SHUTDOWN,
    MD_USB_SUSPEND,
    MD_USB_RESUME
} md_event;
typedef enum {
    MD_INFO = 1,
    MD_BEGIN = 2,
    MD_CHUNK = 3,
    MD_COMMIT = 4,
    MD_READ = 5,
    MD_SELECT = 6,
    MD_LIGHT = 7,
    MD_SHUTDOWN = 8,
    MD_ABORT = 9,
    MD_CAPABILITIES = 10,
    MD_INPUT_INFO = 11,
    MD_MACRO_INFO = 12,
    MD_OBJECT_BEGIN = 16,
    MD_OBJECT_CHUNK = 17,
    MD_OBJECT_COMMIT = 18,
    MD_OBJECT_READ = 19,
    MD_OBJECT_ABORT = 20,
    MD_TIME_SYNC = 24,
    MD_USB_FLASH = 25,
    MD_LIGHTING_GET = 26,
    MD_LIGHTING_SET = 27,
    MD_NUM_PRESENCE = 28,
    MD_ENTER_BOOT = 29,
    MD_IMAGE_INFO = 30,
    MD_IMAGE_READ = 31,
    MD_ASSET_CLEAR = 32,
    MD_APP_VERSION = 33,
    MD_LCD_MEDIA = 34
} md_command;
/* Options: key enabled, palette spectrum, interactive spectrum, overlay enabled, overlay spectrum.
 */
typedef struct md_key_config {
    uint8_t effect, brightness, speed, direction, options, overlay_brightness;
    md_color palette[3], reaction, overlay;
} md_key_config;
typedef struct {
    md_key_config keys[MD_RGB_POINTS];
    uint32_t revision, seed;
    uint16_t phase[MD_RGB_POINTS],spatial_phase[MD_RGB_POINTS];
    uint8_t members[9]; /* Derived only when accepted settings/direction change. */
    uint16_t hit_age[MD_RGB_POINTS], overlay_age[MD_RGB_POINTS];
    /* Centidegrees latched per key, independent cursors for base and overlay. */
    uint16_t hit_hue[MD_RGB_POINTS], overlay_hue[MD_RGB_POINTS], hit_cursor, overlay_cursor;
    uint8_t speed, brightness; /* Global base-layer level from CC; Fn anchor, not a per-key value. */
    bool paused;
    md_stars stars;
    md_ripple ripple;
    md_spatial_cells spatial;
    md_radar radar;
    md_snake snake;
} md_profile;
typedef struct {
    uint8_t bytes[MD_OBJECT_MAX];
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
/* Fixed KD hardware metadata. This project has no selectable device target. */
#define MD_DEVICE_COUNT(d) 85u
#define MD_DEVICE_TARGET(d) MD_KD
struct md_input;
typedef struct md_rgb_commands {
    void *context;
    const md_device *device;
    md_result (*apply)(void *,uint8_t,const uint8_t *,size_t,uint32_t,bool,bool);
    md_result (*select)(void *,uint8_t);
    md_result (*light)(void *,bool);
    md_result (*local)(void *,const struct md_input *,uint8_t); /* Fn caller must be the bound input owner. */
    md_result (*access)(void *,uint8_t); /* Protocol/reset staging lease. NULL for synchronous owner. */
    md_result (*poll)(void *); /* Advance persistence; never called from IRQ. */
    bool (*saving)(void *); /* Host request owns an unfinished/durable receipt. */
} md_rgb_commands;
#define MD_FEATURE_RGB_PERSISTENCE 4096u
#define MD_FEATURE_DEFERRED_SAVE 8192u
#define MD_FEATURE_APP_VERSION 262144u
#define MD_REPLY_PENDING 10u /* Transport accepted; final reply arrives on service IN. */
void md_device_clear_rgb(md_device *);
md_result md_device_apply_check(const md_device *,uint8_t,const uint8_t *,size_t,uint32_t);
struct md_protocol_extension_tag;
/* Optional software owner; envelope validation and duplicate receipts stay in protocol.c. */
typedef struct md_protocol_extension_tag {
    void *context;
    md_result (*execute)(void *context, md_device *device, const uint8_t request[64],
                         uint8_t payload[32], uint8_t *size);
    void (*capabilities)(void *context, const md_device *device, uint8_t payload[32]);
} md_protocol_extension;
typedef struct {
    md_color colors[MD_RGB_POINTS];
    uint64_t boot;
    uint32_t generation, render_generation, revision;
    uint8_t target, profile, count;
} md_frame;
typedef struct {
    uint8_t down[32], leds;
} md_hid;
/* Local LCD data, never a command that enables RGB or queries the host. */
typedef struct {
    uint64_t boot;
    uint32_t generation, revision, effects;
    uint8_t target, profile;
    bool configured, enabled, lit, paused;
} md_effect_status;
bool md_bytes_equal(const uint8_t *a, const uint8_t *b, size_t count);
uint32_t md_crc32(const uint8_t *bytes, size_t count);
/* Unfinalized CRC state: start at UINT32_MAX, complement after the last chunk. */
uint32_t md_crc32_extend(uint32_t state, const uint8_t *bytes, size_t count);
uint16_t md_get16(const uint8_t *p);
uint32_t md_get32(const uint8_t *p);
uint64_t md_get64(const uint8_t *p);
void md_put16(uint8_t *p, uint16_t n);
void md_put32(uint8_t *p, uint32_t n);
void md_put64(uint8_t *p, uint64_t n);
md_result md_config_check(const md_key_config *config);
void md_config_pack(const md_key_config *config, uint8_t bytes[MD_CONFIG_BYTES]);
/* Decode only after md_object_check/md_config_validate_bytes succeeds. */
void md_config_decode(const uint8_t bytes[MD_CONFIG_BYTES],md_key_config *config);
md_result md_config_validate_bytes(const uint8_t bytes[MD_CONFIG_BYTES]);
md_result md_config_unpack(const uint8_t bytes[MD_CONFIG_BYTES], md_key_config *config);
md_result md_object_check(const uint8_t *bytes, size_t length, uint8_t count);
size_t md_profile_export(const md_device *device, uint8_t profile, uint8_t *out, size_t capacity);
/* boot must come from a proven non-repeating platform source; zero blocks control. */
md_result md_device_init(md_device *device, md_target target, uint8_t count, uint64_t boot,
                         uint32_t now);
/* Once, before loading RGB. Borrows validated immutable coordinates; the table
   must outlive the device. Does not assert physical mapping. */
md_result md_device_set_geometry(md_device *device, const md_rgb_geometry *geometry);
uint32_t md_device_effects(const md_device *device);
void md_device_event(md_device *device, md_event event);
void md_device_tick(md_device *device, uint32_t now);
bool md_device_lit(const md_device *device);
md_result md_device_light(md_device *device, bool enabled);
md_result md_device_select(md_device *device, uint8_t profile);
md_result md_device_pause(md_device *device);
md_result md_device_brightness(md_device *device, int8_t step);
md_result md_device_speed(md_device *device, int8_t step);
md_result md_device_direction(md_device *device);
md_result md_device_effect_status(const md_device *device, md_effect_status *status);
md_result md_device_apply_settings(md_device *device, uint8_t profile, const uint8_t *object,
                                   size_t length, uint32_t expected_revision, bool select,
                                   bool enabled);
void md_device_key(md_device *device, uint8_t slot, bool down);
/* Pure basic-effect projection. spatial is 0..10000, clock remains caller-owned. */
md_color md_basic_color(const md_key_config *key, uint32_t phase, uint8_t index, uint8_t count,
                        uint8_t rank, uint8_t members, uint16_t spatial);
void md_device_render(const md_device *device, md_frame *frame);
/* Final queue consumer must use this gate immediately before handing pixels to the driver. */
bool md_frame_take(const md_device *device, const md_frame *frame, md_color out[MD_RGB_POINTS]);
/* Returns a complete reply for a valid frame, with status payload. Malformed frame gets no reply.
 */
md_result md_device_packet(md_device *device, const uint8_t *request, size_t length,
                           uint8_t reply[64]);
md_result md_device_packet_extended(md_device *device, const uint8_t *request, size_t length,
                                    uint8_t reply[64], const md_protocol_extension *extension);
void md_hid_key(md_hid *hid, uint8_t usage, bool down);
void md_hid_leds(md_hid *hid, uint8_t leds);
#endif
