#ifndef KD_CLOCK_H
#define KD_CLOCK_H
#include "medved.h"
typedef struct {
  uint32_t hclk_hz, pll_hz;
  bool ready;
} kd_clock_state;
/* Cold initialization with interrupts masked; caller owns this state.
   No GPIO, USB, watchdog, CodeOption or security changes. */
md_result kd_clock_start(kd_clock_state *state);
#endif
