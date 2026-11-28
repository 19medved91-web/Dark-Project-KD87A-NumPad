#ifndef KD_RUNTIME_SUPPORT_H
#define KD_RUNTIME_SUPPORT_H
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
typedef struct { uint32_t quotient,remainder; } kd_divmod32;
/* Bit patterns for the signed result; MIN/-1 returns MIN and zero remainder.
   A zero divisor returns false without modifying the destination. The ARM ABI
   wrapper turns this error into the required non-returning div0 handler. */
bool kd_divide_u32(uint32_t,uint32_t,kd_divmod32 *);
bool kd_divide_i32(int32_t,int32_t,kd_divmod32 *);
/* Compiler primitives: valid, non-overlapping spans, no MMIO or allocation. */
void kd_bytes_copy(void *destination,const void *source,size_t);
void kd_bytes_zero(void *destination,size_t);
#endif
