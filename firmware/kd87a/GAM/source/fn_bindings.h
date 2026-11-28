#ifndef BETA_FN_BINDINGS_H
#define BETA_FN_BINDINGS_H

#include <stdbool.h>
#include <stdint.h>

enum {
    FN_SLOTS = 88,
    FN_OBJECT_BYTES = 8 + FN_SLOTS * 2,
    FN_WIN_LOCK = 6,
};

#define FN_MAP_ID UINT32_C(0x4B440002)
#define FN_COMMAND_MASK UINT32_C(0x01E3BFDF)

typedef enum {
    BETA_FN_STORAGE_PENDING,
    BETA_FN_STORAGE_OK,
    BETA_FN_STORAGE_IO,
} beta_fn_storage_result;

void beta_fn_storage_load(void);
uint32_t beta_fn_revision(void);
const uint8_t *beta_fn_object(void);
bool beta_fn_storage_needs_rewrite(void);
/* A pending save borrows an immutable object until storage_step is terminal. */
beta_fn_storage_result beta_fn_storage_submit(const uint8_t object[FN_OBJECT_BYTES], uint32_t revision);
beta_fn_storage_result beta_fn_storage_submit_reset(void);
beta_fn_storage_result beta_fn_storage_step(void);
void beta_fn_request_factory_reset(void);
bool beta_fn_action(unsigned command, bool down);
/* Captured routes can belong to an older asynchronously replaced Fn object. */
bool beta_fn_keyboard_held(unsigned usage);
/* The caller masks interrupts across the system snapshot or setter. */
unsigned beta_fn_system_os(void);
bool beta_fn_system_set(unsigned field, bool enabled);
void beta_fn_actions_factory_reset(void);
bool beta_fn_routes_idle(void);
void beta_fn_transport_init(void);
void beta_fn_transport_reset(void);
bool beta_fn_transport_tick(void);
uint8_t beta_fn_observe_indicators(void);
void beta_fn_brightness_intent(unsigned command);

#endif
