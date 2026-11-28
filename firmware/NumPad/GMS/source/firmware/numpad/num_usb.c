#include "num_usb.h"
#include "lamp_num.h"
#include "num_identity.h"
static const uint8_t lamp_report[] __attribute__((section(".lamp_rodata"))) = {
#include "../shared/lamp_descriptor.inc"
};
static const uint8_t lamp_hid[] __attribute__((section(".lamp_rodata"))) = {9,0x21,0x11,0x01,0,1,0x22,(uint8_t)sizeof lamp_report,(uint8_t)(sizeof lamp_report>>8)};
#include "num_keys.h"
#include "num_peer.h"
#include "num_platform.h"
#include "num_rgb_store.h"
#include "num_key_events.h"
#include "../compat/num_stock.h"

/* Preserve the factory GMS updater's MI2/FF13:1/Report0/Feature65 collection.
 * MI0 combines keyboard/media; MI1 is LampArray with numbered reports. */
static const uint8_t control_report[] = {
    0x06,0x13,0xff,0x09,0x01,0xa1,0x01,
    0x15,0x00,0x26,0xff,0x00,0x75,0x08,0x95,0x40,
    0x09,0x02,0x81,0x02,0x09,0x03,0x91,0x02,
    0x0a,0x00,0xff,0xb1,0x02,0xc0
};
static const uint8_t keys_report[] = {
    0x05,0x01,0x09,0x06,0xa1,0x01,0x85,0x01,
    0x05,0x07,0x19,0xe0,0x29,0xe7,0x15,0x00,0x25,0x01,
    0x75,0x01,0x95,0x08,0x81,0x02,
    0x75,0x08,0x95,0x01,0x81,0x01,
    0x05,0x08,0x19,0x01,0x29,0x05,0x75,0x01,0x95,0x05,0x91,0x02,
    0x75,0x03,0x95,0x01,0x91,0x01,
    0x05,0x07,0x19,0x00,0x29,0x65,0x15,0x00,0x25,0x65,
    0x75,0x08,0x95,0x06,0x81,0x00,0xc0,
    0x05,0x0c,0x09,0x01,0xa1,0x01,0x85,0x02,
    0x09,0xcd,0x09,0xb6,0x09,0xb5,0x09,0xe2,
    0x15,0x00,0x25,0x01,0x75,0x01,0x95,0x04,0x81,0x02,
    0x75,0x04,0x95,0x01,0x81,0x01,0xc0
};
const uint8_t num_usb_device_descriptor[18] = {
    18,1,0x01,0x02,0,0,0,64,0x45,0x0c,0x06,0x80,0x00,0x15,1,2,3,1
};
const uint8_t num_usb_configuration_descriptor[84] = {
    9,2,84,0,3,1,0,0x80,250,
    9,4,0,0,1,3,0,0,0,
    9,0x21,0x11,0x01,0,1,0x22,(uint8_t)sizeof keys_report,0,
    7,5,0x81,3,16,0,1,
    9,4,1,0,1,3,0,0,2,
    9,0x21,0x11,0x01,0,1,0x22,(uint8_t)sizeof lamp_report,(uint8_t)(sizeof lamp_report>>8),
    7,5,0x83,3,8,0,10,
    9,4,2,0,1,3,0,0,0,
    9,0x21,0x11,0x01,0,1,0x22,(uint8_t)sizeof control_report,0,
    7,5,0x82,3,64,0,1
};
static const uint8_t language_string[] = {4,3,0x09,0x04};
static const uint8_t manufacturer_string[] = {
    14,3,'M',0,'E',0,'D',0,'V',0,'E',0,'D',0
};
static const uint8_t product_string[] = {
    30,3,'G',0,'M',0,'S',0,' ',0,'s',0,'t',0,'a',0,'b',0,'l',0,'e',0,' ',0,'1',0,'.',0,'5',0
};
static const uint8_t control_hid[] = {
    9,0x21,0x11,0x01,0,1,0x22,(uint8_t)sizeof control_report,0
};
static const uint8_t keys_hid[] = {
    9,0x21,0x11,0x01,0,1,0x22,(uint8_t)sizeof keys_report,0
};
_Static_assert(sizeof control_report < 256u, "HID report length high byte required");
_Static_assert(sizeof control_report == 30u, "Native GMS vendor report descriptor must remain30B");
_Static_assert(sizeof keys_report < 256u, "HID report length high byte required");

