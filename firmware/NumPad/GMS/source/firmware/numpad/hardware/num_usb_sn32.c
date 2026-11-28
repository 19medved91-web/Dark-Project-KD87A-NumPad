/* Controller/FIFO/EP0 mechanisms ported from the confirmed Work baseline.
 * Existing clean descriptors, HID state, stock parser and boot status gate stay
 * authoritative. SONiX v2.4 ch13 defines the MMIO used here.
 * USB IRQ defers work to poll so protocol callbacks share the runtime context. */
#include "sn32f248b.h"
#include "../num_platform.h"
#include "../num_usb.h"
#include "../lamp_num.h"
#include "../num_key_events.h"
#include "num_boot_commands.h"

#define UREG(offset) SN32_REG32(SN32_USB_BASE + (offset))
#define U_INTEN UREG(0x00u)
#define U_STATUS UREG(0x04u)
#define U_CLEAR UREG(0x08u)
#define U_ADDR UREG(0x0cu)
#define U_CFG UREG(0x10u)
#define U_SIGNAL UREG(0x14u)
#define U_EP0 UREG(0x18u)
#define U_EP1 UREG(0x1cu)
#define U_EP2 UREG(0x20u)
#define U_EP3 UREG(0x24u)
#define U_TOGGLE UREG(0x3cu)
#define U_BUF1 UREG(0x48u)
#define U_BUF2 UREG(0x4cu)
#define U_BUF3 UREG(0x50u)
#define U_PHY UREG(0x64u)
#define U_PHY2 UREG(0x6cu)
#define U_RADDR UREG(0x78u)
#define U_RDATA UREG(0x7cu)
#define U_RSTATUS UREG(0x80u)
/* Native GMS E1A/E36 uses the first official bidirectional FIFO portal.
 * The248B second84/88/8C portal also exists; it is not a different USB IP. */
#define U_WADDR UREG(0x78u)
#define U_WDATA UREG(0x7cu)
#define U_WSTATUS UREG(0x80u)

#define EV_RESET (1u << 31)
#define EV_SUSPEND (1u << 30)
#define EV_RESUME (1u << 29)
#define EV_SOF (1u << 26)
#define EV_WAKE (1u << 25)
#define EV_PRESETUP (1u << 24)
#define EV_SETUP (1u << 23)
#define EV_IN (1u << 22)
#define EV_OUT (1u << 21)
#define EV_EP1 (1u << 8)
#define EV_EP2 (1u << 9)
#define EV_EP3 (1u << 10)
#define EV_EP0_ERRORS ((1u << 20) | (1u << 19) | (1u << 18) | (1u << 17))
#define EV_CLEARABLE (EV_RESET | EV_RESUME | EV_SOF | EV_WAKE | EV_PRESETUP | EV_SETUP | EV_IN | EV_OUT | EV_EP0_ERRORS | 0x0f0fu)
#define INT_BUS (1u << 31)
#define INT_USB (1u << 29)
#define INT_ACK (1u << 4)
#define CFG_BASE ((1u << 31) | (1u << 30) | (1u << 28) | (1u << 27))
#define CFG_PULLUP (1u << 29)
#define EP_ENABLE (1u << 31)
#define EP_ACK (1u << 29)
#define EP_STALL (3u << 29)
#define EP0_PACKET 64u
#define EP1_OFFSET 0x40u
#define EP2_OFFSET 0x80u
#define USB_IRQ_MASK (1u << SN32_USB_IRQ)

typedef struct {
    uint8_t request_type, request;
    uint16_t value, index, length;
} UsbSetup;
_Static_assert(sizeof(UsbSetup) == 8u, "USB SETUP must be eight bytes");
enum ControlStage { CONTROL_IDLE, CONTROL_IN, CONTROL_OUT, STATUS_IN, STATUS_OUT };
static UsbSetup setup;
static volatile enum ControlStage stage;
static const uint8_t *in_data;
static uint16_t in_length, in_offset, in_flight;
static uint16_t out_length, out_offset;
static uint8_t need_zlp, configured, address_pending, config_pending;
static uint8_t next_address, next_config, busy[2], halted[2];
static uint8_t report_in[64], report_out[64];
static uint8_t small_reply[2];
static volatile uint8_t irq_pending;

