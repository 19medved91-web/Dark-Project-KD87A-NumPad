#include "num_runtime.h"
#include "num_keys.h"
#include "num_peer.h"
#include "num_platform.h"
#include "num_usb.h"
#include "rgb.h"
#include "num_rgb_store.h"

static uint8_t initialized;

uint8_t num_runtime_init(uint32_t session, uint32_t now) {
    initialized = num_peer_init(session, now);
    if (!initialized) return 0u;
    num_rgb_init(); num_keys_init(now); num_usb_state_reset();
    num_rgb_store_init();
    return 1u;
}

void num_runtime_step(void) {
    if (!initialized) return;
    num_platform_usb_poll();
    if (num_usb_boot_ready()) {
        num_rgb_shutdown();
        num_platform_enter_stock_boot();
    }
    /* Control transfers can restore an effect before we observe the matrix.
     * Debounce must start at that observation, not before the USB work. */
    uint32_t now = num_platform_millis();
    num_keys_scan(now);
    num_usb_service(now);
    num_rgb_step(now);
    num_rgb_store_service(now);
}

void medved_numpad_run(void) {
    num_platform_init();
    uint32_t now = num_platform_millis();
    if (num_runtime_init(num_platform_boot_session(), now)) {
        num_platform_usb_init();
        for (;;) { num_runtime_step(); num_platform_wait(); }
    }
    for (;;) num_platform_wait(); /* A zero generation never publishes validity. */
}
