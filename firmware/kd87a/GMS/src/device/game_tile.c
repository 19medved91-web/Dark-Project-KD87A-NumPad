#include "game_tile.h"
#include "game_runtime.h"
#include "sram_layout.h"
#include <limits.h>

typedef uint32_t PixelPair __attribute__((may_alias));

enum {
    HISTORY_MAP_BYTES = 17 * 10,
    HISTORY_ATLAS_BYTES = GAME_TILE_ATLAS_QUADS + 4 * 45,
    INDEXED_SPRITES = 16, CACHED_SPRITES = 6, SPRITE_LINES = 8,
    BLOCK_BANDS = GAME_TILE_BLOCK_BANDS,
    BLOCK_COLUMNS = GAME_TILE_BLOCK_COLUMNS, BLOCK_MASK = (1u << BLOCK_COLUMNS) - 1u,
    BLOCK_EMPTY = 0xf0,
    BACKGROUND_PALETTES = 4, PIXEL_PAIR_CODES = 16,
    PREPARED_SLOTS = (GAME_TILE_WIDTH + 30) / 16,
    PREPARED_LINES = 16, PREPARED_BYTES = PREPARED_LINES * sizeof(uint32_t),
    HUD_BYTES = 256, PAUSE_LABEL_ROWS = 10, PAUSE_SCALE = 2,
    PAUSE_OPTION_HEIGHT = PAUSE_LABEL_ROWS * PAUSE_SCALE,
    PAUSE_LABEL_WIDTH = 32 * PAUSE_SCALE, PAUSE_LABEL_MARGIN = 7,
    PAUSE_OPTION_WIDTH = PAUSE_LABEL_WIDTH + 2 * PAUSE_LABEL_MARGIN,
    PAUSE_GAP = 4, PAUSE_HEIGHT = 2 * PAUSE_OPTION_HEIGHT + PAUSE_GAP,
    PAUSE_X = (GAME_TILE_WIDTH - 2 * PAUSE_OPTION_WIDTH - PAUSE_GAP) / 2,
    PAUSE_Y = (GAME_TILE_HEIGHT - PAUSE_HEIGHT) / 2,
};

_Static_assert(PREPARED_SLOTS * (PREPARED_BYTES + 2) <= GAME_TILE_TEXTURE_BYTES,
               "Prepared background must fit the game texture workspace");

typedef struct {
    uint32_t texture, blank_bands, hud_offset;
    uint16_t sprite_bands[BLOCK_BANDS];
    uint32_t sprite_art[CACHED_SPRITES][SPRITE_LINES];
    uint16_t sprite_offset[CACHED_SPRITES];
    uint8_t atlas[HISTORY_ATLAS_BYTES], map[HISTORY_MAP_BYTES];
    uint8_t top, map_x, map_top, stride, tiles, metas;
    uint8_t terrain[BLOCK_BANDS];
    uint16_t coverage[BLOCK_BANDS], dirty[BLOCK_BANDS];
    uint8_t hud[GAME_TILE_HUD_PAIRS];
    uint16_t sprite_reads;
    bool valid, palette_ready;
} GameTileHistory;

// The packed theme writer is excluded while the game owns the LCD buffers.
#define history (*(GameTileHistory *)(uintptr_t)BETA_THEME_DECODED_ADDRESS)
_Static_assert(sizeof(GameTileHistory) <= BETA_THEME_DECODED_END - BETA_THEME_DECODED_ADDRESS,
               "Game history must fit the existing theme decode buffer");
// Game LCD jobs and theme DMA dictionary reads are mutually exclusive.
#define pixel_pairs ((const uint32_t (*)[PIXEL_PAIR_CODES])(uintptr_t)BETA_LCD_DICTIONARY_REFS_ADDRESS)
_Static_assert(sizeof(*pixel_pairs) * BACKGROUND_PALETTES <=
                   BETA_LCD_DICTIONARY_REFS_END - BETA_LCD_DICTIONARY_REFS_ADDRESS,
               "Pixel pairs must fit the existing LCD dictionary workspace");

__attribute__((noinline, minsize)) static void prepare_pixel_pairs(const uint16_t *colors)
{
    uint32_t (*table)[PIXEL_PAIR_CODES] = (void *)(uintptr_t)BETA_LCD_DICTIONARY_REFS_ADDRESS;
    for (unsigned palette = 0; palette < BACKGROUND_PALETTES; ++palette, colors += 4u) {
        bool same = history.palette_ready;
        for (unsigned color = 0; same && color < 4u; ++color)
            same = (uint16_t)table[palette][color * 5u] == colors[color];
        if (same) continue;
        for (unsigned pair = 0; pair < PIXEL_PAIR_CODES; ++pair)
            table[palette][pair] = colors[pair & 3u] | (uint32_t)colors[pair >> 2] << 16;
    }
    history.palette_ready = true;
}

static inline void fill_tile(uint16_t *out, uint16_t color)
{
    const uint32_t pair = color | (uint32_t)color << 16;
    const bool odd = ((uintptr_t)out & 3u) != 0;
    PixelPair *const words = (PixelPair *)(void *)(out + (unsigned)odd);
    words[0] = pair; words[1] = pair; words[2] = pair;
    if (odd) {
        out[0] = color;
        out[7] = color;
    } else words[3] = pair;
}

__attribute__((noinline)) static void draw_tile(uint16_t *out, unsigned line, const uint16_t *colors,
                             unsigned skip, unsigned span)
{
    if (span == 8u) {
        if (((line ^ (line >> 2)) & 0x3fffu) == 0) {
            fill_tile(out, colors[line & 3u]);
        } else {
#pragma clang loop unroll(full)
            for (unsigned i = 0; i < 8u; ++i) out[i] = colors[(line >> (2u * i)) & 3u];
        }
        return;
    }
    line >>= 2u * skip;
    for (unsigned i = 0; i < span; ++i, line >>= 2) out[i] = colors[line & 3u];
}

