#ifndef MEDVED_GAME_TILE_H
#define MEDVED_GAME_TILE_H

#include <stdbool.h>
#include <stdint.h>

typedef struct GameAssets GameAssets;

struct GameAssets {
    bool (*read)(uint32_t, uint8_t *, unsigned);
    uint8_t *work, *bank_tail;
    unsigned bank_tail_bytes;
    uint8_t *row_tail;
    bool (*draw_tile_span)(uint16_t *, uint32_t, unsigned, const GameAssets *);
};

enum {
    GAME_TILE_WIDTH = 240,
    GAME_TILE_HEIGHT = 135,
    GAME_TILE_SPAN = 144,
    GAME_TILE_WHOLE_ROW = GAME_TILE_WIDTH, /* Host only; package callbacks use x=0 or x=144. */
    GAME_TILE_TAIL_BYTES = 424,
    GAME_TILE_TEXTURE_BYTES = 1280,
    GAME_TILE_BRIDGE_BYTES = 48,
    GAME_TILE_PACKAGE_SCRATCH_BYTES = 192,
    GAME_TILE_ATLAS_QUADS = 48,
    GAME_TILE_SPRITE_PALETTES = 32,
    GAME_TILE_LOCAL_SPRITES = 9,
    GAME_TILE_HUD_PAIRS = GAME_TILE_WIDTH / 16,
    GAME_TILE_SPRITE_FLIP_X = 4,
    GAME_TILE_SPRITE_FLIP_Y = 8,
    GAME_TILE_SPRITE_REPEAT_16 = 16,
    GAME_TILE_SPRITE_CHAIN = 32,
    GAME_TILE_RESIDENT_FORMAT6 = 0x4d, /* Set GameTileFrame.follow for resident CHR in format 6. */
};

typedef struct {
    uint16_t x, art;
    uint8_t y, height, width, style;
} GameTileSprite;

typedef struct {
    uint32_t texture_offset, hud_offset, blank_bands;
    uint16_t camera_x, player_x;
    int16_t player_top;
    uint8_t map_x, map_top, map_column_bytes;
    uint8_t tile_count, meta_count;
    uint8_t player_height, player_mirror, pause_selection;
    uint8_t reserved[6];
} GameTileScene;

typedef struct {
    union { uint32_t player[4]; uint8_t hud_row[16]; };
    GameTileSprite sprite[GAME_TILE_LOCAL_SPRITES];
    GameTileScene scene;
    uint8_t hud[GAME_TILE_HUD_PAIRS];
    union { uint16_t texture_ready, sprite_floor; };
    uint16_t player_offset;
    uint8_t top, follow, sprites, player_half;
} GameTileFrame;

_Static_assert(sizeof(GameTileSprite) == 8, "Tile sprite ABI");
_Static_assert(sizeof(GameTileScene) == 32, "Tile scene ABI");
_Static_assert(sizeof(GameTileFrame) == 144, "Tile frame must fit the existing row scratch");

/* The format-5 Draw bridge and the texture share the ordinary code bank.
   Preparation data, sprite palettes, and optional chain art remain above it. */
static inline uint8_t *game_tile_tail(const GameAssets *assets)
{
    return assets->bank_tail + assets->bank_tail_bytes - GAME_TILE_TAIL_BYTES;
}

enum {
    GAME_TILE_ROWS_PER_JOB = 2,
    GAME_TILE_BLOCK_ROWS = 8,
    GAME_TILE_BLOCK_COLUMNS = GAME_TILE_WIDTH / 16,
    GAME_TILE_BLOCK_BANDS = (GAME_TILE_HEIGHT + GAME_TILE_BLOCK_ROWS - 1) / GAME_TILE_BLOCK_ROWS,
    GAME_TILE_ROW_PAIRS = (GAME_TILE_HEIGHT + 1) / GAME_TILE_ROWS_PER_JOB,
    GAME_TILE_SPRITE_ROW_CACHE = 12,
    GAME_TILE_PAIR_WORDS = (GAME_TILE_ROW_PAIRS + 31) / 32,
};
typedef struct {
    uint32_t solid[GAME_TILE_PAIR_WORDS];
    union {
        uint32_t sprite_next[GAME_TILE_SPRITE_ROW_CACHE];
        uint16_t next_coverage[GAME_TILE_BLOCK_BANDS];
    };
    uint16_t sprite_cached;
    uint8_t background[(GAME_TILE_WIDTH + 30) / 16];
    uint8_t background_band;
} GameTileRows;

void beta_game_tile_classify_rows(const GameAssets *assets);
void beta_game_tile_invalidate(void);
void beta_game_tile_commit(void);
bool beta_game_tile_needs_nor(const GameAssets *assets, unsigned row);
bool beta_game_tile_solid_pair(const GameAssets *assets, unsigned row, uint16_t *color);
// Returns the next block column, or GAME_TILE_BLOCK_COLUMNS for the last run.
// A zero width means no dirty pixels from the requested column onwards.
unsigned beta_game_tile_block(unsigned row, unsigned column, unsigned *x, unsigned *width);
bool beta_game_tile_prepare(const GameAssets *assets, bool prepared);
bool beta_game_tile_draw(uint16_t *out, uint32_t y, unsigned x, const GameAssets *assets);
bool beta_game_tile_draw_region(uint16_t *out, uint32_t y, unsigned x, unsigned width,
                               const GameAssets *assets);

#endif
