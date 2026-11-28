#ifndef KD_TIMEBASE_H
#define KD_TIMEBASE_H
#include "kd_clock.h"
#include "kd_tick_counter.h"
typedef struct kd_timebase {
  const struct kd_timebase *owner;
  const kd_clock_state *clock;
  kd_tick_counter ticks;
} kd_timebase;
/* One owner in thread mode. start: cold boot, PRIMASK=1, before peripherals.
   sample: at most 100 ms between observations, including masked IRQ periods.
   CT16B4 / PLL VCO 96 MHz / PRE191 is the elapsed-time source. SysTick is
   retained only for short GPIO settle / USB drain measurements outside Flash.
   Neither timer uses interrupts; no host polling or mutable global state.
   Invalidate before HCLK changes, sleep that stops HCLK, or debugger pauses;
   this is active-runtime time, not a wall clock or a boot-unique epoch. */
md_result kd_timebase_start(kd_timebase *,const kd_clock_state *);
md_result kd_timebase_sample(kd_timebase *);
md_result kd_timebase_stop(kd_timebase *);
#endif
