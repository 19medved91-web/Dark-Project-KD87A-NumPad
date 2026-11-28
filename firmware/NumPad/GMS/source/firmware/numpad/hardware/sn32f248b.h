#ifndef MEDVED_SN32F248B_H
#define MEDVED_SN32F248B_H
#include <stdint.h>

/* Confirmed CURRENT Work baseline register definitions, checked against SONiX
 * SN32F248B manual v2.4: memory26, clock45-50, GPIO61-65, Flash155. */
#define SN32_REG32(address) (*(volatile uint32_t *)(uintptr_t)(address))
#define SN32_SYS0_BASE       0x40060000u
#define SN32_SYS1_BASE       0x4005e000u
#define SN32_USB_BASE        0x4005c000u
#define SN32_FLASH_BASE      0x40062000u
#define SN32_ADC_BASE        0x40026000u
#define SN32_UART0_BASE      0x40016000u
#define SN32_CT16B0_BASE     0x40000000u
#define SN32_GPIO_BASE       0x40044000u
#define SN32_GPIO_STRIDE     0x00002000u
#define SN32_HCLK_HZ         48000000u

#define SN32_SYS0_ANBCTRL    SN32_REG32(SN32_SYS0_BASE + 0x00u)
#define SN32_SYS0_CSST       SN32_REG32(SN32_SYS0_BASE + 0x08u)
#define SN32_SYS0_CLKCFG     SN32_REG32(SN32_SYS0_BASE + 0x0cu)
#define SN32_SYS0_AHBCP      SN32_REG32(SN32_SYS0_BASE + 0x10u)
#define SN32_SYS0_EXRSTCTRL  SN32_REG32(SN32_SYS0_BASE + 0x1cu)
#define SN32_SYS0_IVTM       SN32_REG32(SN32_SYS0_BASE + 0x24u)
#define SN32_SYS1_AHBCLKEN   SN32_REG32(SN32_SYS1_BASE + 0x00u)
#define SN32_ADC_ADM         SN32_REG32(SN32_ADC_BASE + 0x00u)
#define SN32_UART0_CTRL      SN32_REG32(SN32_UART0_BASE + 0x30u)
#define SN32_CT16B0_CAPCTRL  SN32_REG32(SN32_CT16B0_BASE + 0x80u)
#define SN32_FLASH_LPCTRL    SN32_REG32(SN32_FLASH_BASE + 0x00u)

#define SN32_SYSTICK_CTRL    SN32_REG32(0xe000e010u)
#define SN32_SYSTICK_LOAD    SN32_REG32(0xe000e014u)
#define SN32_SYSTICK_VAL     SN32_REG32(0xe000e018u)
#define SN32_NVIC_ISER       SN32_REG32(0xe000e100u)
#define SN32_NVIC_ICER       SN32_REG32(0xe000e180u)
#define SN32_NVIC_ICPR       SN32_REG32(0xe000e280u)
#define SN32_USB_IRQ         1u
#define SN32_UART0_IRQ       12u
#define SN32_CT16B0_IRQ      15u
#define SN32_CT16B1_IRQ      16u
#define SN32_ADC_IRQ         24u

void SystemInit(void);
void SysTick_Handler(void);
void USB_IRQHandler(void);
#endif