static inline void draw_aligned_tile(uint16_t *out, unsigned line, const uint16_t *colors,
                                     unsigned palette)
{
    if (palette >= BACKGROUND_PALETTES) {
        draw_tile(out, line, colors, 0, 8);
        return;
    }
    PixelPair *const words = (PixelPair *)(void *)out;
    const uint32_t *const pairs = pixel_pairs[palette];
    if (((line ^ (line >> 2)) & 0x3fffu) == 0) {
        const uint32_t pair = pairs[line & 15u];
        words[0] = words[1] = words[2] = words[3] = pair;
        return;
    }
#pragma clang loop unroll(full)
    for (unsigned pair = 0; pair < 4u; ++pair)
        words[pair] = pairs[(line >> (4u * pair)) & 15u];
}

static unsigned map_cell(const uint8_t *column, unsigned shift)
{
    unsigned packed = column[0];
    if (shift >= 4u) packed |= (unsigned)column[1] << 8;
    return (packed >> shift) & 63u;
}

static unsigned prepared_slot(const uint8_t *tags, unsigned cell)
{
    unsigned slot = 0;
    while (slot < PREPARED_SLOTS && tags[slot] != cell) ++slot;
    return slot;
}

__attribute__((noinline, minsize, section(".game_prepared_cache"))) static bool prepare_background_band(
    const GameAssets *assets, const GameTileScene *scene, GameTileRows *rows, unsigned band)
{
    uint8_t *const texture = game_tile_tail(assets) - GAME_TILE_TEXTURE_BYTES;
    uint8_t *const tags = texture + PREPARED_SLOTS * PREPARED_BYTES;
    uint8_t *const slots = tags + PREPARED_SLOTS;
    const unsigned bit = band * 6u;
    const unsigned cells = ((scene->map_x & 15u) + GAME_TILE_WIDTH + 15u) >> 4;
    const uint8_t *column = assets->work + (scene->map_x >> 4) * scene->map_column_bytes + (bit >> 3);
    unsigned used = 0;
    rows->background_band = UINT8_MAX;
    // Reserve hits for the whole visible band before replacing any entry.
    for (unsigned i = 0; i < cells; ++i, column += scene->map_column_bytes) {
        const unsigned cell = map_cell(column, bit & 7u);
        if (cell >= scene->meta_count) return false;
        rows->background[i] = (uint8_t)cell;
        slots[i] = (uint8_t)prepared_slot(tags, cell);
        used |= 1u << slots[i];
    }
    for (unsigned i = 0; i < cells; ++i) {
        const unsigned cell = rows->background[i];
        unsigned slot = slots[i];
        if (slot == PREPARED_SLOTS) {
            slot = prepared_slot(tags, cell);
            if (slot == PREPARED_SLOTS) {
                for (slot = 0; used & (1u << slot); ++slot) {}
                tags[slot] = UINT8_MAX;
                if (!assets->read(scene->texture_offset + cell * PREPARED_BYTES,
                                  texture + slot * PREPARED_BYTES, PREPARED_BYTES))
                    return false;
                tags[slot] = (uint8_t)cell;
            }
            used |= 1u << slot;
        }
        rows->background[i] = (uint8_t)slot;
    }
    rows->background_band = (uint8_t)band;
    return true;
}

__attribute__((noinline, section(".game_prepared"))) static bool draw_prepared_background(uint16_t *out, unsigned map_y,
    unsigned x, unsigned count, const uint8_t *atlas, const GameAssets *assets,
    const GameTileScene *scene, GameTileRows *rows)
{
    const unsigned band = map_y >> 4;
    if (rows->background_band != band && !prepare_background_band(assets, scene, rows, band))
        return false;
    const uint32_t *const quads = (const void *)(atlas + GAME_TILE_ATLAS_QUADS);
    const uint32_t *const texture = (const void *)(game_tile_tail(assets) - GAME_TILE_TEXTURE_BYTES);
    const uint8_t *const tags = (const void *)(texture + PREPARED_SLOTS * PREPARED_LINES);
    const uint16_t *const palette = (const void *)atlas;
    unsigned clip = scene->map_x & 15u, remaining = count;
    unsigned previous = UINT_MAX;
    for (unsigned i = x >> 4; remaining; ++i) {
        const unsigned slot = rows->background[i];
        const unsigned span = remaining < 16u - clip ? remaining : 16u - clip;
        if (span == 16u && slot == previous) {
            PixelPair *const dest = (void *)out;
            const PixelPair *const src = (const void *)(out - 16u);
#pragma clang loop unroll(full)
            for (unsigned word = 0; word < 8u; ++word) dest[word] = src[word];
        } else {
            const unsigned color = quads[tags[slot]] >> 28;
            const uint16_t *const colors = palette + color * 4u;
            const uint32_t line = texture[slot * PREPARED_LINES + (map_y & 15u)];
            if (span == 16u) {
                draw_aligned_tile(out, (uint16_t)line, colors, color);
                draw_aligned_tile(out + 8u, line >> 16, colors, color);
            } else {
                // Clip the prepared 16-pixel row at the viewport edges.
                for (unsigned pixel = 0; pixel < span; ++pixel)
                    out[pixel] = colors[(line >> (2u * (clip + pixel))) & 3u];
            }
        }
        previous = span == 16u ? slot : UINT_MAX;
        remaining -= span;
        out += span;
        clip = 0;
    }
    return true;
}

__attribute__((noinline, minsize)) static void fill_background_band(GameTileRows *cache,
    unsigned band, unsigned x, const uint8_t *map, const GameTileScene *scene)
{
    const unsigned bit = band * 6u;
    const unsigned shift = bit & 7u;
    const unsigned cells = ((x & 15u) + GAME_TILE_WIDTH + 15u) >> 4;
    const uint8_t *column = map + (x >> 4) * scene->map_column_bytes + (bit >> 3);
    for (unsigned i = 0; i < cells; ++i, column += scene->map_column_bytes)
        cache->background[i] = (uint8_t)map_cell(column, shift);
    cache->background_band = (uint8_t)band;
}