static uint8_t last_keyboard[9], last_consumer[2], led_output;
static uint8_t led_output_valid;
static uint8_t idle_duration[2];
static volatile uint8_t boot_requested;
static uint32_t last_sent[2];
static uint32_t serviced_bitmap;
static uint8_t reports_current;

static uint8_t same(const uint8_t *a, const uint8_t *b, uint8_t size) {
    for (uint8_t i = 0u; i < size; ++i) if (a[i] != b[i]) return 0u;
    return 1u;
}
static void copy(uint8_t *d, const uint8_t *s, uint8_t size) {
    for (uint8_t i = 0u; i < size; ++i) d[i] = s[i];
}

const uint8_t *num_usb_descriptor(uint8_t type, uint8_t index,
                                  uint8_t interface, uint16_t *size) {
    const uint8_t *result = 0;
    uint16_t length = 0u;
    if (type == 1u && index == 0u) {
        result = num_identity_device(); length = sizeof num_usb_device_descriptor;
    } else if (type == 2u && index == 0u) {
        result = num_usb_configuration_descriptor;
        length = sizeof num_usb_configuration_descriptor;
    } else if (type == 15u && index == 0u) {
        result = num_identity_bos(); length = num_identity_bos_length();
    } else if (type == 3u) {
        if (index == 0u) { result = language_string; length = sizeof language_string; }
        else if (index == 1u) { result = manufacturer_string; length = sizeof manufacturer_string; }
        else if (index == 2u || index == 4u) { result = product_string; length = sizeof product_string; }
        else if (index == 3u && num_identity_valid()) { result = num_identity_serial(); length = 34u; }
    } else if (type == 0x21u && index == 0u && interface == NUM_USB_LAMP_INTERFACE) {
        result=lamp_hid; length=sizeof lamp_hid;
    } else if (type == 0x22u && index == 0u && interface == NUM_USB_LAMP_INTERFACE) {
        result=lamp_report; length=sizeof lamp_report;
    } else if (type == 0x21u && index == 0u &&
               (interface == NUM_USB_KEYS_INTERFACE || interface == NUM_USB_CONTROL_INTERFACE)) {
        result = interface == NUM_USB_KEYS_INTERFACE ? keys_hid : control_hid; length = 9u;
    } else if (type == 0x22u && index == 0u &&
               (interface == NUM_USB_KEYS_INTERFACE || interface == NUM_USB_CONTROL_INTERFACE)) {
        result = interface == NUM_USB_KEYS_INTERFACE ? keys_report : control_report;
        length = interface == NUM_USB_KEYS_INTERFACE ? sizeof keys_report : sizeof control_report;
    }
    if (size) *size = length;
    return result;
}

void num_usb_invalidate_reports(void) {
    /* An endpoint flush can discard a queued report before its USB ACK.
     * Invalidate only the keyboard/media cache so the current keys retry. */
    for (uint8_t i = 0u; i < 9u; ++i) last_keyboard[i] = 0xffu;
    for (uint8_t i = 0u; i < 2u; ++i) last_consumer[i] = 0xffu;
    reports_current = 0u;
}

void num_usb_refresh_reports(void) { reports_current = 0u; }

void num_usb_state_reset(void) {
    num_key_events_reset();
    lamp_init(&num_lamp);
    lamp_gate(&num_lamp,num_rgb_store_windows_preferred());
    num_lamp_endpoint_halted=0u;
    num_identity_init();
    num_stock_init(); /* Discard partial stock OwnerDraw transfer. */
    num_usb_invalidate_reports();
    for (uint8_t i = 0u; i < 2u; ++i) {
        idle_duration[i] = 0u; last_sent[i] = 0u;
    }
    led_output = boot_requested = led_output_valid = 0u;
    num_peer_numlock(0u,0u);
}

