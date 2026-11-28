.syntax unified
.cpu cortex-m0
.thumb

.section .text.beta_rgb_publish_pwm_guarded, "ax", %progbits
.global beta_rgb_publish_pwm_guarded
.type beta_rgb_publish_pwm_guarded, %function

.equ STAGING_STRIDE, 256
.equ STOCK_STRIDE, 294
.equ PUBLISHED_BYTES, 252

.macro copy_60_words
    .rept 10
        ldmia r0!, {r2-r7}
        stmia r1!, {r2-r7}
    .endr
.endm

.macro publish_offset_plane
    // Red and blue start two bytes off a word boundary in stock SRAM.
    // The staging plane has a leading halfword to align the middle.
    ldrh r2, [r0, #2]
    strh r2, [r1]
    adds r0, #4
    adds r1, #2
    copy_60_words
    ldmia r0!, {r2, r3}
    stmia r1!, {r2, r3}
    ldrh r2, [r0]
    strh r2, [r1]
.endm

.thumb_func
beta_rgb_publish_pwm_guarded:
    // Recheck the source immediately before the short atomic frame copy.
    push {r4-r7}
    mrs r4, primask
    cpsid i
    ldr r5, [r2]
    cmp r5, r3
    bne .Ldiscard_frame
    mov r12, r4

    publish_offset_plane
    adds r0, #(STAGING_STRIDE - PUBLISHED_BYTES)
    adds r1, #(STOCK_STRIDE - PUBLISHED_BYTES + 2)

    // Green starts word-aligned and uses no leading staging halfword.
    copy_60_words
    ldmia r0!, {r2-r4}
    stmia r1!, {r2-r4}
    adds r0, #(STAGING_STRIDE - PUBLISHED_BYTES)
    adds r1, #(STOCK_STRIDE - PUBLISHED_BYTES)

    publish_offset_plane

    mov r2, r12
    msr primask, r2
    pop {r4-r7}
    movs r0, #1
    bx lr
.Ldiscard_frame:
    msr primask, r4
    pop {r4-r7}
    movs r0, #0
    bx lr
.size beta_rgb_publish_pwm_guarded, .-beta_rgb_publish_pwm_guarded