static void draw_background(uint16_t *out, unsigned y, unsigned x, unsigned count,
                            const uint8_t *map, const uint8_t *atlas, const uint16_t *patterns,
                            const GameTileScene *scene, GameTileRows *cache)
{
    const uint16_t *const palette = (const uint16_t *)(const void *)atlas;
    const unsigned map_y = y - scene->map_top;
    if ((scene->blank_bands >> (map_y >> 3)) & 1u) {
        const uint16_t color = palette[0];
        for (; count >= 8u; count -= 8u, out += 8) fill_tile(out, color);
        for (unsigned i = 0; i < count; ++i) out[i] = color;
        return;
    }
    const uint32_t *const quads = (const uint32_t *)(const void *)(atlas + GAME_TILE_ATLAS_QUADS);
    const unsigned quadrant = (map_y & 8u) ? 14u : 0u;
    const unsigned bit = (map_y >> 4) * 6u;
    const uint8_t *column = map + (x >> 4) * scene->map_column_bytes + (bit >> 3);
    const unsigned shift = bit & 7u;
    const uint16_t *const rows = patterns + (map_y & 7u);
    unsigned clip = x & 15u;
    if (cache && cache->background_band != map_y >> 4)
        fill_background_band(cache, map_y >> 4, scene->map_x, map, scene);
    const uint8_t *cached = cache ? cache->background + ((x - scene->map_x) >> 4) : 0;
    if (cached) {
        if (clip != 0) {
            const uint32_t quad = quads[*cached++];
            const uint16_t *const colors = palette + (quad >> 28) * 4u;
            const unsigned tiles = quad >> quadrant;
            if (clip < 8u) {
                draw_tile(out, rows[(tiles & 127u) * 8u], colors, clip, 8u - clip);
                out += 8u - clip;
                draw_tile(out, rows[((tiles >> 7) & 127u) * 8u], colors, 0, 8u);
                out += 8;
            } else {
                draw_tile(out, rows[((tiles >> 7) & 127u) * 8u], colors, clip - 8u, 16u - clip);
                out += 16u - clip;
            }
            count -= 16u - clip;
        }
        const uint16_t *previous = 0;
        uint32_t previous_tiles = UINT32_MAX;
        for (; count >= 16u; count -= 16u, out += 16) {
            const uint32_t quad = quads[*cached++];
            const unsigned tiles = ((quad >> quadrant) & 0x3fffu) | (quad & 0xf0000000u);
            if (tiles == previous_tiles) {
                PixelPair *const dest = (PixelPair *)(void *)out;
                const PixelPair *const src = (const PixelPair *)(const void *)previous;
#pragma clang loop unroll(full)
                for (unsigned word = 0; word < 8u; ++word) dest[word] = src[word];
            } else {
                const unsigned color = quad >> 28;
                const uint16_t *const colors = palette + color * 4u;
                draw_aligned_tile(out, rows[(tiles & 127u) * 8u], colors, color);
                draw_aligned_tile(out + 8, rows[((tiles >> 7) & 127u) * 8u], colors, color);
                previous = out;
                previous_tiles = tiles;
            }
        }
        if (count != 0) {
            const uint32_t quad = quads[*cached];
            const uint16_t *const colors = palette + (quad >> 28) * 4u;
            const unsigned tiles = quad >> quadrant;
            const unsigned left = count < 8u ? count : 8u;
            draw_tile(out, rows[(tiles & 127u) * 8u], colors, 0, left);
            if (count > 8u)
                draw_tile(out + 8, rows[((tiles >> 7) & 127u) * 8u], colors, 0, count - 8u);
        }
        return;
    }
    while (count) {
        const uint32_t quad = quads[map_cell(column, shift)];
        const uint16_t *const colors = palette + (quad >> 28) * 4u;
        const unsigned tiles = quad >> quadrant;
        // Decode one map cell for both 8-pixel tiles.
        if (clip < 8u) {
            const unsigned left = 8u - clip;
            const unsigned span = count < left ? count : left;
            draw_tile(out, rows[(tiles & 127u) * 8u], colors, clip, span);
            out += span;
            count -= span;
            if (!count) break;
            clip = 8u;
        }
        const unsigned right = 16u - clip;
        const unsigned span = count < right ? count : right;
        draw_tile(out, rows[((tiles >> 7) & 127u) * 8u], colors, clip - 8u, span);
        out += span;
        count -= span;
        if (!count) break;
        column += scene->map_column_bytes;
        clip = 0;
    }
}

__attribute__((noinline)) static void paint_sprite(uint16_t *out, int left, unsigned width,
                                                  uint32_t line, const uint16_t *colors,
                                                  bool mirror, unsigned count)
{
    if (!line || left >= (int)count || left + (int)width <= 0) return;
    const unsigned first = left < 0 ? (unsigned)-left : 0u;
    const unsigned remaining = (unsigned)((int)count - left);
    const unsigned last = width < remaining ? width : remaining;
    if (!mirror && width <= 16u) {
        line >>= 2u * first;
        for (unsigned x = first; x < last && line; ++x, line >>= 2) {
            const unsigned color = line & 3u;
            if (color) out[left + x] = colors[color];
        }
        return;
    }
    if (mirror && (width == 8u || width == 16u)) {
        // Traverse the destination backward and consume the packed row forward.
        // This also skips the transparent run at the left edge of the source.
        line >>= 2u * (width - last);
        for (unsigned x = last; x > first && line; line >>= 2) {
            const unsigned color = line & 3u;
            --x;
            if (color) out[left + (int)x] = colors[color];
        }
        return;
    }
    // Wide moving platforms repeat their 16-pixel source pattern.
    const unsigned start = (mirror ? (width == 8u ? 14u : 30u) - 2u * first : 2u * first) & 30u;
    const unsigned step = mirror ? 30u : 2u;
    line = __builtin_rotateright32(line, start);
    for (unsigned x = first; x < last; ++x, line = __builtin_rotateright32(line, step)) {
        const unsigned color = line & 3u;
        if (color != 0) out[left + x] = colors[color];
    }
}

