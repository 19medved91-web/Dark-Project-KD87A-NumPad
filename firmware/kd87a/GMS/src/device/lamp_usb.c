#include <stdbool.h>
#include <stdint.h>
#include "lamp_usb.h"
#include "lamp_descriptors.h"
#include "nor_clear.h"
#include "windows_lighting.h"
#include "sram_layout.h"

#define RAM8(address) (*(volatile uint8_t *)(uintptr_t)(address))
#define RAM32(address) (*(volatile uint32_t *)(uintptr_t)(address))
#define NATIVE(address, type) ((type)(uintptr_t)((address) | 1u))
#define SETUP_BYTE(index) RAM8(0x200012C4u + (index))
#define EP0_FLAGS RAM32(0x200012D4u)

typedef struct {
    uint32_t setup_first, setup_second;
    uint16_t out_length;
    uint8_t out_id, get_id, idle;
    bool get_pending;
    uint8_t data[64];
} LampUsb;

#define usb (*(LampUsb *)(uintptr_t)0x20007F10u)
_Static_assert(BETA_WINDOWS_STATE_END <= 0x20007F10u &&
               0x20007F10u + sizeof(LampUsb) <= BETA_RGB_LEVELS_ADDRESS,
               "Lamp USB state exceeds its SRAM allocation");

static unsigned setup_length(void)
{
    return SETUP_BYTE(6) | (unsigned)SETUP_BYTE(7) << 8;
}

static unsigned setup_index(void)
{
    return SETUP_BYTE(4) | (unsigned)SETUP_BYTE(5) << 8;
}

static unsigned setup_value(void)
{
    return SETUP_BYTE(2) | (unsigned)SETUP_BYTE(3) << 8;
}

static bool configured(void)
{
    return RAM32(0x200012CCu) == 1;
}

static void remember_setup(void)
{
    usb.setup_first = RAM32(0x200012C4u);
    usb.setup_second = RAM32(0x200012C8u);
}

static bool same_setup(void)
{
    return usb.setup_first == RAM32(0x200012C4u) &&
           usb.setup_second == RAM32(0x200012C8u);
}

void beta_lamp_usb_new_setup(void)
{
    usb.out_id = 0;
    usb.get_pending = false;
    usb.get_id = 0;
    beta_windows_get_cancel();
}

void beta_lamp_usb_reset(void)
{
    beta_lamp_usb_new_setup();
    usb.idle = 0;
    RAM8(0x20000015u) = 0;
}

static void packet(unsigned length)
{
    NATIVE(0x12B6u, void (*)(unsigned, unsigned))(0, length);
}

static void acknowledge(void)
{
    EP0_FLAGS |= 1u << 16;
    packet(0);
}

static unsigned reject(void)
{
    beta_lamp_usb_new_setup();
    NATIVE(0x0FD6u, void (*)(unsigned))(0);
    return 1;
}

static void reply(unsigned count)
{
    const unsigned requested = setup_length();
    if (count > requested) count = requested;
    // EP0 SRAM accepts whole words. Zero just the padding of the final word.
    for (unsigned i = count; (i & 3u) != 0; ++i) usb.data[i] = 0;
    for (unsigned offset = 0; offset < count; offset += 4) {
        const uint32_t word = (uint32_t)usb.data[offset] |
            (uint32_t)usb.data[offset + 1] << 8 |
            (uint32_t)usb.data[offset + 2] << 16 |
            (uint32_t)usb.data[offset + 3] << 24;
        NATIVE(0x1374u, void (*)(unsigned, uint32_t))(offset, word);
    }
    RAM32(0x2000001Cu) = 0;
    RAM32(0x2000002Cu) = count;
    EP0_FLAGS |= 1u << 15;
    packet(count);
}

static void reply_zero(unsigned count)
{
    for (unsigned i = 0; i < count; ++i) usb.data[i] = 0;
    reply(count);
}

static void descriptor(const uint8_t *data, unsigned count)
{
    RAM32(0x20000018u) = (uint32_t)(uintptr_t)data;
    RAM32(0x2000001Cu) = count;
    RAM32(0x2000002Cu) = 0;
    EP0_FLAGS |= 1u << 15;
    NATIVE(0x15EEu, void (*)(void))();
}

unsigned beta_lamp_descriptor_request(void)
{
    const unsigned request_type = SETUP_BYTE(0);
    const unsigned value = setup_value();
    if (SETUP_BYTE(1) != 6) return 0;
    if (request_type == 0x80 && value == 0x0200 && setup_index() == 0) {
        descriptor(beta_lamp_configuration, BETA_LAMP_CONFIGURATION_BYTES);
        return 1;
    }
    if (request_type != 0x81 || setup_index() != BETA_LAMP_INTERFACE) return 0;
    if (value == 0x2100) descriptor(beta_lamp_hid_descriptor, 9);
    else if (value == 0x2200) descriptor(beta_lamp_report_descriptor, BETA_LAMP_REPORT_DESCRIPTOR_BYTES);
    else return reject();
    return 1;
}

