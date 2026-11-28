#ifndef MEDVED_INPUT_H
#define MEDVED_INPUT_H
#include "medved.h"
#include "medved_fn_store.h"
#include "medved_keyboard.h"
#include "medved_matrix.h"
#include "medved_media.h"
typedef enum {
    MD_FN_NONE,
    MD_FN_PROFILE1=1,MD_FN_PROFILE2,MD_FN_PROFILE3,
    MD_FN_LIGHT_TOGGLE=4,
    MD_FN_PAUSE,
    MD_FN_WIN_LOCK,
    MD_FN_MUTE,
    MD_FN_VOLUME_DOWN,
    MD_FN_VOLUME_UP,
    MD_FN_STOP,
    MD_FN_PRINT,
    MD_FN_SCROLL,
    MD_FN_BREAK,
    MD_FN_CURRENT_EFFECT,
    MD_FN_BRIGHTER,
    MD_FN_DIMMER,
    MD_FN_SPEED_UP,
    MD_FN_DIRECTION,
    MD_FN_FACTORY_RESET,
    MD_FN_VERSION_INFO,
    MD_FN_SPEED_DOWN,
    MD_FN_LIMIT
} md_fn_command;
/* Ordinary/Fn-layer direct actions. NOT_CONFIGURED means unbound and permits the normal route.
 * Every other result consumes the press; BUSY must not block the scan batch.
 * Callbacks are bounded, serialized, and never re-enter input or perform Flash I/O.
 * suppress cancels playback; the owner must drain its final release through USB. */
typedef struct {
    void *context;
    md_result (*press)(void *, uint8_t layer, uint8_t key_slot);
    void (*suppress)(void *);
    void (*release)(void *,uint8_t key_slot);
} md_input_direct;
typedef struct md_input {
    md_hid hid;
    md_media media;
    md_keyboard keyboard;
    uint32_t board_map_id, fn_revision;
    uint32_t rgb_map_id;
    /* Named former ARM alignment gap; last version actually received in this
       USB session, not a heartbeat or a claim the application is running. */
    uint8_t app_version[3];
    bool app_version_known;
    uint64_t fn_store_generation;
    const md_fn_storage *fn_storage;
    struct md_fn_job *fn_job;
    const md_input_direct *direct;
    uint8_t fn_loaded, fn_store_slot;
    bool fn_store_ready;
    uint32_t lcd_notice_ticket;
    bool lcd_notice_pending;
    uint8_t lcd_notice_kind; /* 0: effect,1: brightness,2/3: volume,4/5: mute,6: versions. */
    bool mute_requested; /* Local accepted Mute toggles, never Windows audio state. */
    uint8_t usage[MD_KEYS], held_usage[MD_KEYS], held_media[MD_KEYS], commands[MD_KEYS];
    uint8_t kind[MD_KEYS], rgb_slot[MD_KEYS];
    bool held[MD_KEYS], fn_external, fn_down, fn_lock, win_lock;
    bool insert_mode; /* Local accepted Insert presses, not an OS mode query. */
    uint8_t count, target, rgb_count,indicator_slot[4];
    md_result last_result;
} md_input;
typedef enum { MD_KEY_HID, MD_KEY_FN, MD_KEY_MUTE, MD_KEY_UNUSED } md_key_kind;
typedef struct {
    md_key_edge edges[MD_KEYS];
    uint8_t count, next;
} md_input_batch;
md_result md_input_init(md_input *input, md_target target, const uint8_t *usage, uint8_t count);
/* Fn and unused positions cannot be macro triggers. Base Escape/F1/Delete remain eligible. */
bool md_input_direct_key(const md_input *, uint8_t slot);
md_result md_input_special(md_input *input, uint8_t slot, md_key_kind kind);
md_result md_input_rgb_map(md_input *input, const md_device *device, const uint8_t *slots,
                           uint8_t count);
md_result md_input_assign(md_input *input, const uint8_t *commands, uint8_t count);
md_result md_input_assign_check(const md_input *input, const uint8_t *commands, uint8_t count);
md_result md_input_factory_reset(md_input *input);
/* Key layout is registered independently of RGB and of Control Center. */
md_result md_input_register_map(md_input *input, const md_device *device, uint32_t board_map_id);
md_result md_input_register_rgb_map(md_input *input, const md_device *device, uint32_t rgb_map_id);
uint32_t md_fn_commands_supported(void);
md_result md_fn_object_check(const md_input *input, const uint8_t *object, size_t length);
size_t md_fn_export(const md_input *input, uint8_t *object, size_t capacity);
md_result md_input_object_execute(void *context, md_device *device, const uint8_t request[64],
                                  uint8_t payload[32], uint8_t *size);
void md_input_capabilities(void *context, const md_device *device, uint8_t payload[32]);
void md_input_fn(md_input *input, bool down);
/* Coalesced local LCD request: caller renders current status and ACKs its ticket. */
md_result md_input_notice_next(const md_input *input, const md_device *device, uint32_t *ticket,
                               md_effect_status *status);
md_result md_input_notice_ack(md_input *input, uint32_t ticket);
/* Logical detent, not an encoder driver. Suspended events are rejected; BUSY may be retried.
   Successful media enqueue and the local LCD notice belong to one serialized owner. */
md_result md_input_wheel(md_input *input, const md_device *device, int8_t direction);
/* Returned command is a notice. last_result describes execution; do not execute it twice. */
md_fn_command md_input_edge(md_input *input, md_device *device, uint8_t slot, bool down);
void md_input_release(md_input *input);
/* Cancel pending reports and routes, retaining physical held state until release. */
void md_input_suppress(md_input *input);
/* Production owner entry points preserve input release barriers on bus/reset events. */
md_result md_input_packet(md_input *input, md_device *device, const uint8_t *request, size_t length,
                          uint8_t reply[64]);
/* Shared envelope/input lifecycle checks for a separately owned object dispatcher. */
md_result md_input_packet_extended(md_input *, md_device *, const uint8_t *, size_t,
                                   uint8_t[64], const md_protocol_extension *);
md_result md_input_device_event(md_input *input, md_device *device, md_event event);
md_result md_input_host_leds(md_input *input, uint8_t leds);
/* KD's existing Caps/Insert/Windows keys only. Uses the registered RGB map;
   no guessed LEDs, removed keys or implicit Fn assignments. */
md_result md_input_rgb_indicators(const md_input *, uint8_t mask[MD_RGB_MASK_BYTES]);
/* Edges must not overlap batch storage; invalid input leaves the batch unchanged. */
md_result md_input_batch_begin(md_input_batch *batch, const md_input *input,
                               const md_key_edge *edges, size_t count);
md_result md_input_batch_next(md_input_batch *batch, md_input *input, md_device *device,
                              md_fn_command *notice);
#endif
