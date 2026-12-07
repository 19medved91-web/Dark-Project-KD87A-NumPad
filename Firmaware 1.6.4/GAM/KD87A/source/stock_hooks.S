#include "fn_state.h"
#include "nor_clear.h"
#include "sram_layout.h"

.syntax unified
.cpu cortex-m0
.thumb

.macro wheel_volume_hook name, index
.section .text.\name, "ax", %progbits
.global \name
.type \name, %function
.thumb_func
\name:
    // Complete the native consumer usage before queuing its display event.
    // Both the USB and the alternate activity branches reach this write.
    push {r0-r4, lr}
    movs r1, #0
    strb r1, [r0, #2]
    movs r0, #\index
    bl beta_theme_event
    pop {r0-r4}
    movs r1, #0
    pop {pc}
.size \name, .-\name
.ltorg
.endm

wheel_volume_hook beta_wheel_up, 12
wheel_volume_hook beta_wheel_down, 11

.section .text.beta_wheel_mute, "ax", %progbits
.global beta_wheel_mute
.type beta_wheel_mute, %function
.thumb_func
beta_wheel_mute:
    // Only the native pressed branch passes here. Restore both replaced
    // instructions, including the consumer usage and the status flags.
    push {r0-r4, lr}
    bl beta_theme_mute_toggle
    pop {r0-r4}
    movs r0, #0xe2
    strb r0, [r1, #1]
    pop {pc}
.size beta_wheel_mute, .-beta_wheel_mute

.section .text.beta_version_key, "ax", %progbits
.global beta_version_key
.type beta_version_key, %function
.thumb_func
beta_version_key:
    // The native caller keeps the input-state base in r6.
    ldrb r0, [r6, #5]
    cmp r0, #0x4c
    beq .Lroute_key
    // Stock input interrupts a held shortcut when another key changes.
    ldr r1, =RESET_ARMED_ADDRESS
    ldrb r2, [r1]
    cmp r2, #0
    beq .Lroute_key
    push {r0, lr}
    bl beta_end_reset_prompt
    pop {r0, r2}
    mov lr, r2
.Lroute_key:
    push {r1, lr}
    bl beta_special_key
    pop {r1, r2}
    mov lr, r2
    cmp r0, #0
    beq .Lstock_fn
    ldr r0, =0x00003b9b
    bx r0
.Lstock_fn:
    // The raw physical Fn/chord handlers have already accepted this event.
    // Map only its ordinary usage; the native record is per-event scratch.
    push {r1, lr}
    bl beta_keymap_route
    pop {r1, r2}
    mov lr, r2
    cmp r0, #1
    beq .Lremap_consumed
    cmp r0, #2
    beq .Lidentity_key
    // In stock profile zero the normal column is the lookup key itself.
    // Only the other OS layouts need the native table lookup.
    ldrb r0, [r6, #13]
    cmp r0, #0
    beq .Lidentity_key
    ldr r0, =0x00003979
    bx r0
.Lidentity_key:
    bx lr
.Lremap_consumed:
    ldr r0, =0x00003b9b
    bx r0
.size beta_version_key, .-beta_version_key
.ltorg

.section .text.beta_hold_expired, "ax", %progbits
.global beta_hold_expired
.type beta_hold_expired, %function
.thumb_func
beta_hold_expired:
    // Called only on the native countdown's transition to zero.
    // 0x744 expects the expired action in r0 and its other registers intact.
    push {r1, r2, r3, lr}
    ldr r0, =RESET_ARMED_ADDRESS
    ldrb r1, [r0]
    cmp r1, #0
    beq .Lstock_hold
    bl beta_run_reset
    movs r0, #0xd2
    b .Lhold_return
.Lstock_hold:
    ldr r0, =0x20000045
    ldrb r0, [r0]
    cmp r0, #0xd2
    bne .Lhold_return
    movs r0, #0
.Lhold_return:
    pop {r1, r2, r3, pc}
.size beta_hold_expired, .-beta_hold_expired
.ltorg

.section .text.beta_feature_out_hook, "ax", %progbits
.global beta_feature_out_hook
.type beta_feature_out_hook, %function
.thumb_func
beta_feature_out_hook:
    bl beta_feature_receive
    movs r1, #2
    strb r1, [r6, #18]
    cmp r0, #0
    beq .Lstock_feature_out
    ldr r0, =0x00001a9b
    bx r0
.Lstock_feature_out:
    ldr r0, =0x00001ac7
    bx r0
.size beta_feature_out_hook, .-beta_feature_out_hook
.ltorg

.section .text.beta_feature_status_hook, "ax", %progbits
.global beta_feature_status_hook
.type beta_feature_status_hook, %function
.thumb_func
beta_feature_status_hook:
    // Keep the native SET completion state. BOOT inspects only a stock SET.
    ldr r0, =(FN_WIRE_ADDRESS + FN_WIRE_SET_OWNER_OFFSET)
    ldrb r0, [r0]
    cmp r0, #0
    beq .Lstock_feature_status
.Lskip_stock_feature_status:
    ldr r0, =0x00001a1d
    bx r0
.Lstock_feature_status:
    ldr r0, =BETA_NOR_CLEAR_ACTIVE_ADDRESS
    ldrb r0, [r0]
    cmp r0, #0
    bne .Lskip_stock_feature_status
    ldr r0, [r5, #20]
    ldr r1, =0x5a8942aa
    bx lr
.size beta_feature_status_hook, .-beta_feature_status_hook
.ltorg

.section .text.beta_feature_get_hook, "ax", %progbits
.global beta_feature_get_hook
.type beta_feature_get_hook, %function
.thumb_func
beta_feature_get_hook:
    push {r4, lr}
    bl beta_feature_get
    cmp r0, #0
    bne .Lfeature_get_done
    ldr r0, =0x00001d85
    blx r0
.Lfeature_get_done:
    pop {r4, pc}
.size beta_feature_get_hook, .-beta_feature_get_hook
.ltorg

.section .text.beta_vendor_tail, "ax", %progbits
.global beta_vendor_tail
.type beta_vendor_tail, %function
.thumb_func
beta_vendor_tail:
    // Entered with the native 0x2E2 stack frame, after its HID sends.
    ldr r3, =0x00004dbf
    blx r3
    pop {r4, r5, r6, pc}
.size beta_vendor_tail, .-beta_vendor_tail
.ltorg

.section .text.beta_win_lock, "ax", %progbits
.global beta_win_lock
.type beta_win_lock, %function
.thumb_func
beta_win_lock:
    // The native caller already confirmed an active lock and a press edge.
    // Reject the physical usage that becomes GUI after the stock OS swap.
    ldrb r2, [r6, #12]
    cmp r2, #0
    bne .Lswapped_gui
    cmp r1, #1
    beq .Lswapped_gui
    cmp r1, #2
    beq .Lswapped_gui
    cmp r0, #0xe3
    beq .Lblocked_gui
    cmp r0, #0xe7
    beq .Lblocked_gui
    b .Lallowed_gui
.Lswapped_gui:
    cmp r0, #0xe2
    beq .Lblocked_gui
    cmp r0, #0xe6
    beq .Lblocked_gui
.Lallowed_gui:
    ldr r2, =0x00003b49
    bx r2
.Lblocked_gui:
    ldr r2, =0x00003b9b
    bx r2
.size beta_win_lock, .-beta_win_lock
.ltorg

.section .text.beta_version_dispatch, "ax", %progbits
.global beta_version_dispatch
.type beta_version_dispatch, %function
.thumb_func
beta_version_dispatch:
    cmp r3, #0xfe
    beq .Lversion_job
    cmp r3, #0xfd
    beq .Lrestore_job
    // Drain the native queue without drawing the old external resources.
    b .Ljob_return
.Lversion_job:
    bl beta_overlay_job
    b .Ljob_return
.Lrestore_job:
    bl beta_version_restore
.Ljob_return:
    ldr r0, =0x00010023
    bx r0
.size beta_version_dispatch, .-beta_version_dispatch
.ltorg

.section .text.single_screen_dispatch, "ax", %progbits
.global single_screen_dispatch
.type single_screen_dispatch, %function
.thumb_func
single_screen_dispatch:
    // Legacy transport event 14 still updates the connection state. Its
    // former graphics jobs are outside the new LCD job table.
    cmp r3, #8
    bne .Ldiscard_event
    cmp r1, #14
    bne .Ldiscard_event
    ldr r0, =0x0001192b
    bx r0
.Ldiscard_event:
    ldr r0, =0x00010e0d
    bx r0
.size single_screen_dispatch, .-single_screen_dispatch
.ltorg

.section .text.beta_boot_notice_hook, "ax", %progbits
.global beta_boot_notice_hook
.type beta_boot_notice_hook, %function
.thumb_func
beta_boot_notice_hook:
    // Both BOOT words have matched and USB STATUS IN is complete.
    // Continue with the original native clock-gate call and return address.
    push {r0-r4, lr}
    bl beta_show_boot_notice
    ldr r4, [sp, #20]
    mov lr, r4
    ldr r4, =0x00008d4f
    str r4, [sp, #20]
    pop {r0-r4, pc}
.size beta_boot_notice_hook, .-beta_boot_notice_hook
.ltorg

.section .text.beta_clean_boot_handoff, "ax", %progbits
.global beta_clean_boot_handoff
.type beta_clean_boot_handoff, %function
.thumb_func
beta_clean_boot_handoff:
    // The external wipe authorized this final handoff after its verification.
    ldr r0, =BETA_NOR_CLEAR_BOOT_ADDRESS
    ldrb r0, [r0]
    cmp r0, #1
    bne .Lclean_boot_stock
    cpsid i

    // Status IN has finished. NAK EP0 as the stock control handler does and
    // EP1..6 as the ROM does before touching their shared FIFO storage.
    ldr r0, =0x4005c018
    movs r2, #7
    movs r3, #1
    lsls r3, r3, #31
.Lclean_usb_nak:
    stmia r0!, {r3}
    subs r2, #1
    bne .Lclean_usb_nak

    // Both ports address the same dedicated 512-byte USB SRAM. Drain any
    // command from the interrupted foreground, then use the native IRQ port.
    ldr r0, =0x4005c078
    movs r7, #255
    lsls r7, r7, #4
.Lclean_usb_drain:
    ldr r3, [r0, #8]
    ldr r6, [r0, #20]
    orrs r3, r6
    lsls r3, r3, #30
    beq .Lclean_usb_write_begin
    subs r7, #1
    bne .Lclean_usb_drain
    b .Lclean_boot_failed

.Lclean_usb_write_begin:
    movs r2, #0
    movs r5, #0
    movs r4, #1
    lsls r4, r4, #9
.Lclean_usb_write:
    str r2, [r0, #0]
    str r5, [r0, #4]
    movs r6, #1
    str r6, [r0, #8]
    movs r7, #255
    lsls r7, r7, #4
.Lclean_usb_write_wait:
    ldr r3, [r0, #8]
    lsls r3, r3, #31
    beq .Lclean_usb_written
    subs r7, #1
    bne .Lclean_usb_write_wait
    b .Lclean_boot_failed
.Lclean_usb_written:
    adds r2, #4
    cmp r2, r4
    blo .Lclean_usb_write

    movs r2, #0
.Lclean_usb_read:
    str r2, [r0, #0]
    movs r6, #2
    str r6, [r0, #8]
    movs r7, #255
    lsls r7, r7, #4
.Lclean_usb_read_wait:
    ldr r3, [r0, #8]
    lsls r3, r3, #30
    bpl .Lclean_usb_read_done
    subs r7, #1
    bne .Lclean_usb_read_wait
    b .Lclean_boot_failed
.Lclean_usb_read_done:
    ldr r3, [r0, #4]
    cmp r3, #0
    bne .Lclean_boot_failed
    adds r2, #4
    cmp r2, r4
    blo .Lclean_usb_read

    // The active USER exception frame is part of this range. The captured
    // ROM polls from the inherited MSP and does not return through that frame.
    ldr r0, =0x20000000
    ldr r2, =BETA_SRAM_END
.Lclean_sram_write:
    stmia r0!, {r5}
    cmp r0, r2
    blo .Lclean_sram_write
    dsb
    ldr r0, =0x20000000
.Lclean_sram_read:
    ldmia r0!, {r3}
    cmp r3, #0
    bne .Lclean_boot_failed
    cmp r0, r2
    blo .Lclean_sram_read
    dsb
.Lclean_boot_stock:
    // The native helper uses r1. Keep r1, the original LR and MSP intact.
    ldr r0, =0x0000014d
    bx r0
.Lclean_boot_failed:
    // Neither FIFO faults nor a dirty SRAM word may reach the ROM handoff.
    ldr r0, =0xe000ed0c
    ldr r2, =0x05fa0004
    str r2, [r0]
    dsb
.Lclean_wait_reset:
    b .Lclean_wait_reset
.size beta_clean_boot_handoff, .-beta_clean_boot_handoff
.ltorg

.section .text.transport_event, "ax", %progbits
.global transport_event
.type transport_event, %function
.thumb_func
transport_event:
    ldr r2, =0x2000021a
    ldrb r1, [r2]
    cmp r1, #8
    bne .Lno_transport
    ldr r2, =0x00010c99
    bx r2
.Lno_transport:
    bx lr
.size transport_event, .-transport_event
.ltorg

.section .text.beta_rgb_idle_guard, "ax", %progbits
.global beta_rgb_idle_guard
.type beta_rgb_idle_guard, %function
.thumb_func
beta_rgb_idle_guard:
    // Native idle sleep at 0x234 stops SysTick and blanks the RGB GPIO.
    push {r2-r4, lr}
    bl beta_rgb_keep_awake
    cmp r0, #0
    beq .Lrgb_idle_stock
    ldr r0, =0x000002e1
    pop {r2-r4}
    add sp, #4
    bx r0
.Lrgb_idle_stock:
    // Restore the two instructions replaced by the call.
    ldr r1, =0xe000e000
    movs r0, #0
    pop {r2-r4, pc}
.size beta_rgb_idle_guard, .-beta_rgb_idle_guard
.ltorg

.section .text.beta_rgb_suspend_guard, "ax", %progbits
.global beta_rgb_suspend_guard
.type beta_rgb_suspend_guard, %function
.thumb_func
beta_rgb_suspend_guard:
    // Native USB suspend below 0x30c uses the same RGB shutdown routine.
    push {r1-r3, lr}
    bl beta_rgb_keep_awake
    cmp r0, #0
    beq .Lrgb_suspend_stock
    ldr r0, =0x0000036b
    pop {r1-r3}
    add sp, #4
    bx r0
.Lrgb_suspend_stock:
    pop {r1-r3}
    ldrh r0, [r1]
    cmp r0, #0
    pop {pc}
.size beta_rgb_suspend_guard, .-beta_rgb_suspend_guard
.ltorg