unsigned beta_lamp_standard_request(void)
{
    const unsigned index = setup_index(), value = setup_value();
    const unsigned request_type = SETUP_BYTE(0), request = SETUP_BYTE(1);
    const unsigned length = setup_length();
    if (request_type == 0 && request == 9 && value <= 1 && index == 0 &&
        length == 0 && (EP0_FLAGS & (1u << 5)) != 0) {
        /* Native SET_CONFIGURATION changes the connection generation. */
        beta_windows_reset();
        return 0;
    }
    if (index == BETA_LAMP_INTERFACE && (request_type & 0x7f) == 1) {
        if (request_type == 0x81 && request == 6) return 0;
        if (!configured()) return reject();
        if (request_type == 0x81 && value == 0 &&
            ((request == 10 && length == 1) || (request == 0 && length == 2))) {
            reply_zero(length);
        } else if (request_type == 1 && request == 11 && value == 0 && length == 0) {
            acknowledge();
        } else return reject();
        return 1;
    }
    if ((request_type & 0x7f) != 2) return 0;
    if (index == 0x03u) return reject();
    if (index != BETA_LAMP_ENDPOINT) return 0;
    if (!configured() || value != 0) return reject();
    if (request_type == 0x82 && request == 0 && length == 2) {
        usb.data[0] = RAM8(0x20000015u);
        usb.data[1] = 0;
        reply(2);
    } else if (request_type == 2 && length == 0 && (request == 1 || request == 3)) {
        const bool halt = request == 3;
        RAM8(0x20000015u) = halt;
        if (!halt) NATIVE(0x1284u, void (*)(unsigned))(5);
        RAM32(0x4005C02Cu) = halt ? 0xe0000000u : 0x80000000u;
        acknowledge();
    } else return reject();
    return 1;
}

static unsigned report_size(unsigned id)
{
    static const uint8_t sizes[] = {23, 3, 30, 51, 10, 2};
    return id >= 16 && id <= 21 ? sizes[id - 16] : 0;
}

unsigned beta_lamp_class_request(void)
{
    if (setup_index() != BETA_LAMP_INTERFACE) return 0;
    if (!configured()) return reject();
    const unsigned id = SETUP_BYTE(2), type = SETUP_BYTE(3);
    const unsigned request_type = SETUP_BYTE(0), request = SETUP_BYTE(1);
    const unsigned length = setup_length();
    /* MI4 cannot complete or enter BOOT through an earlier native Feature. */
    RAM8(0x200012EAu) = 0;
    if (request_type == 0xA1 && request == 1 && type == 3 && length != 0 && length <= 64) {
        const unsigned count = beta_windows_get_report(id, usb.data);
        if (count == 0 || count > 64) return reject();
        remember_setup();
        usb.get_id = length >= count ? (uint8_t)id : 0;
        usb.get_pending = true;
        reply(count);
    } else if (request_type == 0x21 && request == 9 && type == 3 &&
               (id == 17 || id == 19 || id == 20 || id == 21) &&
               length >= report_size(id) && length <= 64) {
        remember_setup();
        usb.out_id = (uint8_t)id;
        usb.out_length = (uint16_t)length;
        acknowledge();
    } else if (request_type == 0x21 && request == 10 && length == 0 &&
               (id == 0 || report_size(id) != 0)) {
        usb.idle = (uint8_t)type;
        acknowledge();
    } else if (request_type == 0xA1 && request == 2 && length == 1 && type == 0 &&
               (id == 0 || report_size(id) != 0)) {
        usb.data[0] = usb.idle;
        reply(1);
    } else return reject();
    return 1;
}

unsigned beta_lamp_out_complete(void)
{
    if (usb.out_id == 0 && !usb.get_pending) return 0;
    RAM32(0x4005C008u) = 1u << 21;
    const unsigned count = RAM32(0x4005C018u) & 127u;
    if (!configured() || !same_setup()) return reject();
    if (usb.get_pending) {
        const unsigned id = usb.get_id;
        usb.get_pending = false;
        usb.get_id = 0;
        if (count != 0 || RAM32(0x2000001Cu) != 0) return reject();
        if (id != 0) beta_windows_get_complete(id);
        else beta_windows_get_cancel();
        /* Exact native successful control-read STATUS OUT cleanup. */
        if ((RAM32(0x4005C004u) & (1u << 24)) == 0) RAM32(0x4005C018u) |= 1u << 27;
        EP0_FLAGS &= ~(1u << 15);
        return 1;
    }
    const unsigned id = usb.out_id;
    usb.out_id = 0;
    if (count != usb.out_length || count > 64) return reject();
    for (unsigned offset = 0; offset < count; offset += 4) {
        NATIVE(0x1358u, void (*)(unsigned))(offset);
        const uint32_t word = RAM32(0x20000034u);
        for (unsigned byte = 0; byte < 4 && offset + byte < count; ++byte) {
            usb.data[offset + byte] = (uint8_t)(word >> (byte * 8));
        }
    }
    if (beta_nor_clear_locked() || !beta_windows_set_report(id, usb.data, count)) return reject();
    EP0_FLAGS &= ~(1u << 15);
    acknowledge();
    return 1;
}
