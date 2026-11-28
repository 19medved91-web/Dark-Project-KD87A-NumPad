#ifndef BETA_GAME_RUNTIME_H
#define BETA_GAME_RUNTIME_H

#include <stdbool.h>
#include <stdint.h>
#include "nor_bus.h"

enum { BETA_GAME_PASS, BETA_GAME_USED, BETA_GAME_HINT, BETA_GAME_LEAVE };

void beta_game_runtime_init(void);
bool beta_game_busy(void);
bool beta_game_owns_buffers(void);
bool beta_game_active(void);
bool beta_game_holding(void);
bool beta_game_due(void);
unsigned beta_game_chord(bool down, bool physical_fn, bool may_start);
void beta_game_input(unsigned usage, bool down);
BetaNorResult beta_game_launch(void);
void beta_game_stop(void);
void beta_game_begin_output(void);
void beta_game_end_session(void);
bool beta_game_frame(void);
unsigned beta_game_hid_pending(void);
void beta_game_hid_sent(unsigned kind);

#endif
