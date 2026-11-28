#ifndef KD_TICK_COUNTER_H
#define KD_TICK_COUNTER_H
#include "medved.h"
#define KD_TICK_MASK UINT32_C(0x0000ffff)
#define KD_SYSTICK_MASK UINT32_C(0x00ffffff)
#define KD_TIMER_TICK_CYCLES UINT32_C(96)
#define KD_TIMER_SAMPLE_LIMIT UINT32_C(50000)
#define KD_TICK_HZ UINT32_C(48000000)
#define KD_TICK_PER_MS UINT32_C(48000)
#define KD_TICK_SAMPLE_LIMIT UINT32_C(4800000)
/* Pure arithmetic on observations, not a timer/MCU model. The caller MUST
   observe at least every 100 ms while PLL VCO stays 96 MHz. CT16B4 counts
   upward at 500 kHz; accumulated cycles retain nominal 48 MHz units for callers.
   A missed whole 16-bit revolution cannot be detected from current-value samples alone. */
typedef struct {
  uint32_t last,cycles,milliseconds,remainder;
  bool ready;
} kd_tick_counter;
md_result kd_tick_counter_init(kd_tick_counter *,uint32_t current);
md_result kd_tick_counter_sample(kd_tick_counter *,uint32_t current);
#endif
