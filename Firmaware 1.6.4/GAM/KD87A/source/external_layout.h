#ifndef BETA_EXTERNAL_LAYOUT_H
#define BETA_EXTERNAL_LAYOUT_H

#include "nor_bus.h"
#include "settings_journal.h"

enum { BETA_NOTICE_SECTOR = 0xFEC000, BETA_SETTINGS_FIRST = 0xFED000, BETA_SETTINGS_END = 0xFF5000 };

void beta_external_init(void);
bool beta_external_settings_ready(void);
bool beta_external_theme_range_allowed(void);
bool beta_external_provision_pending(void);
void beta_external_provision_step(void);
BetaSettingsJournal *beta_external_journal(void);
/* OK transfers a held, clean NOR read lease to the LCD writer. Other results
   release it or retain it under the existing external-reader recovery owner. */
BetaNorResult beta_external_lcd_claim(void);
BetaNorResult beta_external_game_claim(void);
BetaNorResult beta_external_read_chunk(uint32_t address, uint8_t *out, unsigned count);
BetaNorResult beta_external_read_theme_burst(uint32_t address, uint8_t *out, unsigned count);
bool beta_external_boot_read(uint32_t address, uint8_t *out, unsigned count);

#endif
