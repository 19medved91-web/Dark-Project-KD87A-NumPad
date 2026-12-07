#ifndef BETA_LCD_FRAME_H
#define BETA_LCD_FRAME_H

#include "nor_bus.h"

typedef enum {
    BETA_LCD_FRAME_BUSY,
    BETA_LCD_FRAME_DONE,
    BETA_LCD_FRAME_ERROR,
} BetaLcdFrameResult;

/* A frame is row-major RGB565LE, two bytes per pixel, in contiguous NOR.
   The SONiX SPI DMA path packs it for the display's 16-bit MSB-first output. */
/* CPU base/mask spans and asynchronous prepared frames share one writer.
   CPU spans contain prepared display-order bytes, exactly2*width*(end-first).
   Call end after every successful begin, including a failed byte. */
bool beta_lcd_cpu_begin(unsigned x, unsigned width, unsigned first, unsigned end, unsigned *budget);
bool beta_lcd_cpu_byte(unsigned value, unsigned *budget);
bool beta_lcd_cpu_end(void);
/* Game rectangles use their own SPI format transition and completion. */
bool beta_lcd_game_skip_rows(unsigned row, bool solid, uint16_t color);
void beta_lcd_game_record_solid(unsigned row);
void beta_lcd_game_reset_history(void);
bool beta_lcd_game_begin(unsigned first, unsigned end, unsigned *budget);
bool beta_lcd_game_begin_rect(unsigned x, unsigned width, unsigned first, unsigned end, unsigned *budget);
bool beta_lcd_game_send_span(const uint16_t *pixels, unsigned count, bool first);
bool beta_lcd_game_end(void);
/* Legacy game and theme restore rows. */
bool beta_lcd_game_row(unsigned row, const uint16_t *pixels);
bool beta_lcd_game_view(unsigned row, const uint16_t *pixels, bool paint_margins);
void beta_lcd_frame_init(void);
BetaNorResult beta_lcd_frame_start(unsigned x, unsigned y, unsigned width,
                                  unsigned height, uint32_t address);
/* Exact raw RGB565LE dictionary blocks; all references are copied and checked
   before the NOR/LCD frame lease is armed. No pixel decoding occurs in IRQ. */
BetaNorResult beta_lcd_frame_start_dictionary(unsigned x, unsigned y, unsigned width,
    unsigned height, uint32_t refs_physical, uint32_t pool_physical,
    uint32_t pool_bytes, uint32_t zero_physical);
/* Read-only continuation capability for the SPI0 IRQ-owned NOR helper. */
bool beta_lcd_frame_read_owned(uint32_t generation);
bool beta_lcd_frame_chain_owned(uint32_t generation);
bool beta_lcd_frame_active(void);
/* Called only by existing LCD jobs and their existing timeout callback.
   DONE/ERROR remains sticky until the next start or explicit cancel. */
BetaLcdFrameResult beta_lcd_frame_poll(void);
/* Cleanup also supports the native non-returning BOOT interrupt path. */
void beta_lcd_frame_cancel(void);
void beta_lcd_frame_irq(void);

#endif
