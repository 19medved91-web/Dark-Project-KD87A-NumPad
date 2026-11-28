.syntax unified
.cpu cortex-m0
.thumb

.macro lamp_routed name, helper, original
.section .text.\name, "ax", %progbits
.global \name
.type \name, %function
.thumb_func
\name:
    push {r4, lr}
    bl \helper
    cmp r0, #0
    bne 1f
    ldr r4, =\original
    blx r4
1:
    pop {r4, pc}
.size \name, .-\name
.ltorg
.endm

lamp_routed beta_lamp_descriptor_hook, beta_lamp_descriptor_request, 0x167f
lamp_routed beta_lamp_standard_hook, beta_lamp_standard_request, 0x18d9
lamp_routed beta_lamp_class_hook, beta_lamp_class_request, 0x1e7b
lamp_routed beta_lamp_out_hook, beta_lamp_out_complete, 0x1a65

.section .text.beta_lamp_setup_hook, "ax", %progbits
.global beta_lamp_setup_hook
.type beta_lamp_setup_hook, %function
.thumb_func
beta_lamp_setup_hook:
    push {r4, lr}
    bl beta_lamp_usb_new_setup
    movs r0, #0
    ldr r4, =0x12a5
    blx r4
    pop {r4, pc}
.size beta_lamp_setup_hook, .-beta_lamp_setup_hook
.ltorg
