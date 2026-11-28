#ifndef BETA_NOR_CLEAR_H
#define BETA_NOR_CLEAR_H

#define BETA_NOR_CLEAR_ACTIVE_ADDRESS 0x20000500
#define BETA_NOR_CLEAR_BOOT_ADDRESS 0x2000050D

#ifndef __ASSEMBLER__
#include <stdbool.h>
#include <stdint.h>

enum { BETA_NOR_CLEAR_LCD_ROWS = 135 };

void beta_nor_clear_init(void);
bool beta_nor_clear_active(void);
bool beta_nor_clear_done(void);
bool beta_nor_clear_locked(void);
bool beta_nor_clear_start(void);
void beta_nor_clear_step(void);
bool beta_nor_clear_report(uint8_t out[24]);
bool beta_lcd_clear_row(unsigned row);
#endif

#endif
