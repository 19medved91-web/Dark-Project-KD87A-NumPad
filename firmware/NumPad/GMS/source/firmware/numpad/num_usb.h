#ifndef MEDVED_NUM_USB_H
#define MEDVED_NUM_USB_H
#include <stdint.h>

#define NUM_USB_VID 0x0c45u
#define NUM_USB_PID 0x8006u
#define NUM_USB_CONTROL_INTERFACE 2u
#define NUM_USB_KEYS_INTERFACE 0u
#define NUM_USB_LAMP_INTERFACE 1u

extern const uint8_t num_usb_device_descriptor[18];
extern const uint8_t num_usb_configuration_descriptor[84];
const uint8_t *num_usb_descriptor(uint8_t type, uint8_t index,
                                  uint8_t interface, uint16_t *size);
void num_usb_state_reset(void);
void num_usb_invalidate_reports(void);
void num_usb_refresh_reports(void);
uint16_t num_usb_get_report(uint8_t interface, uint8_t type, uint8_t id,
                             uint8_t *data, uint16_t capacity);
uint8_t num_usb_set_report(uint8_t interface, uint8_t type, uint8_t id,
                            const uint8_t *data, uint16_t size);
void num_usb_set_idle(uint8_t id, uint8_t duration);
uint8_t num_usb_get_idle(uint8_t id);
uint8_t num_usb_numlock_on(void);
uint8_t num_usb_numlock_valid(void);
void num_usb_service(uint32_t now);

/* GMS native HFD is armed by its original MI2/Report0 control command.
 * Its acknowledged status stage is owned by USB IRQ1, which enters the native
 * ROM trampoline in the original exception context. No foreground handoff. */
void num_usb_request_stock_boot(void);
void num_usb_control_status_complete(void);
void num_usb_control_abort(void);
uint8_t num_usb_boot_ready(void);
#endif