static bool draw_player(uint16_t *out, unsigned y, unsigned camera, unsigned count,
                        GameTileFrame *frame, const uint16_t *colors, const GameAssets *assets)
{
    const GameTileScene *const scene = &frame->scene;
    const unsigned row = y - scene->player_top;
    const int left = (int)scene->player_x - (int)camera;
    if (row >= scene->player_height || (unsigned)(left + 15) >= count + 15u) return true;
    uint32_t line;
    if (y - frame->top < 16u) {
        if (!assets->read(frame->player_offset + row * 4u, (uint8_t *)&line, sizeof(line))) return false;
    } else {
        const unsigned chunk = row >> 2;
        if (chunk != frame->player_half) {
            if (!assets->read(frame->player_offset + chunk * sizeof(frame->player),
                              (uint8_t *)frame->player, sizeof(frame->player))) return false;
            frame->player_half = (uint8_t)chunk;
        }
        line = frame->player[row & 3u];
    }
    paint_sprite(out, left, 16u, line, colors, scene->player_mirror != 0, count);
    return true;
}

static inline const GameTileSprite *sprite_at(const GameTileFrame *frame, const uint8_t *tail,
                                               unsigned index)
{
    return index < GAME_TILE_LOCAL_SPRITES ? &frame->sprite[index] :
        (const GameTileSprite *)(const void *)(tail + GAME_TILE_TAIL_BYTES) -
            (index - GAME_TILE_LOCAL_SPRITES + 1u);
}

static unsigned sprite_source_row(const GameTileSprite *sprite, unsigned row)
{
    if ((sprite->style & GAME_TILE_SPRITE_REPEAT_16) && row >= 8u) row = 8u + (row & 15u);
    if (sprite->style & GAME_TILE_SPRITE_FLIP_Y) row = sprite->height - row - 1u;
    return row;
}

// Source art is immutable while this game is loaded. Camera coordinates
// and sprite palette stay on the live drawing path.
__attribute__((noinline, minsize)) static bool sprite_art_line(
    unsigned index, uint32_t art, unsigned row, uint32_t *line, const GameAssets *assets)
{
    const uint32_t offset = art + sizeof(*line) * (row & ~(SPRITE_LINES - 1u));
    if (offset >= UINT16_MAX) return false;
    for (unsigned slot = 0; slot < CACHED_SPRITES; ++slot) {
        if (history.sprite_offset[slot] == offset) {
            *line = history.sprite_art[slot][row & (SPRITE_LINES - 1u)];
            return true;
        }
    }
    // Give the first six sprites in this screen band slots; excess sprites keep pair reads.
    if (index >= CACHED_SPRITES) return false;
    history.sprite_offset[index] = UINT16_MAX;
    if (!assets->read(offset, (uint8_t *)history.sprite_art[index],
                      sizeof(history.sprite_art[index]))) return false;
    history.sprite_offset[index] = (uint16_t)offset;
    *line = history.sprite_art[index][row & (SPRITE_LINES - 1u)];
    return true;
}

static unsigned first_sprite(unsigned mask)
{
    unsigned index = 0;
    if ((mask & 255u) == 0) { mask >>= 8; index += 8; }
    if ((mask & 15u) == 0) { mask >>= 4; index += 4; }
    if ((mask & 3u) == 0) { mask >>= 2; index += 2; }
    return index + ((mask & 1u) == 0);
}

static bool draw_sprites(uint16_t *out, unsigned camera, unsigned count, unsigned y,
                         const GameTileFrame *frame, const uint8_t *tail,
                         const uint32_t *chain_art, const GameAssets *assets, GameTileRows *cache)
{
    const uint16_t *const palette = (const uint16_t *)(const void *)tail;
    const unsigned display_row = y - frame->top;
    const bool first = display_row % GAME_TILE_ROWS_PER_JOB == 0;
    if (cache && first) cache->sprite_cached = 0;
    const bool indexed = cache && frame->sprites <= INDEXED_SPRITES;
    unsigned visible = indexed ? history.sprite_bands[display_row / GAME_TILE_BLOCK_ROWS] : 0;
    for (unsigned next = 0; indexed ? visible != 0 : next < frame->sprites;) {
        const unsigned i = indexed ? first_sprite(visible) : next++;
        visible &= visible - 1u;
        const GameTileSprite *const sprite = sprite_at(frame, tail, i);
        const uint16_t *const colors = palette + (sprite->style & 3u) * 4u;
        const int left = (int)sprite->x - (int)camera;
        unsigned row = y - sprite->y;
        if (sprite->style & GAME_TILE_SPRITE_CHAIN) {
            const int8_t *position = (const int8_t *)tail + sprite->art;
            for (unsigned n = 0; n < sprite->height; ++n, position += 2) {
                const unsigned source = row - position[1];
                if (source < 8u)
                    paint_sprite(out, left + position[0], 8, chain_art[source], colors, false, count);
            }
        } else {
            if (row >= sprite->height ||
                (unsigned)(left + sprite->width - 1) >= count + sprite->width - 1u) continue;
            const unsigned source = sprite_source_row(sprite, row);
            uint32_t line;
            if (indexed && sprite_art_line(next++, sprite->art, source, &line, assets)) goto paint;
            if (cache && i < GAME_TILE_SPRITE_ROW_CACHE) {
                const unsigned bit = 1u << i;
                if (cache->sprite_cached & bit) {
                    line = cache->sprite_next[i];
                    goto paint;
                }
                if (first && display_row + 1u < GAME_TILE_HEIGHT && row + 1u < sprite->height) {
                    // Wrapped rows and unsupported ranges keep the single-row path.
                    const unsigned next = sprite_source_row(sprite, row + 1u);
                    const bool reverse = next < source;
                    const unsigned start = reverse ? next : source;
                    const unsigned end = reverse ? source : next;
                    uint32_t pair[2];
                    if (end - start == 1u &&
                        assets->read(sprite->art + 4u * start, (uint8_t *)pair, sizeof(pair))) {
                        line = pair[reverse];
                        cache->sprite_next[i] = pair[!reverse];
                        cache->sprite_cached |= (uint16_t)bit;
                        goto paint;
                    }
                }
            }
            if (!assets->read(sprite->art + 4u * source, (uint8_t *)&line, sizeof(line))) return false;
        paint:
            paint_sprite(out, left, sprite->width, line, colors,
                         (sprite->style & GAME_TILE_SPRITE_FLIP_X) != 0, count);
        }
    }
    return true;
}

