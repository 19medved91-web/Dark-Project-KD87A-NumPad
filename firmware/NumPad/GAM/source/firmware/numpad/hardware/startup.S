/* CURRENT Work baseline startup mechanism, with the clean runtime entry and
 * a real SysTick vector for required debounce/link/RGB interval timing. */
.syntax unified
.cpu cortex-m0
.thumb

.extern medved_numpad_run
.extern SystemInit
.extern SysTick_Handler
.extern USB_IRQHandler
.extern CT16B1_IRQHandler
.extern _sidata
.extern _sdata
.extern _edata
.extern _sbss
.extern _ebss
.extern __StackTop

.section .vectors,"a",%progbits
.balign 4
.global __Vectors
.type __Vectors,%object
__Vectors:
  .word __StackTop
  .word Reset_Handler
  .word Default_Handler
  .word Default_Handler
  .word 0
  .word 0
  .word 0
  .word 0
  .word 0
  .word 0
  .word 0
  .word Default_Handler
  .word 0
  .word 0
  .word Default_Handler
  .word SysTick_Handler
  .word Default_Handler /* IRQ0 NDT */
  .word USB_IRQHandler /* IRQ1 USB */
  .word 0
  .word 0
  .word 0
  .word 0
  .word Default_Handler /* IRQ6 SPI0 */
  .word 0
  .word 0
  .word 0
  .word Default_Handler /* IRQ10 I2C0 */
  .word 0
  .word Default_Handler /* IRQ12 UART0 */
  .word Default_Handler /* IRQ13 UART1 */
  .word Default_Handler /* IRQ14 UART2 */
  .word Default_Handler /* IRQ15 CT16B0 */
  .word CT16B1_IRQHandler /* IRQ16 CT16B1 RGB PWM */
  .word 0
  .word 0
  .word 0
  .word 0
  .word 0
  .word 0
  .word 0
  .word Default_Handler /* IRQ24 ADC */
  .word Default_Handler /* IRQ25 WDT */
  .word Default_Handler /* IRQ26 LVD */
  .word 0
  .word Default_Handler /* IRQ28 P3 */
  .word Default_Handler /* IRQ29 P2 */
  .word Default_Handler /* IRQ30 P1 */
  .word Default_Handler /* IRQ31 P0 */
.size __Vectors,.-__Vectors

.section .boot_7ffc,"a",%progbits
.balign 4
.word 0xbf00bf00
.section .boot_8000,"a",%progbits
.balign 4
.word 0xbf00bf00
.section .isp_flag,"a",%progbits
.balign 4
.word 0xaaaa5555

.section .text.Reset_Handler,"ax",%progbits
.balign 4
.global Reset_Handler
.type Reset_Handler,%function
.thumb_func
Reset_Handler:
  cpsid i
  ldr r0, =_sidata
  ldr r1, =_sdata
  ldr r2, =_edata
1:
  cmp r1,r2
  bcs 2f
  ldr r3,[r0]
  str r3,[r1]
  adds r0,#4
  adds r1,#4
  b 1b
2:
  ldr r0,=_sbss
  ldr r1,=_ebss
  movs r2,#0
3:
  cmp r0,r1
  bcs 4f
  str r2,[r0]
  adds r0,#4
  b 3b
4:
  bl SystemInit
  bl medved_numpad_run
5:
  b 5b
.size Reset_Handler,.-Reset_Handler

.section .text.Default_Handler,"ax",%progbits
.balign 4
.global Default_Handler
.type Default_Handler,%function
.thumb_func
Default_Handler:
  b .
.size Default_Handler,.-Default_Handler
