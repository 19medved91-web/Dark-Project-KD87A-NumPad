#include "sn32f248b.h"
#include "../num_platform.h"

/* Original GMS 6902 clock path, checked against the SN32F24xB DFP.
 * Use its final LPCTRL5 directly: the intermediate4 is reserved in the
 * official manual and is not a required hardware state. */
void SystemInit(void) {
    SN32_FLASH_LPCTRL = 0x5afa0005u;
    SN32_SYS0_ANBCTRL = 1u;
    while ((SN32_SYS0_CSST & 1u) == 0u) {}
    SN32_SYS0_CLKCFG = 0u;
    while ((SN32_SYS0_CLKCFG & 0x70u) != 0u) {}
    SN32_SYS0_AHBCP &= ~7u;
}

static volatile uint32_t elapsed_ms;
static uint32_t boot_generation;
typedef struct {
    uint32_t magic, generation, inverse, commit;
} NumRetainedGeneration;
static volatile NumRetainedGeneration retained_generation
    __attribute__((section(".noinit"),used,aligned(4)));

void num_platform_init(void) {
    /* Reset_Handler holds PRIMASK at entry. Mask USB/RGB until each owner
     * initializes. Preserve GMS 057A PFPA,0580 SWDDIS,61D0 GPIO setup. No GAM
     * peripheral-release heuristics or guessed alternate pin routes. */
    const uint32_t owned_irqs=(1u<<SN32_USB_IRQ)|(1u<<SN32_CT16B1_IRQ);
    SN32_NVIC_ICER=owned_irqs;
    SN32_NVIC_ICPR=owned_irqs;

    SN32_SYS1_AHBCLKEN|=0x0fu;
    SN32_REG32(0x40042000u)=0x009fff9au;
    SN32_REG32(SN32_SYS0_BASE+0x20u)|=1u;
    static const uint32_t mode[4]={0xff38u,0xcfffu,0x1dffu,0x0008u};
    static const uint32_t cfg[4]={0u,0u,0x80000000u,0x00aa8200u};
    for(unsigned port=0u;port<4u;++port) {
        uintptr_t base=SN32_GPIO_BASE+port*SN32_GPIO_STRIDE;
        SN32_REG32(base)=0u;
        SN32_REG32(base+0x08u)=cfg[port];
        SN32_REG32(base+0x04u)=mode[port];
    }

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
void num_platform_pin_input_inactive(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x04u) &= ~(1u << p.bit);
    configure_pin(p,2u); /* Stock GMS: NoPull/Schmitt row inputs. */
}
void num_platform_pin_output_low(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x28u) = 1u << p.bit;
    *gpio_register(p,0x04u) |= 1u << p.bit;
}
void num_platform_matrix_column_high(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x24u) = 1u << p.bit;
}
void num_platform_matrix_column_low(NumPin p) {
    if (!valid_pin(p)) return;
    *gpio_register(p,0x28u) = 1u << p.bit;
}
uint8_t num_platform_matrix_rows_read(void) {
    const uint32_t p2=SN32_REG32(SN32_GPIO_BASE+2u*SN32_GPIO_STRIDE);
    const uint32_t p3=SN32_REG32(SN32_GPIO_BASE+3u*SN32_GPIO_STRIDE);
    return (uint8_t)(((p2>>15u)&1u)|((p3>>10u)&2u)|((p3>>8u)&4u)|
                     ((p3>>6u)&8u)|((p3>>4u)&16u)|((p3>>2u)&32u));
}
void num_platform_matrix_settle(void) {
    /* GMS 3966 calls6388(5), whose effective delay unit is6370:13
     * iterations of SUBS/UXTH/CMP/BNE. No electrical microsecond claim. */
    __asm volatile("movs r0, #13\n1: subs r0, #1\nuxth r0, r0\n"
                   "cmp r0, #0\nbne 1b" ::: "r0","cc","memory");
}