__attribute__((noinline)) static void paint_mask(uint16_t *out, unsigned bits, uint16_t ink)
{
    for (; bits != 0; ++out, bits >>= 1) if (bits & 1u) *out = ink;
}

__attribute__((noinline, minsize)) static bool draw_text(uint16_t *out, unsigned y, unsigned x, unsigned count,
                      const uint8_t *atlas, GameTileFrame *frame, const GameAssets *assets, bool first)
{
    const GameTileScene *const scene = &frame->scene;
    if (scene->hud_offset == UINT32_MAX) return true;
    if (y < 16u) {
        uint8_t *const rows = frame->hud_row;
        if (first) {
            frame->player_half = UINT8_MAX;
            if (!assets->read(scene->hud_offset + 16u * y, rows, sizeof(frame->hud_row))) return false;
        }
        const unsigned end = (x + count) / 16u;
        for (unsigned pair = x >> 4; pair < end; ++pair, out += 16) {
            /* Atlas header pairs 1 through 14 hold the authored title. */
            const unsigned index = y < 8u ? (pair ? atlas[33u + pair] : 0xffu) : frame->hud[pair];
            const unsigned ink = rows[index & 15u] | (unsigned)rows[index >> 4] << 8;
            paint_mask(out, (ink << 1) & 65535u, 0);
            paint_mask(out, ink, 0xffff);
        }
        return true;
    }
    unsigned menu_y = y - PAUSE_Y;
    if (scene->pause_selection == UINT8_MAX || menu_y >= PAUSE_HEIGHT) return true;
    const unsigned first_option = menu_y >= PAUSE_OPTION_HEIGHT ? 2u : 0u;
    if (first_option) {
        menu_y -= PAUSE_OPTION_HEIGHT;
        if (menu_y < PAUSE_GAP) return true;
        menu_y -= PAUSE_GAP;
    }
    uint32_t masks[2];
    const uint32_t offset = HUD_BYTES + (menu_y / PAUSE_SCALE) * 16u + first_option * 4u;
    if (!assets->read(scene->hud_offset + offset, (uint8_t *)masks, sizeof(masks))) return false;
    for (unsigned col = 0; col < 2u; ++col) {
        const unsigned left = PAUSE_X + col * (PAUSE_OPTION_WIDTH + PAUSE_GAP);
        const unsigned right = left + PAUSE_OPTION_WIDTH;
        const unsigned start = left > x ? left : x;
        const unsigned end = right < x + count ? right : x + count;
        const bool selected = scene->pause_selection == first_option + col;
        const uint16_t color = selected ? 0x6b60 : 0x1927;
        for (unsigned pixel = start; pixel < end; ++pixel) {
            const unsigned label_x = pixel - left - PAUSE_LABEL_MARGIN;
            const bool ink = label_x < PAUSE_LABEL_WIDTH &&
                ((masks[col] >> (label_x / PAUSE_SCALE)) & 1u) != 0;
            out[pixel - x] = ink ? 0xffff : color;
        }
    }
    return true;
}

static GameTileRows *tile_rows(const GameAssets *assets)
{
    // The package keeps session data after GameTileFrame. Its entire
    // scratch area must survive classification and drawing.
    return (GameTileRows *)(void *)(assets->row_tail + GAME_TILE_PACKAGE_SCRATCH_BYTES);
}

static unsigned block_union(unsigned a, unsigned b)
{
    const unsigned left = (a >> 4) < (b >> 4) ? a >> 4 : b >> 4;
    const unsigned right = (a & 15u) > (b & 15u) ? a & 15u : b & 15u;
    return left << 4 | right;
}

static unsigned block_range(unsigned left, unsigned right)
{
    return ((2u << right) - 1u) ^ ((1u << left) - 1u);
}

static unsigned terrain_blocks(unsigned range)
{
    return range == BLOCK_EMPTY ? 0u : block_range(range >> 4, range & 15u);
}

__attribute__((noinline, minsize)) static void mark_blocks(uint16_t *bands, int left, int top,
                                                          unsigned width, unsigned height, unsigned sprite)
{
    int right = left + (int)width;
    int end = top + (int)height;
    if (left < 0) left = 0;
    if (right > GAME_TILE_WIDTH) right = GAME_TILE_WIDTH;
    if (top < 0) top = 0;
    if (end > GAME_TILE_HEIGHT) end = GAME_TILE_HEIGHT;
    if (left >= right || top >= end) return;
    const unsigned start = (unsigned)left >> 4, end_column = (unsigned)(right - 1) >> 4;
    const unsigned range = bands ? block_range(start, end_column) : start * 16u + end_column;
    const unsigned last = (unsigned)(end - 1) / GAME_TILE_BLOCK_ROWS;
    for (unsigned band = (unsigned)top / GAME_TILE_BLOCK_ROWS; band <= last; ++band) {
        if (bands) {
            bands[band] |= (uint16_t)range;
            if (sprite) history.sprite_bands[band] |= (uint16_t)sprite;
        } else {
            history.terrain[band] = (uint8_t)block_union(history.terrain[band], range);
        }
    }
}

static bool touches_screen(int left, unsigned width)
{
    return width && left < GAME_TILE_WIDTH && left + (int)width > 0;
}

