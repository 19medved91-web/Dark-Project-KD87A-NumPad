#ifndef BETA_NOR_TASK_H
#define BETA_NOR_TASK_H

#include "nor_bus.h"

void beta_nor_task_init(void);
void beta_nor_task_recover_idle(void);
BetaNorResult beta_nor_task_program(uint32_t address, const uint8_t *data, unsigned length);
BetaNorResult beta_nor_task_program_game_data(uint32_t address, const uint8_t *data, unsigned length);
BetaNorResult beta_nor_task_program_theme_data(uint32_t address, const uint8_t *data, unsigned length);
/* The staged page stays immutable through the terminal result. */
BetaNorResult beta_nor_task_program_theme_page(uint32_t address, const uint8_t *data, unsigned length);
BetaNorResult beta_nor_task_erase(uint32_t address);
BetaNorResult beta_nor_task_erase_theme(uint32_t address);
/* Skip the blank pre-scan only after validating the sector or block ownership. */
BetaNorResult beta_nor_task_erase_theme_owned(uint32_t address, unsigned bytes);
BetaNorResult beta_nor_task_erase_game_owned(uint32_t address);

#endif
