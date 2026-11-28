#include "sn32f248b.h"
#include "../num_platform.h"

/* GPIO and SystemInit mechanisms are carried from the CURRENT Work source:
 * build/numpad_rgb/baseline/main.c. No Work BIN is used as a base.
 * Minimal deviation: remove its intermediate FLASH_LPCTRL value4, which SONiX
 * v2.4 manual155 defines as reserved and potentially HardFault-causing. */
void SystemInit(void) {
    SN32_FLASH_LPCTRL = 0x5afa0005u;
    SN32_SYS0_ANBCTRL = 1u;
    while ((SN32_SYS0_CSST & 1u) == 0u) {}
    SN32_SYS0_CLKCFG = 0u;
    while ((SN32_SYS0_CLKCFG & 0x10u) != 0u) {}
    SN32_SYS0_AHBCP = 0u;
}

static volatile uint32_t elapsed_ms;
static uint32_t boot_generation;
typedef struct {
    uint32_t magic, generation, inverse, commit;
} NumRetainedGeneration;
static volatile NumRetainedGeneration retained_generation
    __attribute__((section(".noinit"),used,aligned(4)));

void num_platform_init(void) {
    /* Reset_Handler still holds PRIMASK here. A warm ROM handoff must not
     * run the old USB/RGB IRQs before their USER owners initialize. The
     * shared-pin ADC/UART0/CAP0 functions below have no USER IRQ handlers. */
    const uint32_t owned_irqs=(1u<<SN32_USB_IRQ)|(1u<<SN32_UART0_IRQ)|
        (1u<<SN32_CT16B0_IRQ)|(1u<<SN32_CT16B1_IRQ)|(1u<<SN32_ADC_IRQ);
    SN32_NVIC_ICER=owned_irqs;
    SN32_NVIC_ICPR=owned_irqs;

    /* SONiX B pp49/66/70/85/136: peripherals can override GPIO MODE.
     * Temporarily clock only the blocks sharing accepted NUM pins, release
     * their pin functions, then restore the original block clock enables.
     * CLKOUT is always disabled because its P3.8 pin is a switch row. */
    const uint32_t gpio_clocks=(SN32_SYS1_AHBCLKEN&~(7u<<28))|0x0fu;
    const uint32_t release_clocks=(1u<<11)|(1u<<16)|(1u<<6);
    SN32_SYS1_AHBCLKEN=gpio_clocks|release_clocks;
    __asm volatile("dsb" ::: "memory");
    SN32_ADC_ADM&=~((1u<<11)|(1u<<16)|(1u<<6)); /* ADENB, GCHS, ADS */
    SN32_UART0_CTRL&=~1u; /* UARTEN: P0.10/P0.11 return to GPIO. */
    SN32_CT16B0_CAPCTRL&=~(1u<<3); /* CAP0EN: P3.9 returns to GPIO. */
    __asm volatile("dsb" ::: "memory");
    SN32_SYS1_AHBCLKEN=gpio_clocks;

    /* Confirmed S3 inputs: only P1.12/P1.13 become inputs with PullUp.
     * Preserve every other MODE/CFG field, P0.2 and all DATA latches. */
    SN32_REG32(SN32_GPIO_BASE+SN32_GPIO_STRIDE+0x04u)&=~0x3000u;
    SN32_REG32(SN32_GPIO_BASE+SN32_GPIO_STRIDE+0x08u)&=~0x0f000000u;

    /* P3.7 is a confirmed switch row, so explicitly use its GPIO function. */
    SN32_SYS0_EXRSTCTRL |= 1u;
    SN32_SYS0_IVTM = 0xa5a50001u; /* Keyed selection of User ROM vectors. */

    uint32_t generation = 1u;
    if (retained_generation.magic == 0x4e534553u &&
        retained_generation.commit == 0x4e534f4bu &&
        retained_generation.generation != 0u &&
        retained_generation.inverse == ~retained_generation.generation) {
        generation = retained_generation.generation + 1u;
        if (generation == 0u) generation = 1u;
    }
    retained_generation.commit = 0u;
    retained_generation.magic = 0x4e534553u;
    retained_generation.generation = generation;
    retained_generation.inverse = ~generation;
    __asm volatile("dmb" ::: "memory");
    retained_generation.commit = 0x4e534f4bu;
    boot_generation = generation;
    /* Retained data is only a generation counter, never physical presence.
     * Warm resets advance it; complete power loss does not preserve a global
     * monotonic generation. HELLO/grace recovery still applies in that case. */

    elapsed_ms = 0u;
    SN32_SYSTICK_CTRL = 0u;
    SN32_SYSTICK_LOAD = (SN32_HCLK_HZ / 1000u) - 1u;
    SN32_SYSTICK_VAL = 0u;
    SN32_SYSTICK_CTRL = 7u;
    __asm volatile("dsb\nisb\ncpsie i" ::: "memory");
}

void SysTick_Handler(void) { ++elapsed_ms; }
uint32_t num_platform_millis(void) { return elapsed_ms; }
uint32_t num_platform_boot_session(void) { return boot_generation; }
void num_platform_wait(void) { __asm volatile("nop"); }

uint8_t num_platform_light_switch_inputs(void) {
    return (uint8_t)((SN32_REG32(SN32_GPIO_BASE+SN32_GPIO_STRIDE)>>12u)&3u);
}

static uint8_t valid_pin(NumPin p) { return (uint8_t)(p.port < 4u && p.bit < 16u); }
static volatile uint32_t *gpio_register(NumPin p, uint32_t offset) {
    return (volatile uint32_t *)(uintptr_t)(SN32_GPIO_BASE +
        (uint32_t)p.port * SN32_GPIO_STRIDE + offset);
}
static void configure_pin(NumPin p, uint32_t configuration) {
    volatile uint32_t *reg = gpio_register(p,0x08u);
    uint32_t shift = (uint32_t)p.bit * 2u;
    *reg = (*reg & ~(3u << shift)) | ((configuration & 3u) << shift);
}
void num_platform_pin_input_pullup(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x04u) &= ~(1u << p.bit);
    configure_pin(p,0u);
}
void num_platform_pin_output_high(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x24u) = 1u << p.bit;
    *gpio_register(p,0x04u) |= 1u << p.bit;
}
void num_platform_matrix_row_high(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x24u) = 1u << p.bit;
}
void num_platform_matrix_row_low(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x28u) = 1u << p.bit;
}
uint32_t num_platform_matrix_columns_read(void) {
    return SN32_REG32(SN32_GPIO_BASE + 2u * SN32_GPIO_STRIDE);
}
void num_platform_matrix_settle(void) {
    /* Preserve the CURRENT Work scan's 80-NOP settling mechanism. */
    for (uint32_t remaining = 80u; remaining != 0u; --remaining)
        __asm volatile("nop");
}