static void fifo_read(uint8_t offset, uint8_t *data, uint8_t length) {
    uint8_t position = 0u;
    while (position < length) {
        U_RADDR = (uint32_t)offset + position;
        U_RSTATUS = 2u;
        while (U_RSTATUS & 2u) {}
        uint32_t word = U_RDATA;
        for (uint8_t i = 0u; i < 4u && position < length; ++i, ++position)
            data[position] = (uint8_t)(word >> (8u * i));
    }
}
static void fifo_write(uint8_t offset, const uint8_t *data, uint8_t length) {
    uint8_t position = 0u;
    while (position < length) {
        uint32_t word = 0u;
        for (uint8_t i = 0u; i < 4u && (uint16_t)position + i < length; ++i)
            word |= (uint32_t)data[position + i] << (8u * i);
        U_WADDR = (uint32_t)offset + position;
        U_WDATA = word;
        U_WSTATUS = 1u;
        while (U_WSTATUS & 1u) {}
        position = (uint8_t)(position + 4u);
    }
}
static void control_reset(void) {
    stage = CONTROL_IDLE;
    in_data = 0;
    in_length = in_offset = in_flight = out_length = out_offset = 0u;
    need_zlp = 0u;
}
static void control_stall(void) {
    U_EP0 = EP_ENABLE | EP_STALL;
    control_reset();
    num_usb_control_abort();
}
static void arm_out(void) { U_EP0 = EP_ENABLE | EP_ACK; }
static void status_in(void) {
    /* Publish the complete captured HFD bytes/setup before IRQ sees its stage. */
    __asm volatile("" ::: "memory");
    stage = STATUS_IN; U_EP0 = EP_ENABLE | EP_ACK;
}
static void send_next(void) {
    if (in_offset < in_length) {
        uint16_t remaining = (uint16_t)(in_length - in_offset);
        uint8_t length = (uint8_t)(remaining > EP0_PACKET ? EP0_PACKET : remaining);
        fifo_write(0u, in_data + in_offset, length);
        in_flight = length;
        U_EP0 = EP_ENABLE | EP_ACK | length;
    } else if (need_zlp) {
        need_zlp = 0u;
        in_flight = 0u;
        U_EP0 = EP_ENABLE | EP_ACK;
    } else {
        stage = STATUS_OUT;
        arm_out();
    }
}
static void start_in(const uint8_t *data, uint16_t available, uint16_t requested) {
    uint16_t length = available < requested ? available : requested;
    in_data = data; in_length = length; in_offset = in_flight = 0u;
    need_zlp = (uint8_t)(length < requested && (length % EP0_PACKET) == 0u);
    stage = CONTROL_IN;
    if (requested == 0u) { stage = STATUS_OUT; arm_out(); }
    else send_next();
}
static void apply_config(uint8_t value) {
    configured = value;
    busy[0] = busy[1] = halted[0] = halted[1] = 0u;
    U_CFG &= ~7u; /* EP1/EP2 unchanged; isolated LampArray EP3 is also IN. */
    U_BUF1 = EP1_OFFSET;
    U_BUF2 = EP2_OFFSET;
    U_BUF3 = 0xc0u; /* SN32F248B v2.4 p141: independent EP3 SRAM offset. */
    U_TOGGLE = 0u;
    U_EP1 = value ? EP_ENABLE : 0u;
    U_EP2 = value ? EP_ENABLE : 0u;
    U_EP3 = value ? EP_ENABLE : 0u;
    num_usb_state_reset();
}
static void commit_status(void) {
    if (address_pending) {
        address_pending = 0u;
        U_ADDR = next_address;
    }
    if (config_pending) {
        config_pending = 0u;
        apply_config(next_config);
    }
    num_usb_control_status_complete();
}
static int endpoint_index(uint16_t endpoint) {
    if (endpoint == 0x81u) return 0;
    if (endpoint == 0x82u) return 1;
    if (endpoint == 0x83u) return 2;
    return -1;
}
static void setup_standard(void) {
    uint8_t rt = setup.request_type;
    uint8_t recipient = (uint8_t)(rt & 0x1fu);
    uint8_t direction = (uint8_t)(rt & 0x80u);
    switch (setup.request) {
    case 6u: { /* GET_DESCRIPTOR */
        uint8_t type = (uint8_t)(setup.value >> 8);
        uint16_t size;
        if (!direction || (recipient != 0u && recipient != 1u) ||
            ((type == 0x21u || type == 0x22u) && setup.index > 2u)) break;
        const uint8_t *data = num_usb_descriptor(type, (uint8_t)setup.value,
                                                (uint8_t)setup.index, &size);
        if (!data) break;
        start_in(data, size, setup.length); return;
    }
    case 5u: /* SET_ADDRESS: commit only after the status IN ACK. */
        if (rt != 0u || setup.value > 127u || setup.index || setup.length) break;
        next_address = (uint8_t)setup.value; address_pending = 1u;
        status_in(); return;
    case 8u:
        if (rt != 0x80u || setup.value || setup.index || setup.length != 1u) break;
        small_reply[0] = configured;
        start_in(small_reply, 1u, 1u); return;
    case 9u:
        if (rt != 0u || setup.value > 1u || setup.index || setup.length) break;
        next_config = (uint8_t)setup.value; config_pending = 1u;
        status_in(); return;
    case 10u:
        if (rt != 0x81u || !configured || setup.value || setup.index > 2u || setup.length != 1u) break;
        small_reply[0] = 0u;
        start_in(small_reply, 1u, 1u); return;
    case 11u:
        if (rt != 1u || !configured || setup.value || setup.index > 2u || setup.length) break;
        status_in(); return;
    case 0u: { /* GET_STATUS */
        int ep = endpoint_index(setup.index);
        if (!direction || setup.value || setup.length != 2u || recipient > 2u) break;
        if ((recipient == 0u && setup.index) ||
            (recipient == 1u && (!configured || setup.index > 2u)) ||
            (recipient == 2u && setup.index != 0u && setup.index != 0x80u && ep < 0)) break;
        small_reply[0] = (uint8_t)((recipient == 2u && ep >= 0) ?
            (ep == 2 ? num_lamp_endpoint_halted : halted[ep]) : 0u);
        small_reply[1] = 0u;
        start_in(small_reply, 2u, 2u); return;
    }
    case 1u: case 3u: { /* CLEAR/SET_FEATURE ENDPOINT_HALT only. */
        int ep = endpoint_index(setup.index);
        if (rt != 2u || !configured || setup.value || setup.length || ep < 0) break;
        if(ep==2) {
            num_lamp_endpoint_halted=(uint8_t)(setup.request==3u);
            if(!num_lamp_endpoint_halted)U_TOGGLE&=~4u;
            U_EP3=EP_ENABLE|(num_lamp_endpoint_halted?EP_STALL:0u);
            status_in();return;
        }
        halted[ep] = (uint8_t)(setup.request == 3u);
        busy[ep] = 0u;
        if (ep == 0) num_usb_invalidate_reports();
        else num_key_events_transport_flushed();
        if (!halted[ep]) U_TOGGLE &= ~(1u << (unsigned)ep);
        if (ep == 0) U_EP1 = EP_ENABLE | (halted[ep] ? EP_STALL : 0u);
        else U_EP2 = EP_ENABLE | (halted[ep] ? EP_STALL : 0u);
        status_in(); return;
    }
    default: break;
    }
    control_stall();
}
static void setup_hid(void) {
    uint8_t rt = setup.request_type;
    uint8_t interface = (uint8_t)setup.index;
    uint8_t id = (uint8_t)setup.value;
    if (!configured || setup.index > 2u) { control_stall(); return; }
    switch (setup.request) {
    case 1u: { /* GET_REPORT */
        if (rt != 0xa1u) break;
        uint16_t size = num_usb_get_report(interface, (uint8_t)(setup.value >> 8),
                                           id, report_in, sizeof report_in);
        if (!size) break;
        start_in(report_in, size, setup.length); return;
    }
    case 9u: /* SET_REPORT: all data is delivered to the existing clean layer. */
        if (rt != 0x21u || setup.length == 0u || setup.length > sizeof report_out) break;
        out_length = setup.length; out_offset = 0u; stage = CONTROL_OUT;
        arm_out(); return;
    case 2u:
        if (rt != 0xa1u || setup.length != 1u || (setup.value >> 8) != 0u) break;
        small_reply[0] = interface == NUM_USB_KEYS_INTERFACE ? num_usb_get_idle(id) : 0u;
        start_in(small_reply, 1u, 1u); return;
    case 10u:
        if (rt != 0x21u || setup.length) break;
        if (interface == NUM_USB_KEYS_INTERFACE) num_usb_set_idle(id, (uint8_t)(setup.value >> 8));
        status_in(); return;
    default: break;
    }
    control_stall();
}
static void handle_setup(void) {
    uint8_t type = (uint8_t)(setup.request_type & 0x60u);
    if (type == 0u) setup_standard();
    else if (type == 0x20u && (setup.request_type & 0x1fu) == 1u) setup_hid();
    else control_stall();
}
static void reset_bus(void) {
    configured = address_pending = config_pending = next_address = next_config = 0u;
    busy[0] = busy[1] = halted[0] = halted[1] = 0u;
    control_reset();
    num_usb_state_reset();
    U_ADDR = 0u; U_TOGGLE = 0u;
    U_EP0 = EP_ENABLE; U_EP1 = U_EP2 = 0u;
    U_EP3 = 0u;U_BUF3 = 0xc0u;
    U_BUF1 = EP1_OFFSET; U_BUF2 = EP2_OFFSET;
}
static uint8_t native_hfd_status(void) {
    /* Factory1652/1488/1406: Feature0 onMI2, complete64B payload, magic
     * rechecked at the IN ACK. A newer SETUP/reset/stall cancels this arm. */
    return (uint8_t)(stage == STATUS_IN && num_usb_boot_ready() &&
        setup.request_type == 0x21u && setup.request == 9u &&
        setup.value == 0x0300u && setup.index == NUM_USB_CONTROL_INTERFACE &&
        setup.length == 64u && out_length == 64u && out_offset == 64u &&
        is_hfd_boot_command(report_out));
}
static void service_events(void) {
    for (unsigned attempts = 0u; attempts < 32u; ++attempts) {
        uint32_t events = U_STATUS;
        if (events & EV_RESET) { U_CLEAR = EV_RESET; reset_bus(); continue; }
        if (events & EV_EP0_ERRORS) num_usb_control_abort();
        if ((events & EV_IN) && native_hfd_status()) {
            /* The factory ROM entry is Handler-mode USBIRQ1, not foreground.
             * Leave IN ACK pending, including when coalesced with SETUP. */
            SN32_NVIC_ISER = USB_IRQ_MASK;
            return;
        }
        /* BUS_SUSPEND has no write-clear bit. Mask its bus IRQ while idle and
         * keep polling; this does not enter an MCU sleep mode. */
        if ((events & EV_SUSPEND) && !(events & EV_RESUME)) U_INTEN &= ~INT_BUS;
        if (events & (EV_RESUME | EV_WAKE)) {
            U_CLEAR = events & (EV_RESUME | EV_WAKE);
            U_INTEN |= INT_BUS;
        }
        if (events & EV_EP1) { U_CLEAR = EV_EP1; busy[0] = 0u; }
        if (events & EV_EP2) { U_CLEAR = EV_EP2; busy[1] = 0u; }
        if (events & EV_EP3) U_CLEAR = EV_EP3;
        if (events & EV_SETUP) {
            /* SN32F248B v2.4 pp142/144: IN ACK and SETUP are independent
             * W1C events. Retire the completed old status before clearing it
             * with a newer SETUP; an unacknowledged transfer still aborts. */
            if (stage == STATUS_IN && (events & EV_IN)) commit_status();
            U_CLEAR = EV_PRESETUP | EV_SETUP | EV_IN | EV_OUT | EV_EP0_ERRORS;
            control_reset();
            address_pending = config_pending = 0u;
            num_usb_control_abort();
            fifo_read(0u, (uint8_t *)&setup, sizeof setup);
            if (U_STATUS & (EV_PRESETUP | EV_SETUP)) continue;
            handle_setup(); continue;
        }
        if (events & EV_OUT) {
            U_CLEAR = EV_OUT;
            uint8_t received = (uint8_t)(U_EP0 & 0x7fu);
            if (stage == STATUS_OUT) {
                if (received) control_stall();
                else { control_reset(); commit_status(); U_EP0 = EP_ENABLE; }
            } else if (stage == CONTROL_OUT) {
                uint16_t remaining = (uint16_t)(out_length - out_offset);
                if (received == 0u || received > EP0_PACKET || received > remaining) control_stall();
                else {
                    fifo_read(0u, report_out + out_offset, received);
                    out_offset = (uint16_t)(out_offset + received);
                    if (out_offset == out_length) {
                        if (num_usb_set_report((uint8_t)setup.index, (uint8_t)(setup.value >> 8),
                                               (uint8_t)setup.value, report_out, out_length)) status_in();
                        else control_stall();
                    } else if (received < EP0_PACKET) control_stall();
                    else arm_out();
                }
            } else control_stall();
            continue;
        }
        if (events & EV_IN) {
            U_CLEAR = EV_IN;
            if (stage == STATUS_IN) { control_reset(); commit_status(); U_EP0 = EP_ENABLE; }
            else if (stage == CONTROL_IN) {
                in_offset = (uint16_t)(in_offset + in_flight); in_flight = 0u;
                send_next();
            }
            continue;
        }
        if (events & EV_EP0_ERRORS) U_CLEAR = events & EV_EP0_ERRORS;
        break;
    }
}