uint16_t num_usb_get_report(uint8_t interface, uint8_t type, uint8_t id,
                             uint8_t *data, uint16_t capacity) {
    if (!data) return 0u;
    if(interface==NUM_USB_LAMP_INTERFACE && type==3u)return lamp_get(&num_lamp,num_lamp_positions,id,data,capacity);
    if (interface == NUM_USB_CONTROL_INTERFACE && id == 0u && (type == 1u || type == 3u) && capacity >= 64u) {
        if(num_key_events_reply(data))return 64u;
        num_stock_report_in(data); return 64u;
    }
    if (interface == NUM_USB_KEYS_INTERFACE && type == 1u) {
        uint8_t keyboard[9], consumer[2];
        num_keys_reports(keyboard, consumer);
        if (id == 1u && capacity >= 9u) { copy(data,keyboard,9u); return 9u; }
        if (id == 2u && capacity >= 2u) { copy(data,consumer,2u); return 2u; }
    }
    if (interface == NUM_USB_KEYS_INTERFACE && type == 2u && id == 1u && capacity >= 2u) {
        data[0] = 1u; data[1] = led_output; return 2u;
    }
    return 0u;
}

uint8_t num_usb_set_report(uint8_t interface, uint8_t type, uint8_t id,
                            const uint8_t *data, uint16_t size) {
    if (!data) return 0u;
    if(interface==NUM_USB_LAMP_INTERFACE && type==3u)return lamp_set(&num_lamp,id,data,size);
    if (interface == NUM_USB_CONTROL_INTERFACE && id == 0u && (type == 2u || type == 3u) && size == 64u) {
        /* Factory HFD is a Feature transaction, never an Output shortcut. */
        if (type == 3u && num_platform_ff13_control(data)) return 1u;
        if(num_key_events_control(data))return 1u;
        num_key_events_reply_release();
        return num_stock_report_out(data);
    }
    if (interface == NUM_USB_KEYS_INTERFACE && type == 2u && id == 1u &&
        (size == 1u || (size == 2u && data[0] == 1u))) {
        /* The donor's OS NumLock LED path accepts the payload with or without
         * the numbered-report prefix; descriptors and key reports are intact. */
        led_output = (uint8_t)(data[size - 1u] & 0x1fu);
        led_output_valid = 1u;
        num_peer_numlock((uint8_t)(led_output & 1u),led_output_valid);
        return 1u;
    }
    return 0u;
}

void num_usb_set_idle(uint8_t id, uint8_t duration) {
    if (id == 0u || id == 1u) idle_duration[0] = duration;
    if (id == 0u || id == 2u) idle_duration[1] = duration;
}
uint8_t num_usb_get_idle(uint8_t id) {
    return id == 2u ? idle_duration[1] : idle_duration[0];
}
uint8_t num_usb_numlock_on(void) { return (uint8_t)(led_output & 1u); }
uint8_t num_usb_numlock_valid(void) { return led_output_valid; }
void num_usb_service(uint32_t now) {
    if (!num_platform_usb_configured()) return;
    num_key_events_service(now);
    uint32_t bitmap = num_keys_bitmap();
    uint8_t keyboard_idle = (uint8_t)(idle_duration[0] &&
        now - last_sent[0] >= (uint32_t)idle_duration[0] * 4u);
    uint8_t consumer_idle = (uint8_t)(idle_duration[1] &&
        now - last_sent[1] >= (uint32_t)idle_duration[1] * 4u);
    if (reports_current && bitmap == serviced_bitmap && !keyboard_idle && !consumer_idle) return;
    /* Keep the retry pending without rebuilding 21 keys while EP1 is busy
     * or halted. After its ACK/clear, build the latest observed bitmap. */
    if (!num_platform_usb_ready(0x81u)) {
        reports_current = 0u;
        return;
    }
    uint8_t keyboard[9], consumer[2];
    num_keys_reports(keyboard, consumer);
    reports_current = 1u;
    serviced_bitmap = bitmap;
    if (!same(keyboard,last_keyboard,9u) || keyboard_idle) {
        if (num_platform_usb_send(0x81u,keyboard,9u)) {
            copy(last_keyboard,keyboard,9u); last_sent[0] = now;
        } else reports_current = 0u;
    }
    if (!same(consumer,last_consumer,2u) || consumer_idle) {
        if (num_platform_usb_send(0x81u,consumer,2u)) {
            copy(last_consumer,consumer,2u); last_sent[1] = now;
        } else reports_current = 0u;
    }
    if (reports_current) num_key_events_reports_published();
}
void num_usb_request_stock_boot(void) { boot_requested = 1u; }
void num_usb_control_status_complete(void) {
    /* Native GMS HFD ACK is consumed only by USB_IRQHandler, not foreground. */
}
void num_usb_control_abort(void) { boot_requested = 0u; }
uint8_t num_usb_boot_ready(void) { return boot_requested; }
