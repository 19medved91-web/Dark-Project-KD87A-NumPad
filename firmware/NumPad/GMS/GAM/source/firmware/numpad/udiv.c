#include <stdint.h>
/* Freestanding Cortex-M0 unsigned division; used by RGB profile math only.
 * No runtime library, allocation, GPIO access, or blocking peripheral wait. */
uint32_t __aeabi_uidiv(uint32_t value, uint32_t divisor) {
    uint32_t result=0u, bit=1u;
    if (!divisor) return 0u;
    while (divisor<0x80000000u && divisor<value) { divisor<<=1; bit<<=1; }
    do {
        if (value>=divisor) { value-=divisor; result|=bit; }
        divisor>>=1; bit>>=1;
    } while (bit);
    return result;
}
