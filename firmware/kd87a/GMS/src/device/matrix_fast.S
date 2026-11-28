#include "sram_layout.h"

.syntax unified
.cpu cortex-m0
.thumb

.section .text.beta_matrix_take_snapshot, "ax", %progbits
.global beta_matrix_take_snapshot
.type beta_matrix_take_snapshot, %function
.thumb_func
beta_matrix_take_snapshot:
    // The native foreground has confirmed ready=1. IRQ19 leaves the
    // capture buffer alone until that flag is cleared.
    ldr r0, =BETA_MATRIX_SNAPSHOT_ADDRESS
    ldr r1, =0x20001431
    .if BETA_MATRIX_SNAPSHOT_BYTES != 17 || (BETA_MATRIX_SNAPSHOT_ADDRESS & 3) != 1
    .error "Unexpected matrix snapshot size or alignment"
    .endif
    // Both bases are 1 mod 4. Copy three leading bytes, three aligned
    // words, then the last halfword without touching neighboring fields.
    .irp column,0,1,2
    ldrb r2, [r0, #\column]
    strb r2, [r1, #\column]
    .endr
    adds r0, #3
    adds r1, #3
    ldmia r0!, {r2-r4}
    stmia r1!, {r2-r4}
    ldrh r2, [r0]
    strh r2, [r1]

    // The synchronous stock collector can leave the cursor at 17.
    ldr r0, =0x20000195
    ldrb r1, [r0]
    cmp r1, #BETA_MATRIX_SNAPSHOT_BYTES
    blo .Lsnapshot_ready
    strb r7, [r0]
.Lsnapshot_ready:
    dmb
    strb r7, [r6, #1]
    // Restore the replaced instructions and continue stock debounce.
    movs r4, #0
    ldr r5, =0x20001420
    bx lr
.size beta_matrix_take_snapshot, .-beta_matrix_take_snapshot
.ltorg

.section .text.beta_matrix_sample_rows, "ax", %progbits
.global beta_matrix_sample_rows
.type beta_matrix_sample_rows, %function
.thumb_func
beta_matrix_sample_rows:
    // Native column selection and settling have completed. Read each input
    // port once and keep the native row order.
    ldr r1, =0x40046000
    ldr r1, [r1]
    lsls r0, r1, #16             // P1.14, P1.15 -> rows 0, 1
    lsrs r0, r0, #30
    lsrs r1, r1, #17             // P1.19 -> row 2
    movs r2, #4
    ands r1, r2
    orrs r0, r1

    ldr r1, =0x4004A000
    ldr r1, [r1]
    lsrs r1, r1, #16             // P3.19 -> row 3
    movs r2, #8
    ands r1, r2
    orrs r0, r1

    ldr r1, =0x40044000
    ldr r1, [r1]
    lsrs r3, r1, #15             // P0.19 -> row 4
    movs r2, #16
    ands r3, r2
    orrs r0, r3
    lsrs r1, r1, #13             // P0.18 -> row 5
    movs r2, #32
    ands r1, r2
    orrs r0, r1
    bx lr
.size beta_matrix_sample_rows, .-beta_matrix_sample_rows
.ltorg

.section .text.beta_matrix_wrap, "ax", %progbits
.global beta_matrix_wrap
.type beta_matrix_wrap, %function
.thumb_func
beta_matrix_wrap:
    // All 17 columns are captured. Skip the rest of this IRQ's triple.
    strb r5, [r7, #1]
    strb r4, [r6]
    ldr r0, =0x00006b6f
    bx r0
.size beta_matrix_wrap, .-beta_matrix_wrap
.ltorg
