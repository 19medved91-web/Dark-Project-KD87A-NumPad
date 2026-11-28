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

.section .text.beta_game_hard_fault, "ax", %progbits
.global beta_game_hard_fault
.type beta_game_hard_fault, %function
.thumb_func
beta_game_hard_fault:
    mov r12, lr
    bl beta_game_fault_record
    ldr r1, =GMS_GAME_CLOCK_ACTIVE_ADDRESS
    ldr r0, [r1]
    cmp r0, #0
    beq .Lgame_fault_clock_done
    bl beta_game_clock_snapshot
    ldr r1, =GMS_GAME_CLOCK_FAULT_ADDRESS
    str r0, [r1]
.Lgame_fault_clock_done:
    mov lr, r12
    /* Leave an entry marker even when the exception frame cannot be read. */
    ldr r0, =GMS_GAME_TRACE_ADDRESS
    ldr r2, [r0]
    /* Bit 7 of the stage marks foreground work during an active frame. */
    lsls r3, r2, #24
    bpl .Lgame_fault_forward
    lsrs r3, r2, #16
    ldr r1, =0x474d
    cmp r3, r1
    bne .Lgame_fault_forward

    /* B1 is Thread/MSP, B2 is Handler/MSP. Both use the GMS MSP range. */
    movs r3, #0xb1
    mov r1, lr
    adds r1, #7
    beq .Lgame_fault_check_msp
    adds r1, #8
    bne .Lgame_fault_other_stack
    adds r3, #1
