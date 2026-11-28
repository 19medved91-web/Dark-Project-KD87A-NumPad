#include "sn32f248b.h"
#include "../num_platform.h"
#include "../num_usb.h"
#include "num_boot_commands.h"

/* Restore all three command forms from the confirmed 0.25 BOOT path. */
uint8_t num_platform_ff13_control(const uint8_t report[64]) {
    if (!is_medved_boot_command(report) && !is_hfd_boot_command(report)) return 0u;
    num_usb_request_stock_boot();
    return 1u;
}

__attribute__((noreturn)) void num_platform_enter_stock_boot(void) {
    /* Restore the actual NUM1.4.1_DEVICE_NAME_FIX1 handoff at0x3048:
     * USB detach/IRQ clear, SysTick quiesce, unkeyed IVTM=0, then
     * CPSID/DSB/ISB/BX1FFF0301. Preserve that register sequence exactly;
     * a different keyed vector mapping is not an equivalent ROM handoff.
     * The reference does not reset USB endpoints, address or status. */
    SN32_REG32(SN32_USB_BASE + 0x10u) &= ~(1u << 29);
    SN32_NVIC_ICER = 1u << SN32_USB_IRQ;
    SN32_NVIC_ICPR = 1u << SN32_USB_IRQ;
    /* Same SysTick shutdown and pending clear as the approved NUM reference. */
    SN32_SYSTICK_CTRL = 0u;
    SN32_SYSTICK_VAL = 0u;
    SN32_REG32(0xe000ed04u) = 1u << 25; /* Clear pending SysTick. */
    SN32_SYS0_IVTM = 0u;
    __asm volatile("cpsid i\ndsb\nisb\nldr r0, =0x1fff0301\nbx r0" ::: "r0", "memory");
    __builtin_unreachable();
}