__attribute__((noinline, minsize, section(".game_equal"))) static bool equal_bytes(
    const uint8_t *a, const uint8_t *b, unsigned size)
{
    for (unsigned i = 0; i < size; ++i)
        if (a[i] != b[i]) return false;
    return true;
}

__attribute__((noinline, minsize, section(".game_copy"))) static void copy_bytes(
    uint8_t *out, const uint8_t *in, unsigned size)
{
    for (unsigned i = 0; i < size; ++i) out[i] = in[i];
}

// The atlas contains visual tile IDs. Collision data and object behavior
// never enter the display comparison.
__attribute__((noinline, minsize)) static void scan_terrain(const GameAssets *assets,
    const GameTileFrame *frame, const uint8_t *atlas, bool compare)
{
    const GameTileScene *const scene = &frame->scene;
    const uint32_t *const quads = (const void *)(atlas + GAME_TILE_ATLAS_QUADS);
    const uint16_t *const palette = (const void *)atlas;
    const unsigned first_y = frame->top - scene->map_top;
    for (unsigned band = 0; band < BLOCK_BANDS; ++band) history.terrain[band] = BLOCK_EMPTY;
    // Inspect each visible 8-pixel half of a metatile once, even when
    // the camera crop puts that half across two screen blocks.
    for (unsigned y = first_y & ~7u; y < first_y + GAME_TILE_HEIGHT; y += 8u) {
        const unsigned row = y >> 4;
        const unsigned bit = row * 6u, shift = bit & 7u;
        const unsigned half = (y & 8u) ? 14u : 0u;
        unsigned offset = (scene->map_x >> 4) * scene->map_column_bytes + (bit >> 3);
        const int top = (int)y - (int)first_y;
        const bool blank = (scene->blank_bands & (UINT32_C(1) << (y >> 3))) != 0;
        if (blank && !compare) continue;
        int first = GAME_TILE_WIDTH, last = 0;
        int changed_first = GAME_TILE_WIDTH, changed_last = 0;
        for (int x = -(int)(scene->map_x & 15u); x < GAME_TILE_WIDTH;
             x += 16, offset += scene->map_column_bytes) {
            const unsigned cell = map_cell(assets->work + offset, shift);
            const uint32_t quad = quads[cell];
            if (!blank && (((quad >> half) & 0x3fffu) || palette[(quad >> 28) * 4u] != palette[0])) {
                if (first == GAME_TILE_WIDTH) first = x;
                last = x + 16;
            }
            if (compare && cell != map_cell(history.map + offset, shift)) {
                if (changed_first == GAME_TILE_WIDTH) changed_first = x;
                changed_last = x + 16;
            }
        }
        if (first < last) mark_blocks(0, first, top, (unsigned)(last - first), 8, 0);
        if (changed_first < changed_last)
            mark_blocks(history.dirty, changed_first, top, (unsigned)(changed_last - changed_first), 8, 0);
    }
}

__attribute__((noinline, minsize)) static void compare_background(const GameAssets *assets,
    const GameTileFrame *frame)
{
    const GameTileScene *const scene = &frame->scene;
    const uint8_t *const atlas = game_tile_tail(assets) + GAME_TILE_SPRITE_PALETTES;
    const unsigned stride = scene->map_column_bytes;
    const unsigned columns = ((scene->map_x + GAME_TILE_WIDTH - 1u) >> 4) + 1u;
    const unsigned map_bytes = columns * stride;
    const unsigned atlas_bytes = GAME_TILE_ATLAS_QUADS + 4u * scene->meta_count;
    const unsigned top = frame->top - scene->map_top;
    const unsigned bottom = top + GAME_TILE_HEIGHT - 1u;
    // A larger map or atlas still uses full-width transfers.
    const bool supported = stride && map_bytes <= sizeof(history.map) &&
        atlas_bytes <= sizeof(history.atlas) && frame->top >= scene->map_top &&
        bottom < 256u && (((bottom >> 4) + 1u) * 6u + 7u) / 8u <= stride;

    const bool previous = supported && history.valid;
    const bool same_frame = previous &&
        history.top == frame->top && history.map_x == scene->map_x &&
        history.map_top == scene->map_top && history.stride == stride &&
        history.tiles == scene->tile_count && history.metas == scene->meta_count &&
        history.texture == scene->texture_offset;
    const bool same_atlas = previous && history.texture == scene->texture_offset &&
        history.tiles == scene->tile_count && history.metas == scene->meta_count &&
        equal_bytes(atlas, history.atlas, atlas_bytes);
    const bool same_map = same_frame && equal_bytes(assets->work, history.map, map_bytes);
    const uint32_t changed_blank = scene->blank_bands ^ history.blank_bands;
    const bool moved = !same_frame;
    const bool full = !previous || !equal_bytes(atlas, history.atlas, 2);
    const bool has_hud = scene->hud_offset != UINT32_MAX;
    const uint16_t *const next_coverage = tile_rows(assets)->next_coverage;
    for (unsigned band = 0; band < BLOCK_BANDS; ++band) {
        const unsigned overlays = history.coverage[band] | next_coverage[band];
        history.coverage[band] = next_coverage[band];
        history.dirty[band] = (uint16_t)(full ? BLOCK_MASK :
            moved || !same_atlas || changed_blank ? overlays | terrain_blocks(history.terrain[band]) : overlays);
    }
    if (supported && (!same_map || !same_atlas || changed_blank)) {
        scan_terrain(assets, frame, atlas, same_frame && same_atlas);
        if (!full)
            for (unsigned band = 0; band < BLOCK_BANDS; ++band)
                if (moved || !same_atlas || changed_blank)
                    history.dirty[band] |= (uint16_t)terrain_blocks(history.terrain[band]);
    }
    if (scene->hud_offset != history.hud_offset || (has_hud && !same_atlas)) {
        history.dirty[0] = history.dirty[1] = BLOCK_MASK;
        if (has_hud) copy_bytes(history.hud, frame->hud, sizeof(history.hud));
    } else if (has_hud) {
        for (unsigned pair = 0; pair < GAME_TILE_HUD_PAIRS; ++pair) {
            const uint8_t value = frame->hud[pair];
            if (value != history.hud[pair]) {
                history.dirty[1] |= (uint16_t)(1u << pair);
                history.hud[pair] = value;
            }
        }
    }
    history.hud_offset = scene->hud_offset;
    history.valid = false;
    if (!supported) { history.stride = 0; return; }
    if (!same_atlas) copy_bytes(history.atlas, atlas, atlas_bytes);
    if (!same_map) copy_bytes(history.map, assets->work, map_bytes);
    history.texture = scene->texture_offset;
    history.blank_bands = scene->blank_bands;
    history.top = frame->top;
    history.map_x = scene->map_x;
    history.map_top = scene->map_top;
    history.stride = (uint8_t)stride;
    history.tiles = scene->tile_count;
    history.metas = scene->meta_count;
}

