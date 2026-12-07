#ifndef BETA_LCD_THEME_H
#define BETA_LCD_THEME_H

#include "nor_bus.h"

enum {
    BETA_THEME_OWNER_SECTOR = 0xFC9000,
    BETA_THEME_SLOT_START = 0xFCA000,
    BETA_THEME_SLOT_END = 0xFEA000,
    BETA_THEME_HEADER_BYTES = 32,
    BETA_THEME_LEGACY_PAYLOAD_BYTES = BETA_THEME_SLOT_END - BETA_THEME_SLOT_START - BETA_THEME_HEADER_BYTES,
    BETA_THEME_DMA_FORMAT = 5,
    BETA_THEME_FRAME_FORMAT = 6,
    BETA_THEME_OSD_FORMAT = 7,
    BETA_THEME_DICTIONARY_FORMAT = 8,
    BETA_THEME_COMPACT_CLOCK_FORMAT = 9,
    BETA_THEME_GENERIC_FORMAT = 10,
    BETA_THEME_WIRE_FORMAT = 11, /* Historical BE slot marker; restored renderer rejects it. */
    BETA_THEME_PANEL = 1u,
    BETA_THEME_ALTERNATE_COLON = 2u,
    BETA_THEME_WEEKDAY_DIVIDER = 4u,
    BETA_THEME_PROFILE_COVER = 8u,
    BETA_THEME_USB_RIGHT = 16u,
    BETA_THEME_MOVIE = 128u,
    BETA_THEME_MOVIE_MAX_FRAMES = 69,
    BETA_THEME_MOVIE_REFS_BYTES = 254,
    BETA_THEME_MOVIE_MEDIA_COUNT = 10,
    BETA_THEME_MOVIE_PROFILE_COUNT = 3,
    BETA_THEME_MOVIE_PROFILE_MAX_FRAMES = 62,
    BETA_THEME_MOVIE_PROFILE_DURATION = 2000,
    BETA_THEME_DICTIONARY_BLOCK_BYTES = 512,
    BETA_THEME_DICTIONARY_FOOTER_BYTES = 16,
    BETA_THEME_DMA_CLOCK_PANEL_BYTES = 240 * 135 * 2,
    BETA_THEME_INDICATORS_BYTES = 24,
    BETA_THEME_CLOCK_INDICATORS_BYTES = 30,
    BETA_THEME_EYE_FRAMES = 8,
    BETA_THEME_EVENT_COUNT = 15,
    BETA_THEME_EVENT_ENTRY_BYTES = 8,
    BETA_THEME_EVENT_TRACK_BYTES = 12,
    BETA_THEME_EVENT_CLEAN_STRIP_BYTES = 240 * 35 * 2,
    BETA_THEME_FAST_PACKET_BYTES = 48,
    BETA_THEME_FAST_WINDOW_BYTES = 768,
    BETA_THEME_DISPLAY_NONE = 0,
    BETA_THEME_DISPLAY_PENDING = 1,
    BETA_THEME_DISPLAY_DRAWN = 2,
    BETA_THEME_DISPLAY_REJECTED = 3,
};

/* Startup queues a read-only verification in the existing foreground worker. */
/* Format10 describes behavior directly. Older catalog IDs are translated only
   at this compatibility boundary; no renderer branches on a catalog identity. */
static inline bool beta_theme_is_movie(const uint8_t *header)
{
    return header[4] == BETA_THEME_GENERIC_FORMAT && header[5] == BETA_THEME_MOVIE;
}
static inline bool beta_theme_movie_has_media(const uint8_t *header)
{
    return beta_theme_is_movie(header) && (header[7] & 2u) != 0;
}
static inline bool beta_theme_movie_has_profiles(const uint8_t *header)
{
    return beta_theme_is_movie(header) && (header[7] & 4u) != 0;
}
static inline unsigned beta_theme_features(const uint8_t *header)
{
    if (header[4] >= BETA_THEME_GENERIC_FORMAT) return header[5] & 31u;
    return header[5] == 3u ? BETA_THEME_PANEL | BETA_THEME_WEEKDAY_DIVIDER | BETA_THEME_USB_RIGHT :
           header[5] == 2u ? BETA_THEME_ALTERNATE_COLON | BETA_THEME_PROFILE_COVER : 0u;
}

void beta_theme_init(void);
unsigned beta_theme_request(uint32_t tx, const uint8_t *body, unsigned size,
                            uint8_t *out, unsigned *length);
void beta_theme_fast_push(uint32_t tx, uint32_t offset, const uint8_t *data, unsigned length);
bool beta_theme_pending(void);
void beta_theme_step(void);
void beta_theme_end_session(void);
void beta_theme_request_reset(void);
bool beta_theme_ready(void);
uint32_t beta_theme_payload_size(void);
bool beta_theme_contiguous_address(uint32_t offset, unsigned count, uint32_t *address);
BetaNorResult beta_theme_read(uint32_t offset, uint8_t *out, unsigned count);
BetaNorResult beta_theme_read_restore_row(uint32_t offset);
/* Restored prepared RGB565LE dictionary and optional black panel.
   Format11 BE slots must be reinstalled, never reinterpreted as format10. */
bool beta_theme_dictionary(uint32_t *pool_address, uint32_t *pool_bytes, uint32_t *zero_address);

/* Supplied by the transport and renderer. */
void beta_theme_complete(unsigned status);
void beta_theme_changed(void);
unsigned beta_theme_display_status(void);
void beta_theme_indicators_changed(uint8_t flags);
void beta_theme_num_changed(uint8_t flags);
/* Prepared footer pixels must use the same layout as the renderer's lamp
   rectangles, including while a newer presence edge is still pending. */
bool beta_theme_has_prepared_footer(void);
bool beta_theme_num_layout_selected(void);
void beta_theme_event(unsigned index);

#endif
