#include "sn32f248b.h"
#include "../num_platform.h"
#include "../num_usb.h"
#include "num_boot_commands.h"

/* Factory GMS HFD is armed at Feature reception; USB IRQ owns its IN ACK. */
uint8_t num_platform_ff13_control(const uint8_t report[64]) {
    if (!is_hfd_boot_command(report)) return 0u;
    num_usb_request_stock_boot();
    return 1u;
}

extern __attribute__((noreturn)) void num_gms_stock_rom_jump(uint32_t unused, uint32_t portal_status);

__attribute__((noreturn)) void num_platform_enter_stock_boot(void) {
    /* Called ONLY after native HFD STATUS_IN ACK inside USB IRQ1 (IPSR17).
     * Retire our added millisecond timebase only at this irreversible point.
     * No detach, CPSID, MSP/vector-key change or RGB/native PWM shutdown. */
    SN32_SYSTICK_CTRL = 0u;
    SN32_SYSTICK_VAL = 0u;
    SN32_REG32(0xe000ed04u) = 1u << 25; /* Clear pending SysTick. */
    /* Stock142C..143A -> E36 clears all256 USB FIFO bytes through the first
     * official portal. E6C literal is4005C018, hence absolute78/7C/80.
     * Preserve its final RWSTATUS read as r1 to the literal16B trampoline. */
    uint32_t status = 0u;
    for (uint32_t offset = 0u; offset < 256u; offset += 4u) {
        SN32_REG32(SN32_USB_BASE + 0x78u) = offset;
        SN32_REG32(SN32_USB_BASE + 0x7cu) = 0u;
        SN32_REG32(SN32_USB_BASE + 0x80u) = 1u;
        do { status = SN32_REG32(SN32_USB_BASE + 0x80u); } while (status & 1u);
    }
    num_gms_stock_rom_jump(0u, status);
    __builtin_unreachable();
}