void USB_IRQHandler(void) {
    uint32_t events = U_STATUS;
    if (events & (EV_RESET | EV_EP0_ERRORS)) num_usb_control_abort();
    if ((events & EV_IN) && native_hfd_status()) {
        /* Factory0B52->1406 clears only this ACK before its FIFO/trampoline.
         * No foreground callback consumes it or reopens a different transfer. */
        U_CLEAR = EV_IN;
        num_platform_enter_stock_boot();
    }
    SN32_NVIC_ICER = USB_IRQ_MASK;
    irq_pending = 1u;
}
void num_platform_usb_init(void) {
    SN32_SYS1_AHBCLKEN |= 1u << 4;
    U_INTEN = 0u;
    U_CFG = CFG_BASE;
    U_SIGNAL = 0u;
    U_PHY = 0x80000000u;
    U_PHY2 = 0x00004004u; /* Confirmed Work PHY setting. */
    U_CLEAR = EV_CLEARABLE;
    reset_bus();
    irq_pending = 0u;
    SN32_NVIC_ICPR = USB_IRQ_MASK;
    U_INTEN = INT_BUS | INT_USB | INT_ACK;
    SN32_NVIC_ISER = USB_IRQ_MASK;
    U_CFG |= CFG_PULLUP;
}
void num_platform_usb_poll(void) {
    /* Poll even without IRQ: a suspended bus may have its BUS IRQ masked. */
    service_events();
    if (irq_pending) {
        irq_pending = 0u;
        SN32_NVIC_ISER = USB_IRQ_MASK;
    }
}
uint8_t num_platform_usb_configured(void) { return configured; }
uint8_t num_platform_usb_ready(uint8_t endpoint) {
    int ep = endpoint_index(endpoint);
    if (!configured || ep < 0 || ep >= 2) return 0u;
    return (uint8_t)(!halted[ep] && !busy[ep]);
}
uint8_t num_platform_usb_send(uint8_t endpoint, const uint8_t *data, uint16_t size) {
    int ep = endpoint_index(endpoint);
    uint16_t maximum = ep == 0 ? 16u : 64u;
    if (!configured || !data || ep < 0 || ep >= 2 || halted[ep] || busy[ep] || size > maximum) return 0u;
    busy[ep] = 1u;
    fifo_write(ep == 0 ? EP1_OFFSET : EP2_OFFSET, data, (uint8_t)size);
    if (ep == 0) U_EP1 = EP_ENABLE | EP_ACK | size;
    else U_EP2 = EP_ENABLE | EP_ACK | size;
    return 1u;
}
void num_platform_usb_detach(void) {
    U_CFG &= ~CFG_PULLUP;
    U_INTEN = 0u;
    U_EP0 = U_EP1 = U_EP2 = 0u;
    U_EP3 = 0u;
    U_ADDR = 0u;
    U_CLEAR = EV_CLEARABLE;
    SN32_NVIC_ICER = USB_IRQ_MASK;
    SN32_NVIC_ICPR = USB_IRQ_MASK;
    configured = 0u;
}
