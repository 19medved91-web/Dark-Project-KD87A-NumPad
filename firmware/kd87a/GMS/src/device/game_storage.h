#ifndef BETA_GAME_STORAGE_H
#define BETA_GAME_STORAGE_H

#include "nor_bus.h"

enum {
    BETA_GAME_LEGACY = 1, BETA_GAME_BANKED = 3, BETA_GAME_FULLSCREEN = 4, BETA_GAME_TILED = 5,
    BETA_GAME_PREPARED = 6,
    BETA_GAME_HEADER_BYTES = 32,
    BETA_GAME_ARENA_BYTES = 2048,
    BETA_GAME_SAVE_BYTES = 64,
    BETA_GAME_WORK_BYTES = 224,
    BETA_GAME_BANK_METADATA = 8,
    BETA_GAME_BANK_BYTES = BETA_GAME_ARENA_BYTES - BETA_GAME_SAVE_BYTES - BETA_GAME_WORK_BYTES - BETA_GAME_BANK_METADATA,
    BETA_GAME_BANK_RECORD_BYTES = 16,
    BETA_GAME_MAX_BANKS = 32,
    BETA_GAME_ASSET_SECTORS = (BETA_NOR_GAME_ASSETS_END - BETA_NOR_GAME_SAVE_END) / BETA_NOR_SECTOR_BYTES,
    BETA_GAME_ASSET_SECTOR_DATA = BETA_NOR_SECTOR_BYTES - BETA_NOR_GAME_ASSET_TRAILER_BYTES,
    BETA_GAME_ASSET_BYTES = BETA_GAME_ASSET_SECTORS * BETA_GAME_ASSET_SECTOR_DATA,
};

typedef struct {
    uint16_t bytes, entry, prepare;
} BetaGameBank;

void beta_game_storage_init(void);
bool beta_game_storage_busy(void);
bool beta_game_start_allowed(void);
void beta_game_storage_abort(void);
void beta_game_storage_step(const uint8_t *staged);
unsigned beta_game_storage_request(const uint8_t *body, unsigned size, uint8_t *reply,
                                   unsigned *length, uint8_t *staged, bool available);
BetaNorResult beta_game_verify_installed_step(void);
void beta_game_verify_installed_cancel(void);
BetaNorResult beta_game_load(void *arena, uint16_t *entry_offsets, void **state, uint8_t *format,
                           uint8_t *draw_prepare);
/* The game worker holds a clean NOR read lease while loading and running a bank. */
BetaNorResult beta_game_load_bank_owned(unsigned bank, void *arena, BetaGameBank *loaded, bool full_width);
bool beta_game_read_assets_owned(uint32_t offset, uint8_t *out, unsigned count);
bool beta_game_read_bank_resources_owned(uint32_t offset, uint8_t *out, unsigned count);
bool beta_game_save(const void *state);
bool beta_game_stage_save(const void *state, uint8_t *staged);
uint32_t beta_game_save_result(void);
bool beta_game_restore(void *state);

#endif