__attribute__((noinline, minsize)) void beta_game_tile_classify_rows(const GameAssets *assets)
{
    const GameTileFrame *const frame = (const GameTileFrame *)(const void *)assets->row_tail;
    const GameTileScene *const scene = &frame->scene;
    GameTileRows *const rows = tile_rows(assets);
    for (unsigned i = 0; i < GAME_TILE_PAIR_WORDS; ++i)
        rows->solid[i] = 0;
    for (unsigned band = 0; band < BLOCK_BANDS; ++band) {
        history.sprite_bands[band] = 0;
        rows->next_coverage[band] = 0;
    }
    rows->background_band = UINT8_MAX;

    if (scene->hud_offset != UINT32_MAX && scene->pause_selection != UINT8_MAX)
        mark_blocks(rows->next_coverage, PAUSE_X, PAUSE_Y, 2 * PAUSE_OPTION_WIDTH + PAUSE_GAP, PAUSE_HEIGHT, 0);
    mark_blocks(rows->next_coverage, (int)scene->player_x - scene->camera_x,
                scene->player_top - (int)frame->top, 16, scene->player_height, 0);
    const uint8_t *const tail = game_tile_tail(assets);
    history.sprite_reads = 0;
    for (unsigned i = 0; i < frame->sprites; ++i) {
        const GameTileSprite *const sprite = sprite_at(frame, tail, i);
        const int top = (int)sprite->y - frame->top, left = (int)sprite->x - scene->camera_x;
        const unsigned bit = frame->sprites <= INDEXED_SPRITES ? 1u << i : 0;
        if (sprite->style & GAME_TILE_SPRITE_CHAIN) {
            const int8_t *position = (const int8_t *)tail + sprite->art;
            for (unsigned n = 0; n < sprite->height; ++n, position += 2)
                if (touches_screen(left + position[0], 8))
                    mark_blocks(rows->next_coverage, left + position[0], top + position[1], 8, 8, bit);
        } else if (touches_screen(left, sprite->width)) {
            history.sprite_reads |= (uint16_t)bit;
            mark_blocks(rows->next_coverage, left, top, sprite->width, sprite->height, bit);
        }
    }
    // Only completely empty pairs can use the panel's solid-color cache.
    for (unsigned pair = 0; pair < GAME_TILE_ROW_PAIRS; ++pair) {
        const unsigned row = pair * GAME_TILE_ROWS_PER_JOB;
        if ((scene->hud_offset != UINT32_MAX && row < 16u) ||
            rows->next_coverage[row / GAME_TILE_BLOCK_ROWS] != 0)
            continue;
        const unsigned y = row + frame->top - scene->map_top;
        const unsigned band0 = y >> 3;
        const unsigned band1 = (y + (row + 1u < GAME_TILE_HEIGHT)) >> 3;
        if (band0 < 32u && band1 < 32u && (scene->blank_bands & (UINT32_C(1) << band0)) &&
            (scene->blank_bands & (UINT32_C(1) << band1)))
            rows->solid[pair >> 5] |= UINT32_C(1) << (pair & 31u);
    }
    prepare_pixel_pairs((const uint16_t *)(const void *)(tail + GAME_TILE_SPRITE_PALETTES));
    compare_background(assets, frame);
}

void beta_game_tile_invalidate(void)
{
    history.valid = history.palette_ready = false;
    for (unsigned i = 0; i < CACHED_SPRITES; ++i) history.sprite_offset[i] = UINT16_MAX;
}

__attribute__((noinline, minsize)) bool beta_game_tile_needs_nor(const GameAssets *assets, unsigned row)
{
    const GameTileFrame *const frame = (const GameTileFrame *)(const void *)assets->row_tail;
    const GameTileScene *const scene = &frame->scene;
    const int end = (int)row + GAME_TILE_ROWS_PER_JOB;
    if (frame->texture_ready == 2u) {
        const unsigned cached = tile_rows(assets)->background_band;
        for (unsigned y = row; y < (unsigned)end && y < GAME_TILE_HEIGHT; ++y) {
            const unsigned map_y = y + frame->top - scene->map_top;
            if (cached != (map_y >> 4) && !(scene->blank_bands & (1u << (map_y >> 3))))
                return true;
        }
    }
    if (frame->sprites > INDEXED_SPRITES ||
        (history.sprite_bands[row / GAME_TILE_BLOCK_ROWS] & history.sprite_reads) != 0)
        return true;
    if (scene->hud_offset != UINT32_MAX &&
        (row < 16u || (scene->pause_selection != UINT8_MAX && row < PAUSE_Y + PAUSE_HEIGHT && end > PAUSE_Y)))
        return true;
    const int player_y = scene->player_top - (int)frame->top;
    return scene->player_height && player_y < end && player_y + scene->player_height > (int)row &&
        touches_screen((int)scene->player_x - scene->camera_x, 16);
}

void beta_game_tile_commit(void)
{
    history.valid = history.stride != 0;
}

