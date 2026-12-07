#ifndef BETA_CLOCK_FRAMES_H
#define BETA_CLOCK_FRAMES_H

#include <stdbool.h>
#include <stdint.h>

typedef struct {
    uint32_t offset;
    uint8_t x, y, width, height;
} BetaClockFrame;

/* Two metadata bytes {split, 0}, then opaque RGB565LE patches: forty digits,
   two colon phases, seven weekdays, thirty-one left date regions, then twelve
   right date regions. Format9 instead holds512-byte dictionary references
   for81 reachable patches (digit slot counts3/10/6/10), then the same calendar.
   Split is the exported gap between day and month masks.
   Invalid geometry returns zero. No NOR, LCD or RAM-state access occurs. */
uint32_t beta_clock_cache_bytes(const uint8_t header[32], unsigned split);

/* Slots 0..3 select a digit position (format9 tens limited to2/5); 4 selects colon phase 0/1;
   5 weekday 0..6; 6 day 0..30; 7 month 0..11. The returned offset uses the
   caller's cache_base address space and is checked against 32-bit overflow. */
bool beta_clock_frame(const uint8_t header[32], uint32_t cache_base, unsigned split,
                      unsigned slot, unsigned value, BetaClockFrame *frame);

#endif