.Lgame_fault_check_msp:
    mov r12, r3
    mrs r1, msp
    ldr r3, =GMS_MSP_STACK_ADDRESS
    subs r1, r1, r3
    ldr r3, =(GMS_MSP_STACK_END - GMS_MSP_STACK_ADDRESS - 32)
    cmp r1, r3
    bhi .Lgame_fault_bad_msp
    lsls r1, r1, #30
    bne .Lgame_fault_bad_msp
    ldr r1, [sp, #24]

.Lgame_fault_encode_address:
    /* Keep an exact offset for internal Flash or SRAM. */
    lsrs r3, r1, #18
    beq .Lgame_fault_save
    ldr r3, =BETA_SRAM_BASE
    subs r1, r1, r3
    lsrs r3, r1, #15
    bne .Lgame_fault_other_pc
    movs r3, #1
    lsls r3, r3, #18
    orrs r1, r3
    b .Lgame_fault_save
.Lgame_fault_other_pc:
    ldr r1, =0x0007ffff
.Lgame_fault_save:
    lsrs r2, r2, #8
    movs r3, #31
    ands r2, r3
    lsls r2, r2, #19
    orrs r1, r2
    mov r3, r12
    lsls r3, r3, #24
    orrs r1, r3
    str r1, [r0]
    dsb
    b .Lgame_fault_forward
.Lgame_fault_bad_msp:
    /* B3/B4 carry the rejected MSP, without reading through it. */
    mov r3, r12
    adds r3, #2
    mov r12, r3
    mrs r1, msp
    b .Lgame_fault_encode_address
.Lgame_fault_other_stack:
    /* B5 carries the EXC_RETURN low byte for another stack or mode. */
    movs r3, #0xb5
    mov r12, r3
    mov r1, lr
    uxtb r1, r1
    b .Lgame_fault_save
.Lgame_fault_forward:
    ldr r0, =0x00000b25
    bx r0
.size beta_game_hard_fault, .-beta_game_hard_fault
.ltorg

.section .text.beta_game_prepare_frame, "ax", %progbits
.p2align 2
.global beta_game_prepare_frame
.type beta_game_prepare_frame, %function
.thumb_func
beta_game_prepare_frame:
    /* 24 bytes of code, the saved IRQ19 mask, and the Thumb return address. */
    push {r4-r7, lr}
    sub sp, #36
    ldr r3, =.Lprepare_return_flash + 1
    str r3, [sp, #28]
    ldr r4, =beta_game_prepare_sram_code
    mov r3, sp
    movs r6, #6
.Lprepare_copy:
    ldmia r4!, {r5}
    stmia r3!, {r5}
    subs r6, #1
    bne .Lprepare_copy

    /* Verify the SRAM words against the checksum of the linked template. */
    mov r3, sp
    movs r5, #1
    movs r6, #0
    movs r7, #6
.Lprepare_check:
    ldmia r3!, {r4}
    rors r6, r5
    eors r6, r4
    subs r7, #1
    bne .Lprepare_check
    ldr r4, =0x5dcacb8c
    cmp r6, r4
    bne .Lprepare_bad_copy

    ldr r4, =0xe000e100
    ldr r3, [r4]
    movs r4, #1
    lsls r4, r4, #19
    ands r3, r4
    str r3, [sp, #24]
    beq .Lprepare_enter_sram
    ldr r4, =0xe000e180
    str r3, [r4]
.Lprepare_enter_sram:
    mov r3, sp
    adds r3, #1
    .p2align 2
    dsb
    isb
    bx r3
.Lprepare_bad_copy:
    movs r0, #2
    b .Lprepare_leave
    .p2align 2
.Lprepare_return_flash:
    /* Enable only after the SRAM barriers and the branch back to Flash. */
    cmp r1, #0
    beq .Lprepare_leave
    str r1, [r3]
.Lprepare_leave:
    add sp, #36
    pop {r4-r7, pc}
.size beta_game_prepare_frame, .-beta_game_prepare_frame
.ltorg

.section .text.beta_game_prepare_sram_code, "ax", %progbits
.p2align 2
.global beta_game_prepare_sram_code
.type beta_game_prepare_sram_code, %object
beta_game_prepare_sram_code:
    /* Executed on the aligned caller stack. The bank returns here in SRAM. */
    blx r2
    ldr r1, [sp, #24]
    ldr r2, [sp, #28]
    ldr r3, .Lprepare_sram_nvic
    dsb
    isb
    bx r2
    nop
.Lprepare_sram_nvic:
    .word 0xe000e100
.size beta_game_prepare_sram_code, .-beta_game_prepare_sram_code

.section .text.beta_game_clock_snapshot, "ax", %progbits
.global beta_game_clock_snapshot
.type beta_game_clock_snapshot, %function
.thumb_func
beta_game_clock_snapshot:
    /* Pack valid, mode, clock mux, prescaler, PLL and FLASH_STATUS. */
    ldr r0, =0x40062000
    ldr r1, [r0]
    movs r2, #0x3f
    ands r1, r2
    ldr r0, [r0, #4]
    movs r2, #5
    ands r0, r2
    lsls r0, #28
    orrs r1, r0

    ldr r0, =0x40060000
    ldr r2, [r0, #0xc]
    lsls r2, #25
    lsrs r2, #17
    orrs r1, r2
    ldr r2, [r0, #0x10]
    lsls r2, #28
    lsrs r2, #12
    orrs r1, r2
    ldr r2, [r0, #4]
    lsrs r3, r2, #8
    orrs r2, r3
    movs r3, #0xb7
    ands r2, r3
    lsls r2, #20
    orrs r1, r2
    movs r0, #1
    lsls r0, #31
    orrs r0, r1
    bx lr
.size beta_game_clock_snapshot, .-beta_game_clock_snapshot
.ltorg

.section .text.beta_game_fault_record, "ax", %progbits
.type beta_game_fault_record, %function
.thumb_func
beta_game_fault_record:
    // The caller keeps EXC_RETURN in r12 and the exception stack may be invalid.
    ldr r0, =GMS_GAME_FAULT_ADDRESS
    ldr r1, =GMS_GAME_FAULT_ENTRY_TAG
    str r1, [r0]
    dsb
    mov r1, r12
    str r1, [r0, #4]
    movs r2, #0
    str r2, [r0, #8]
    str r2, [r0, #12]
    str r2, [r0, #16]
    ldr r2, =GMS_GAME_TRACE_ADDRESS
    ldr r2, [r2]
    str r2, [r0, #20]
    adds r1, #3                  // EXC_RETURN 0xFFFFFFFD uses PSP.
    beq .Lfault_record_psp
    adds r1, #4                  // EXC_RETURN 0xFFFFFFF9 uses Thread/MSP.
    beq .Lfault_record_msp
    adds r1, #8                  // EXC_RETURN 0xFFFFFFF1 uses Handler/MSP.
    bne .Lfault_record_done
.Lfault_record_msp:
    mrs r2, msp
    str r2, [r0, #8]
    ldr r1, =GMS_MSP_STACK_ADDRESS
    subs r3, r2, r1
    ldr r1, =(GMS_MSP_STACK_END - GMS_MSP_STACK_ADDRESS - 32)
    cmp r3, r1
    bhi .Lfault_record_done
    lsls r3, r2, #30
    bne .Lfault_record_done
    ldr r1, [r2, #24]
    str r1, [r0, #12]
    ldr r1, [r2, #20]
    str r1, [r0, #16]
    ldr r3, =GMS_GAME_FAULT_REG_ADDRESS
    ldr r1, [r2, #0]
    str r1, [r3, #0]
    ldr r1, [r2, #4]
    str r1, [r3, #4]
    ldr r1, [r2, #8]
    str r1, [r3, #8]
    ldr r1, [r2, #12]
    str r1, [r3, #12]
    ldr r1, [r2, #16]
    str r1, [r3, #16]
    ldr r1, [r2, #28]
    str r1, [r3, #20]
    dsb
    ldr r1, =GMS_GAME_FAULT_FRAME_TAG
    str r1, [r0]
    b .Lfault_record_done
.Lfault_record_psp:
    mrs r2, psp
    str r2, [r0, #8]
.Lfault_record_done:
    dsb
    bx lr
.size beta_game_fault_record, .-beta_game_fault_record
.ltorg

.section .text.beta_game_call_bank, "ax", %progbits
.global beta_game_call_bank
.type beta_game_call_bank, %function
.thumb_func
beta_game_call_bank:
    // Record the actual branch target without changing the bank arguments.
    push {r0, r1}
    ldr r0, =GMS_GAME_CALL_ADDRESS
    movs r1, #0
    str r1, [r0]
    str r3, [r0, #4]
    ldr r1, =GMS_GAME_ARENA_ADDRESS
    str r1, [r0, #8]
    mov r12, r1
    ldr r1, =GMS_GAME_BANK_METADATA_ADDRESS
    ldrh r1, [r1]
    add r1, r12
    str r1, [r0, #12]
    ldr r1, =0x40060024
    ldr r1, [r1]
    lsls r1, r1, #29
    lsrs r1, r1, #29
    str r1, [r0, #16]
    ldr r1, =GMS_GAME_TRACE_ADDRESS
    ldr r1, [r1]
    str r1, [r0, #20]
    dsb
    ldr r1, =GMS_GAME_CALL_TAG
    str r1, [r0]
    dsb
    pop {r0, r1}

    // Save the host's registers while still presenting their original values to the bank.
    push {r3-r7, lr}
    mov r4, r8
    mov r5, r9
    mov r6, r10
    mov r7, r11
    push {r4-r7}
    ldr r4, [sp, #20]
    ldr r5, [sp, #24]
    ldr r6, [sp, #28]
    ldr r7, [sp, #32]
    blx r3
    pop {r4-r7}
    mov r8, r4
    mov r9, r5
    mov r10, r6
    mov r11, r7
    pop {r3-r7, pc}
.size beta_game_call_bank, .-beta_game_call_bank
.ltorg

.section .text.beta_game_stack_arm, "ax", %progbits
.global beta_game_stack_arm
.type beta_game_stack_arm, %function
.thumb_func
beta_game_stack_arm:
    mrs r2, msp
    mrs r3, primask
    cpsid i
    movs r1, #0
    ldr r0, =GMS_GAME_CALL_ADDRESS
    str r1, [r0]
    str r1, [r0, #(GMS_GAME_FAULT_ADDRESS - GMS_GAME_CALL_ADDRESS)]
    ldr r0, =GMS_GAME_CLOCK_ACTIVE_ADDRESS
    str r1, [r0]
    str r1, [r0, #4]
    str r1, [r0, #8]
    ldr r0, =GMS_GAME_STACK_ADDRESS
    str r1, [r0, #8]
    ldr r1, =GMS_MSP_STACK_END
    cmp r2, r1
    bhi .Lstack_arm_done
    ldr r1, =GMS_MSP_STACK_ADDRESS
    cmp r2, r1
    bls .Lstack_arm_done
    lsls r1, r2, #30
    bne .Lstack_arm_done
    str r2, [r0]
    str r2, [r0, #4]
    mov r12, r0
    ldr r1, =GMS_MSP_STACK_ADDRESS
.Lstack_paint_word:
    // Each word is checked against its own address at the next reset.
    mvns r0, r1
    stmia r1!, {r0}
    cmp r1, r2
    blo .Lstack_paint_word
    mov r0, r12
    ldr r1, =GMS_GAME_STACK_ARMED
    str r1, [r0, #8]
    dsb
.Lstack_arm_done:
    msr primask, r3
    bx lr
.size beta_game_stack_arm, .-beta_game_stack_arm
.ltorg

.section .text.beta_game_stack_sample, "ax", %progbits
.global beta_game_stack_sample
.type beta_game_stack_sample, %function
.thumb_func
beta_game_stack_sample:
    // The sample callers execute in the foreground, never in a nested ISR.
    ldr r0, =GMS_GAME_STACK_ADDRESS
    ldr r1, [r0, #8]
    ldr r2, =GMS_GAME_STACK_ARMED
    cmp r1, r2
    bne .Lstack_sample_done
    mrs r1, msp
    ldr r2, [r0]
    cmp r1, r2
    bhs .Lstack_sample_done
    str r1, [r0]
.Lstack_sample_done:
    bx lr
.size beta_game_stack_sample, .-beta_game_stack_sample
.ltorg

.section .text.beta_game_stack_capture, "ax", %progbits
.global beta_game_stack_capture
.type beta_game_stack_capture, %function
.thumb_func
beta_game_stack_capture:
    // Runs without a stack before the stock scatter load zeros USER RAM.
    ldr r4, =GMS_GAME_STACK_ADDRESS
    ldr r5, [r4, #8]
    ldr r6, =GMS_GAME_STACK_ARMED
    cmp r5, r6
    bne .Lstack_stock_start
    ldr r5, =0x40060014
    ldr r5, [r5]
    movs r6, #31
    ands r5, r6
    cmp r5, #1
    bne .Lstack_capture_invalid
    ldr r5, [r4, #4]
    ldr r6, =GMS_MSP_STACK_ADDRESS
    cmp r5, r6
    bls .Lstack_capture_invalid
    ldr r7, =GMS_MSP_STACK_END
    cmp r5, r7
    bhi .Lstack_capture_invalid
    lsls r7, r5, #30
    bne .Lstack_capture_invalid
.Lstack_scan_word:
    ldr r7, [r6]
    mvns r0, r6
    cmp r7, r0
    bne .Lstack_capture_write
    adds r6, #4
    cmp r6, r5
    blo .Lstack_scan_word
    movs r6, #0
.Lstack_capture_write:
    str r6, [r4, #4]
    ldr r5, =GMS_GAME_STACK_CAPTURED
    ldr r7, =GMS_MSP_STACK_ADDRESS
    cmp r6, r7
    bne .Lstack_capture_finish
    adds r5, #1 // Reached the bottom word, or the canary was lost.
    b .Lstack_capture_finish
.Lstack_capture_invalid:
    movs r5, #0
.Lstack_capture_finish:
    str r5, [r4, #8]
    dsb
.Lstack_stock_start:
    ldr r0, =0x000000c1
    bx r0
.size beta_game_stack_capture, .-beta_game_stack_capture
.ltorg

.section .text.beta_rgb_wired_suspend, "ax", %progbits
.global beta_rgb_wired_suspend
.type beta_rgb_wired_suspend, %function
.thumb_func
beta_rgb_wired_suspend:
    push {r4, lr}
    bl beta_rgb_keep_awake
    cmp r0, #0
    bne .Lwired_suspend_done
    movs r0, #100
    ldr r1, =0x6F79
    blx r1
    movs r0, #0
.Lwired_suspend_done:
    // The caller uses Z to choose between native suspend and the USB service tail.
    pop {r4, pc}
.size beta_rgb_wired_suspend, .-beta_rgb_wired_suspend
.ltorg

.section .text.beta_usb_wired_resume, "ax", %progbits
.global beta_usb_wired_resume
.type beta_usb_wired_resume, %function
.thumb_func
beta_usb_wired_resume:
    // Active RGB can bypass native sleep, which normally consumes this request.
    ldr r0, =0x200012D4
    ldr r1, [r0]
    movs r2, #2
    bics r1, r2
    movs r2, #4
    orrs r1, r2
    str r1, [r0]
    ldr r3, =0x1455
    bx r3
.size beta_usb_wired_resume, .-beta_usb_wired_resume
.ltorg