bool beta_game_tile_solid_pair(const GameAssets *assets, unsigned row, uint16_t *color)
{
    const unsigned pair = row / GAME_TILE_ROWS_PER_JOB;
    if ((tile_rows(assets)->solid[pair >> 5] & (UINT32_C(1) << (pair & 31u))) == 0) return false;
    const uint8_t *const atlas = game_tile_tail(assets) + GAME_TILE_SPRITE_PALETTES;
    *color = *(const uint16_t *)(const void *)atlas;
    return true;
}

__attribute__((minsize))
unsigned beta_game_tile_block(unsigned row, unsigned column, unsigned *x, unsigned *width)
{
    const unsigned mask = history.dirty[row / GAME_TILE_BLOCK_ROWS] >> column;
    if (!mask) {
        *width = 0;
        return BLOCK_COLUMNS;
    }
    const unsigned first = first_sprite(mask);
    unsigned end = BLOCK_COLUMNS;
    while ((mask >> (end - 1u)) == 0u) --end;
    unsigned next = BLOCK_COLUMNS;
    if (!column) {
        // Spend the second window on the widest clean run of at least two blocks.
        // Ignore zeros outside the dirty span and keep the leftmost run on ties.
        unsigned longest = ~(mask | (mask >> 1u)) & ((1u << (end - 1u)) - (1u << first));
        if (longest) {
            unsigned length = 2u;
            // Adjacent starts extend a clean run by one block.
            for (unsigned longer = longest & (longest >> 1u); longer; longer = longest & (longest >> 1u)) {
                longest = longer;
                ++length;
            }
            end = first_sprite(longest);
            next = end + length;
        }
    }
    *x = (column + first) * 16u;
    *width = (end - first) * 16u;
    return next;
}

__attribute__((noinline, minsize)) bool beta_game_tile_prepare(const GameAssets *assets, bool prepared)
{
    GameTileFrame *const frame = (GameTileFrame *)(void *)assets->row_tail;
    if (frame->texture_ready) return true;
    const unsigned bytes = 16u * frame->scene.tile_count;
    uint8_t *const tail = game_tile_tail(assets);
    uint8_t *const texture = tail - GAME_TILE_TEXTURE_BYTES;
    if (texture < assets->bank_tail) return false;
    if (prepared && frame->follow != GAME_TILE_RESIDENT_FORMAT6) {
        const GameTileScene *const scene = &frame->scene;
        const unsigned bottom = frame->top + GAME_TILE_HEIGHT - 1u - scene->map_top;
        const unsigned columns = (scene->map_x + GAME_TILE_WIDTH + 15u) >> 4;
        if (frame->top < scene->map_top || bottom >= 256u ||
            ((bottom / 16u + 1u) * 6u + 7u) / 8u > scene->map_column_bytes ||
            columns * scene->map_column_bytes > HISTORY_MAP_BYTES ||
            !scene->meta_count || scene->meta_count > 64u) return false;
        uint8_t *const tags = texture + PREPARED_SLOTS * PREPARED_BYTES;
        for (unsigned i = 0; i < PREPARED_SLOTS; ++i) tags[i] = UINT8_MAX;
        frame->texture_ready = 2;
        return true;
    }
    if (bytes == 0 || bytes > GAME_TILE_TEXTURE_BYTES ||
        !assets->read(frame->scene.texture_offset, texture, bytes)) return false;
    frame->texture_ready = 1;
    return true;
}

static bool draw_region(uint16_t *out, uint32_t y, unsigned x, unsigned count, const GameAssets *assets,
                        bool clipped_job)
{
    GameTileFrame *const frame = (GameTileFrame *)(void *)assets->row_tail;
    beta_game_trace_stage(BETA_GAME_TRACE_COMPOSE);
    if (!frame->texture_ready) return false;
    const GameTileScene *const scene = &frame->scene;
    const uint8_t *const tail = game_tile_tail(assets);
    const uint8_t *const texture = tail - GAME_TILE_TEXTURE_BYTES;
    const uint8_t *const atlas = tail + GAME_TILE_SPRITE_PALETTES;
    const unsigned world_y = y + frame->top;
    const unsigned camera = scene->camera_x + x;
    GameTileRows *const cache = clipped_job ? tile_rows(assets) : 0;
    if (frame->texture_ready == 2u) {
        if (!clipped_job) return false;
        const unsigned map_y = world_y - scene->map_top;
        if (scene->blank_bands & (1u << (map_y >> 3))) {
            const uint16_t color = *(const uint16_t *)(const void *)atlas;
            for (unsigned i = 0; i < count; i += 8u) fill_tile(out + i, color);
        } else if (!draw_prepared_background(out, map_y, x, count, atlas, assets, scene, cache)) return false;
    } else {
        draw_background(out, world_y, scene->map_x + x, count, assets->work, atlas,
                        (const uint16_t *)(const void *)texture, scene, cache);
    }
    const uint32_t *const chain_art = (const uint32_t *)(const void *)(atlas + GAME_TILE_ATLAS_QUADS +
        4u * scene->meta_count + ((2u * scene->tile_count + 3u) & ~3u));
    return draw_sprites(out, camera, count, world_y, frame, tail, chain_art, assets, cache) &&
           draw_player(out, world_y, camera, count, frame, (const uint16_t *)(const void *)tail, assets) &&
           ((y >= 16u && (scene->pause_selection == UINT8_MAX || y - PAUSE_Y >= PAUSE_HEIGHT)) ||
            draw_text(out, y, x, count, atlas, frame, assets, clipped_job || x == 0));
}

bool beta_game_tile_draw(uint16_t *out, uint32_t y, unsigned x, const GameAssets *assets)
{
    const bool whole = x == GAME_TILE_WHOLE_ROW;
    const unsigned count = whole ? GAME_TILE_WIDTH : x ? GAME_TILE_WIDTH - GAME_TILE_SPAN : GAME_TILE_SPAN;
    return draw_region(out, y, whole ? 0 : x, count, assets, whole);
}

bool beta_game_tile_draw_region(uint16_t *out, uint32_t y, unsigned x, unsigned width, const GameAssets *assets)
{
    return draw_region(out, y, x, width, assets, true);
}
