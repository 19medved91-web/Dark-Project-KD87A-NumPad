/* New ARMv6-M ABI adapters. ARM rtabi32 5.3/5.4 specifies the interfaces,
   not an imported implementation. All BL boundaries keep SP aligned to8. */
.syntax unified
.cpu cortex-m0
.thumb
.section .text.__aeabi_uidivmod,"ax",%progbits
.global __aeabi_uidivmod
.type __aeabi_uidivmod,%function
.thumb_func
__aeabi_uidivmod:
 push {r4,lr}
 sub sp,#8
 mov r2,sp
 bl kd_divide_u32
 cmp r0,#0
 beq .Lunsigned_zero
 ldr r0,[sp,#0]
 ldr r1,[sp,#4]
 add sp,#8
 pop {r4,pc}
.Lunsigned_zero:
 bl __aeabi_idiv0
 b .Lunsigned_zero
.size __aeabi_uidivmod,.-__aeabi_uidivmod
.section .text.__aeabi_idivmod,"ax",%progbits
.global __aeabi_idivmod
.type __aeabi_idivmod,%function
.thumb_func
__aeabi_idivmod:
 push {r4,lr}
 sub sp,#8
 mov r2,sp
 bl kd_divide_i32
 cmp r0,#0
 beq .Lsigned_zero
 ldr r0,[sp,#0]
 ldr r1,[sp,#4]
 add sp,#8
 pop {r4,pc}
.Lsigned_zero:
 bl __aeabi_idiv0
 b .Lsigned_zero
.size __aeabi_idivmod,.-__aeabi_idivmod
.global __aeabi_idiv
.thumb_set __aeabi_idiv,__aeabi_idivmod
.section .text.__aeabi_idiv0,"ax",%progbits
.global __aeabi_idiv0
.type __aeabi_idiv0,%function
.thumb_func
__aeabi_idiv0:
 udf #0
 b __aeabi_idiv0
.size __aeabi_idiv0,.-__aeabi_idiv0
.section .text.__aeabi_memcpy,"ax",%progbits
.global __aeabi_memcpy
.type __aeabi_memcpy,%function
.thumb_func
__aeabi_memcpy:
 /* Use BL rather than a short Thumb tail branch: linked code can be far. */
 push {r4,lr}
 bl kd_bytes_copy
 pop {r4,pc}
.size __aeabi_memcpy,.-__aeabi_memcpy
.global __aeabi_memcpy4
.global __aeabi_memcpy8
.thumb_set __aeabi_memcpy4,__aeabi_memcpy
.thumb_set __aeabi_memcpy8,__aeabi_memcpy
.section .text.__aeabi_memclr,"ax",%progbits
.global __aeabi_memclr
.type __aeabi_memclr,%function
.thumb_func
__aeabi_memclr:
 push {r4,lr}
 bl kd_bytes_zero
 pop {r4,pc}
.size __aeabi_memclr,.-__aeabi_memclr
.global __aeabi_memclr4
.global __aeabi_memclr8
.thumb_set __aeabi_memclr4,__aeabi_memclr
.thumb_set __aeabi_memclr8,__aeabi_memclr
.section .text.__aeabi_memmove,"ax",%progbits
.global __aeabi_memmove
.type __aeabi_memmove,%function
.thumb_func
__aeabi_memmove:
 /* r0=destination,r1=source,r2=bytes. Forward copy is safe when dest<=src;
    otherwise reverse, also for disjoint ranges. Zero length touches nothing.
    Preserve callee-saved registers and8-byte alignment at the only BL. */
 cmp r0,r1
 bls .Lmove_forward
 push {r0,r3,r4,lr}
 adds r0,r0,r2
 adds r1,r1,r2
 cmp r2,#0
 beq .Lmove_done
.Lmove_back:
 subs r0,#1
 subs r1,#1
 ldrb r3,[r1]
 strb r3,[r0]
 subs r2,#1
 bne .Lmove_back
.Lmove_done:
 pop {r0,r3,r4,pc}
.Lmove_forward:
 push {r4,lr}
 bl kd_bytes_copy
 pop {r4,pc}
.size __aeabi_memmove,.-__aeabi_memmove
.global __aeabi_memmove4
.global __aeabi_memmove8
.thumb_set __aeabi_memmove4,__aeabi_memmove
.thumb_set __aeabi_memmove8,__aeabi_memmove
