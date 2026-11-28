#include "lcd_theme.h"
#include "clock_frames.h"
#include "crc32.h"
#include "external_layout.h"
#include "kd_runtime_support.h"
#include "nor_task.h"
#include "sram_layout.h"
#include <stddef.h>

enum {
    IDLE, BOOT_OWNER, BOOT_TOKENS, BOOT_COMMIT, BOOT_VERIFY, BOOT_METADATA,
    CLAIM_SCAN, CLAIM_WRITE,
    EXPANSION_OWNER, EXPANSION_SEAL_SCAN, EXPANSION_SEAL_ERASE, EXPANSION_SEAL_WRITE,
    EXPANSION_MARK_SCAN, EXPANSION_DATA_SCAN, EXPANSION_DATA_ERASE, EXPANSION_MARK,
    INVALIDATE, ERASE, DATA, FAST_CHECK, FAST_DATA, PACKED_CHECK, PACKED_DATA, COMMIT, COMMIT_SEAL, RESET,
};

enum {
    STATUS_OK, STATUS_FORMAT, STATUS_STALE, STATUS_RANGE,
    STATUS_BUSY, STATUS_UNSUPPORTED, STATUS_CRC, STATUS_IO,
    STATUS_EXPANSION_OCCUPIED = 9,
    STATUS_PENDING = 10,
    STATUS_WINDOW_DISCARDED = 11,
};

enum {
    TOKEN_FIRST = BETA_THEME_OWNER_SECTOR + 8,
    TOKEN_COUNT = BETA_THEME_SLOT_START - TOKEN_FIRST,
    PAYLOAD = BETA_THEME_SLOT_START + 32,
    LEGACY_CAPACITY = BETA_THEME_SLOT_END - PAYLOAD,
    EXPANSION_OWNER_SECTOR = BETA_NOR_THEME_EXPANSION_START,
    EXPANSION_MARK_FIRST = EXPANSION_OWNER_SECTOR + 8,
    EXPANSION_PAYLOAD = EXPANSION_OWNER_SECTOR + BETA_NOR_SECTOR_BYTES,
    EXPANSION_BYTES = BETA_NOR_THEME_EXPANSION_END - EXPANSION_PAYLOAD,
    EXPANSION_SECTORS = EXPANSION_BYTES / BETA_NOR_SECTOR_BYTES,
    CAPACITY = LEGACY_CAPACITY + EXPANSION_BYTES,
    BASE_BYTES = BETA_THEME_HEADER_BYTES + 240 * 135 * 2,
    EVENT_TABLE_BYTES = BETA_THEME_EVENT_COUNT * BETA_THEME_EVENT_ENTRY_BYTES,
    TRACK_TABLE_BYTES = BETA_THEME_EVENT_COUNT * BETA_THEME_EVENT_TRACK_BYTES,
    MAX_READ_WAITS = 600,
    PACKED_HISTORY_READS = 6,
};

#define OWNER_MAGIC UINT32_C(0x31574F4D) /* MOW1 */
#define EXPANSION_MAGIC UINT32_C(0x3158454D) /* MEX1 */
#define COMMIT_MAGIC UINT32_C(0x3154434D) /* MCT1 */
#define PACKAGE_MAGIC UINT32_C(0x3148544D) /* MTH1 */
#define DICTIONARY_MAGIC UINT32_C(0x3144424D) /* MBD1 */

typedef struct {
    uint32_t magic, inverse, token, bytes, crc;
    uint32_t metadata_crc, metadata_inverse, seal;
} ThemeCommit;

_Static_assert(offsetof(ThemeCommit, metadata_crc) == 20u &&
               offsetof(ThemeCommit, seal) == 28u && sizeof(ThemeCommit) == 32u,
               "Sealed manifest must preserve the legacy20-byte commit prefix");

typedef struct {
    uint32_t magic, pool, bytes, zero;
} ThemeDictionary;

#define dictionary (*(ThemeDictionary *)(uintptr_t)BETA_THEME_DICTIONARY_STATE_ADDRESS)
_Static_assert(sizeof(ThemeDictionary) == BETA_THEME_DICTIONARY_FOOTER_BYTES &&
               BETA_THEME_DICTIONARY_STATE_ADDRESS >= BETA_CLOCK_FRAME_STATE_END &&
               BETA_THEME_DICTIONARY_STATE_ADDRESS + sizeof(ThemeDictionary) <=
                   BETA_THEME_DICTIONARY_STATE_END,
               "Theme dictionary metadata exceeds its dedicated SRAM slot");

typedef struct {
    volatile uint32_t tx;
    uint32_t bytes, crc, running_crc, cursor, offset, footer_offset, previous_bytes;
    uint32_t fast_expected_crc, fast_crc, packed_stream_crc;
    uint16_t token, token_high, waits;
    uint16_t expansion_needed, expansion_owned, expansion_erase;
    uint16_t fast_count, part;
    uint16_t decoded_count, packed_input, packed_distance;
    volatile uint8_t phase;
    uint8_t count, format, theme, packed_run;
    volatile bool ready, cancelled, reset;
    bool owned, claimable, mutating, reading, expansion_reclaim, fast_error;
    uint8_t header[BETA_THEME_HEADER_BYTES], buffer[BETA_NOR_TRANSFER_BYTES];
    uint8_t footer[BETA_THEME_INDICATORS_BYTES + BETA_THEME_CLOCK_INDICATORS_BYTES + TRACK_TABLE_BYTES];
    uint8_t clock_split, clock_reserved;
} ThemeState;

#define state (*(ThemeState *)(uintptr_t)0x20000284u)
#define fast_buffer ((uint8_t *)(uintptr_t)BETA_THEME_FAST_BUFFER_ADDRESS)
#define decoded_buffer ((uint8_t *)(uintptr_t)BETA_THEME_DECODED_ADDRESS)
_Static_assert(sizeof(ThemeState) <= 0x17Cu, "Theme storage overlaps LCD renderer state");
_Static_assert(sizeof(((ThemeState *)0)->footer) >= BETA_THEME_MOVIE_PROFILE_COUNT * 12u + 12u,
               "Movie profile directory and streaming scratch exceed existing footer workspace");
_Static_assert(offsetof(ThemeState, clock_split) == 0x17Au &&
               offsetof(ThemeState, clock_split) == offsetof(ThemeState, footer) +
                   sizeof(((ThemeState *)0)->footer) &&
               offsetof(ThemeState, clock_reserved) == offsetof(ThemeState, clock_split) + 1u,
               "Clock metadata must occupy the existing two-byte tail padding");
_Static_assert(BETA_THEME_FAST_BUFFER_END - BETA_THEME_FAST_BUFFER_ADDRESS == BETA_THEME_FAST_WINDOW_BYTES,
               "Theme window must match the audited SRAM allocation");
_Static_assert(BETA_THEME_DECODED_END - BETA_THEME_DECODED_ADDRESS == BETA_THEME_FAST_WINDOW_BYTES,
               "Decoded theme window must match the audited SRAM allocation");
_Static_assert(BETA_THEME_OWNER_SECTOR == BETA_NOR_START &&
               BETA_THEME_SLOT_END - BETA_THEME_SLOT_START == 0x20000 && sizeof(ThemeCommit) <= 32,
               "Theme storage overlaps a system partition");
_Static_assert(CAPACITY + BETA_NOR_SECTOR_BYTES + 32 == 0x620000 &&
               EXPANSION_MARK_FIRST + EXPANSION_SECTORS <= EXPANSION_PAYLOAD,
               "Theme capacity or ownership ledger boundaries differ");

static uint32_t lock_interrupts(void)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\ncpsid i" : "=r"(mask) :: "memory");
    return mask;
}

static void restore_interrupts(uint32_t mask)
{
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
}

static uint32_t get32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 | (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}

static void put32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) {
        p[i] = (uint8_t)value;
        value >>= 8;
    }
}

static unsigned mask_bytes(unsigned width, unsigned height)
{
    return ((width + 7u) / 8u) * height;
}

static unsigned get16(const uint8_t *p)
{
    return p[0] | (unsigned)p[1] << 8;
}

static bool fits(const uint8_t *p, unsigned width)
{
    return width != 0 && p[3] != 0 && p[0] + width <= 240u && p[1] + p[3] <= 135u;
}

static unsigned clock_cache_base(unsigned format, unsigned theme, unsigned first)
{
    if (format >= BETA_THEME_OSD_FORMAT) {
        // first already includes clean/NUM BE strips and alternate metadata.
        if (first < LEGACY_CAPACITY) first = LEGACY_CAPACITY;
        return first + 3u * BETA_THEME_EVENT_CLEAN_STRIP_BYTES +
               ((format >= BETA_THEME_GENERIC_FORMAT ? (theme & BETA_THEME_PANEL) != 0 : theme == 3u) ? 2u * BETA_THEME_DMA_CLOCK_PANEL_BYTES : 0u);
    }
    if (format < BETA_THEME_DMA_FORMAT) return first;
    if (first < LEGACY_CAPACITY) first = LEGACY_CAPACITY;
    return first + ((format >= BETA_THEME_GENERIC_FORMAT ? (theme & BETA_THEME_PANEL) != 0 : theme == 3u) ? BETA_THEME_DMA_CLOCK_PANEL_BYTES *
        (format >= BETA_THEME_FRAME_FORMAT ? 2u : 1u) : 0u);
}

static unsigned track_table_offset(const uint8_t *header, unsigned split, unsigned first)
{
    const unsigned base = clock_cache_base(header[4], header[5], first);
    if (header[4] < BETA_THEME_OSD_FORMAT) return base;
    const uint32_t bytes = beta_clock_cache_bytes(header, split);
    return bytes != 0 && bytes <= UINT32_MAX - base ? base + bytes : 0u;
}

static bool movie_header_valid(const uint8_t *p)
{
    const unsigned frames = p[6];
    const uint32_t first = LEGACY_CAPACITY + frames * 8u;
    const uint32_t media_first = first + frames * BETA_THEME_MOVIE_REFS_BYTES;
    const bool media = beta_theme_movie_has_media(p);
    const uint32_t end = media_first + (media ?
        BETA_THEME_MOVIE_MEDIA_COUNT * BETA_THEME_MOVIE_REFS_BYTES : 0u);
    const bool profiles = beta_theme_movie_has_profiles(p);
    const uint32_t pool = get32(p + 12);
    const uint32_t profile_first = end + BETA_THEME_MOVIE_PROFILE_COUNT * 12u;
    const uint32_t profile_min = BETA_THEME_MOVIE_PROFILE_COUNT * (16u + BETA_THEME_MOVIE_REFS_BYTES);
    const uint32_t profile_max = BETA_THEME_MOVIE_PROFILE_COUNT *
        (8u * (BETA_THEME_MOVIE_PROFILE_MAX_FRAMES + 1u) +
         BETA_THEME_MOVIE_PROFILE_MAX_FRAMES * BETA_THEME_MOVIE_REFS_BYTES);
    const uint32_t minimum = profiles ? profile_first + profile_min : end;
    const uint32_t maximum = profiles ? profile_first + profile_max : end;
    const uint32_t bytes = get32(p + 16);
    return get32(p) == PACKAGE_MAGIC && frames != 0 && frames <= BETA_THEME_MOVIE_MAX_FRAMES &&
        (p[7] == 1 || p[7] == 3 || p[7] == 7) && get32(p + 8) == LEGACY_CAPACITY &&
        pool >= LEGACY_CAPACITY + ((minimum - LEGACY_CAPACITY + 511u) & ~511u) &&
        pool <= LEGACY_CAPACITY + ((maximum - LEGACY_CAPACITY + 511u) & ~511u) &&
        (pool - LEGACY_CAPACITY) % 512u == 0 &&
        bytes != 0 && bytes % 512u == 0 && bytes / 512u <= UINT16_MAX &&
        pool <= state.bytes && bytes <= state.bytes - pool &&
        state.bytes - pool - bytes == sizeof(ThemeDictionary) &&
        get32(p + 20) == (media ? media_first : 0u) &&
        get32(p + 24) == (media ? BETA_THEME_MOVIE_MEDIA_COUNT : 0u) &&
        get32(p + 28) == (profiles ? end : 0u);
}

static bool header_valid(const uint8_t *p)
{
    if (beta_theme_is_movie(p)) return movie_header_valid(p);
    const unsigned alternate = (unsigned)p[30] * p[31] * 2u;
    const unsigned poses = p[4] >= 3 ? BETA_THEME_EYE_FRAMES : 1u;
    state.footer_offset = BASE_BYTES + 11u * mask_bytes(p[8], p[9]) +
                          7u * mask_bytes(p[18], p[19]) + 43u * mask_bytes(p[24], p[25]) +
                          poses * alternate;
    const unsigned indicators = p[4] >= 2 ? BETA_THEME_INDICATORS_BYTES : 0;
    const unsigned end = state.footer_offset + indicators;
    if (get32(p) != PACKAGE_MAGIC || p[4] < 1 || p[4] > BETA_THEME_GENERIC_FORMAT ||
        (p[4] < BETA_THEME_GENERIC_FORMAT ? p[5] < 1 || p[5] > 3 : (p[5] & ~31u) != 0) ||
        p[11] == 0 || p[11] > p[8] || !fits(p + 6, 4u * (p[8] + p[10]) + p[11]) ||
        !fits(p + 16, p[18]) || !fits(p + 22, p[24]) ||
        (get32(p + 28) != 0 && (alternate > 8192u || !fits(p + 28, p[30])))) return false;
    if (p[4] < 3) return state.bytes == end;
    if (p[4] < BETA_THEME_GENERIC_FORMAT && ((p[5] == 3) != (alternate == 0))) return false;
    if (p[4] == 3) return state.bytes > end + EVENT_TABLE_BYTES;
    const unsigned alternate_indicators = p[4] >= BETA_THEME_OSD_FORMAT || (beta_theme_features(p) & BETA_THEME_PANEL) != 0 ? BETA_THEME_CLOCK_INDICATORS_BYTES : 0;
    const unsigned first = end + BETA_THEME_EVENT_CLEAN_STRIP_BYTES *
        (p[4] >= BETA_THEME_OSD_FORMAT ? 2u : 1u) + alternate_indicators;
    // The date split follows the prepared panels later in the stream. A split
    // of one is the smallest possible format-7 atlas; the final check uses
    // the actual captured metadata before accepting any event table.
    // Ceil-to-block sizes in format9 are not monotonic in the date split.
    // Before that metadata arrives, only use the true lower bound: two
    // metadata bytes plus at least one uint16 block ID for each of81 patches.
    const unsigned table = p[4] >= BETA_THEME_COMPACT_CLOCK_FORMAT && state.clock_split == 0 ?
        clock_cache_base(p[4], p[5], first) + 2u + 81u * 2u :
        track_table_offset(p, state.clock_split != 0 ? state.clock_split : 1u, first);
    return table != 0 && table <= state.bytes && TRACK_TABLE_BYTES < state.bytes - table;
}

static void collect_range(const uint8_t *buffer, unsigned count, unsigned first,
                          uint8_t *destination, unsigned length)
{
    const unsigned last = first + length;
    unsigned end = state.offset + count;
    if (end <= first) return;
    if (end > last) end = last;
    for (unsigned at = state.offset > first ? state.offset : first; at < end; ++at)
        destination[at - first] = buffer[at - state.offset];
}

static unsigned alternate_indicator_bytes(void)
{
    return state.format >= BETA_THEME_OSD_FORMAT || (beta_theme_features(state.header) & BETA_THEME_PANEL) != 0 ? BETA_THEME_CLOCK_INDICATORS_BYTES : 0;
}

static bool clock_metadata_valid(void)
{
    return state.format < BETA_THEME_OSD_FORMAT ||
        (state.clock_split != 0 && state.clock_split < state.header[24] && state.clock_reserved == 0);
}

/* Validate the bounded movie directory and references during the existing
   bounded sequential CRC pass. The old footer scratch is not live for movies;
   no69-record table or additional SRAM is allocated. */
static void collect_movie(const uint8_t *buffer, unsigned count)
{
    const uint32_t table_end = LEGACY_CAPACITY + state.header[6] * 8u;
    const unsigned frames = state.header[6] + (beta_theme_movie_has_media(state.header) ?
        BETA_THEME_MOVIE_MEDIA_COUNT : 0u);
    const uint32_t refs_end = table_end + frames * BETA_THEME_MOVIE_REFS_BYTES;
    const bool profiles = beta_theme_movie_has_profiles(state.header);
    const uint32_t profile_first = refs_end + BETA_THEME_MOVIE_PROFILE_COUNT * 12u;
    const uint32_t pool = get32(state.header + 12);
    const unsigned blocks = get32(state.header + 16) / 512u;
    if (state.offset >= pool) return;
    if (count > pool - state.offset) count = pool - state.offset;
    // Erase extent is no longer live once streaming starts. Reuse its word
    // for a CRC of the small immutable movie directory/references/padding.
    const uint32_t first = state.offset < LEGACY_CAPACITY ? LEGACY_CAPACITY : state.offset;
    const uint32_t end = state.offset + count;
    if (first < end)
        state.previous_bytes = beta_crc32_update(state.previous_bytes,
            buffer + first - state.offset, end - first);
    // All three12-byte entries fit the existing movie-only footer scratch.
    // Keep record/ref scratch beyond them; no track table is resident in SRAM.
    uint8_t *scratch = state.footer + BETA_THEME_MOVIE_PROFILE_COUNT * 12u;
    for (unsigned i = 0; i < count; ++i) {
        const uint32_t at = state.offset + i;
        const uint8_t value = buffer[i];
        if (state.clock_reserved != 0) continue;
        if ((at >= 32u && at < LEGACY_CAPACITY) || (!profiles && at >= refs_end && at < pool)) {
            if (value != 0) state.clock_reserved = 1;
        } else if (at >= LEGACY_CAPACITY && at < table_end) {
            const unsigned part = (at - LEGACY_CAPACITY) & 7u;
            scratch[part] = value;
            if (part == 7u) {
                const unsigned frame = (at - LEGACY_CAPACITY) / 8u;
                const uint32_t delay = get32(scratch + 4);
                if (get32(scratch) != table_end + frame * BETA_THEME_MOVIE_REFS_BYTES ||
                    delay < 20u || delay > 655350u)
                    state.clock_reserved = 1;
            }
        } else if (at >= table_end && at < refs_end) {
            if (((at - table_end) & 1u) == 0) scratch[10] = value;
            else if ((scratch[10] | (unsigned)value << 8) >= blocks) state.clock_reserved = 1;
        } else if (profiles && at >= refs_end && at < profile_first) {
            const unsigned pos = at - refs_end;
            state.footer[pos] = value;
            if (pos % 12u == 11u) {
                const unsigned slot = pos / 12u;
                const uint8_t *entry = state.footer + slot * 12u;
                uint32_t expected = 0;
                for (unsigned before = 0; before < slot; ++before) {
                    const unsigned n = state.footer[before * 12u + 4u];
                    expected += 8u * (n + 1u) + n * BETA_THEME_MOVIE_REFS_BYTES;
                }
                const unsigned n = entry[4];
                if (entry[0] != 0 || entry[1] != 0 || entry[2] != 240 || entry[3] != 135 ||
                    n == 0 || n > BETA_THEME_MOVIE_PROFILE_MAX_FRAMES || entry[5] != UINT8_MAX ||
                    get16(entry + 6) != BETA_THEME_MOVIE_PROFILE_DURATION || get32(entry + 8) != expected)
                    state.clock_reserved = 1;
                if (slot + 1u == BETA_THEME_MOVIE_PROFILE_COUNT) {
                    expected += 8u * (n + 1u) + n * BETA_THEME_MOVIE_REFS_BYTES;
                    const uint32_t last = profile_first + expected;
                    if (pool != LEGACY_CAPACITY + ((last - LEGACY_CAPACITY + 511u) & ~511u))
                        state.clock_reserved = 1;
                }
            }
        } else if (profiles && at >= profile_first) {
            bool payload = false;
            for (unsigned slot = 0; slot < BETA_THEME_MOVIE_PROFILE_COUNT; ++slot) {
                const uint8_t *entry = state.footer + slot * 12u;
                const unsigned n = entry[4], records = (n + 1u) * 8u;
                const uint32_t start = profile_first + get32(entry + 8);
                const uint32_t bytes = records + n * BETA_THEME_MOVIE_REFS_BYTES;
                if (at < start || at - start >= bytes) continue;
                payload = true;
                const unsigned pos = at - start;
                if (pos < records) {
                    const unsigned part = pos & 7u;
                    scratch[part] = value;
                    if (part == 7u) {
                        const unsigned record = pos / 8u, time = get16(scratch);
                        if (get16(scratch + 2) != 1u ||
                            get32(scratch + 4) != records + record * BETA_THEME_MOVIE_REFS_BYTES ||
                            (record == 0 ? time != 0 : time <= get16(scratch + 8)) ||
                            (record == n ? time != BETA_THEME_MOVIE_PROFILE_DURATION :
                                           time >= BETA_THEME_MOVIE_PROFILE_DURATION))
                            state.clock_reserved = 1;
                        scratch[8] = (uint8_t)time; scratch[9] = (uint8_t)(time >> 8);
                    }
                } else if (((pos - records) & 1u) == 0) scratch[10] = value;
                else if ((scratch[10] | (unsigned)value << 8) >= blocks) state.clock_reserved = 1;
                break;
            }
            if (!payload && value != 0) state.clock_reserved = 1;
        }
    }
}

static void collect_footer(const uint8_t *buffer, unsigned count)
{
    if (state.format < 2) return;
    if (state.format >= BETA_THEME_DICTIONARY_FORMAT && state.bytes >= sizeof(ThemeDictionary))
        collect_range(buffer, count, state.bytes - sizeof(ThemeDictionary),
                      (uint8_t *)&dictionary, sizeof(ThemeDictionary));
    if (beta_theme_is_movie(state.header)) {
        collect_movie(buffer, count);
        return;
    }
    const unsigned indicators = BETA_THEME_INDICATORS_BYTES;
    collect_range(buffer, count, state.footer_offset, state.footer, indicators);
    if (state.format == 3) {
        collect_range(buffer, count, state.footer_offset + indicators, state.footer + indicators,
                      EVENT_TABLE_BYTES);
    } else if (state.format >= 4) {
        const unsigned alternate = alternate_indicator_bytes();
        const unsigned strip_end = state.footer_offset + indicators + BETA_THEME_EVENT_CLEAN_STRIP_BYTES *
            (state.format >= BETA_THEME_OSD_FORMAT ? 2u : 1u);
        collect_range(buffer, count, strip_end, state.footer + indicators, alternate);
        const unsigned first = strip_end + alternate;
        if (state.format >= BETA_THEME_OSD_FORMAT) {
            // These two bytes use the old ThemeState tail padding, before any
            // geometry-dependent event table offset is considered.
            collect_range(buffer, count, clock_cache_base(state.format, state.theme, first),
                          (uint8_t *)&state + offsetof(ThemeState, clock_split), 2u);
            if (!clock_metadata_valid()) return;
        }
        collect_range(buffer, count, track_table_offset(state.header, state.clock_split, first),
                      state.footer + indicators + alternate, TRACK_TABLE_BYTES);
    }
}

static bool indicators_valid(unsigned bytes)
{
    for (unsigned i = 0; i < bytes; i += 6) {
        const uint8_t *rect = state.footer + i;
        if (rect[2] > 16 || rect[3] > 16 || !fits(rect, rect[2])) return false;
    }
    return true;
}

static bool dictionary_range_valid(void)
{
    return dictionary.magic == DICTIONARY_MAGIC && state.bytes >= sizeof(ThemeDictionary) &&
        dictionary.pool >= LEGACY_CAPACITY && dictionary.pool <= state.bytes - sizeof(ThemeDictionary) &&
        (dictionary.pool - LEGACY_CAPACITY) % BETA_THEME_DICTIONARY_BLOCK_BYTES == 0 &&
        dictionary.bytes != 0 && dictionary.bytes % BETA_THEME_DICTIONARY_BLOCK_BYTES == 0 &&
        dictionary.bytes / BETA_THEME_DICTIONARY_BLOCK_BYTES <= UINT16_MAX &&
        dictionary.bytes == state.bytes - sizeof(ThemeDictionary) - dictionary.pool &&
        (dictionary.zero == 0 || (dictionary.zero >= LEGACY_CAPACITY &&
         dictionary.zero <= dictionary.pool &&
         BETA_THEME_DMA_CLOCK_PANEL_BYTES <= dictionary.pool - dictionary.zero));
}

static bool dictionary_valid(unsigned table)
{
    if (state.format < BETA_THEME_DICTIONARY_FORMAT) return true;
    if (!dictionary_range_valid() || table > dictionary.pool ||
        TRACK_TABLE_BYTES > dictionary.pool - table) return false;
    if (dictionary.zero != 0) {
        const unsigned indicators = BETA_THEME_INDICATORS_BYTES + alternate_indicator_bytes();
        const unsigned first = state.footer_offset + indicators + 2u * BETA_THEME_EVENT_CLEAN_STRIP_BYTES;
        const unsigned cache = clock_cache_base(state.format, state.theme, first);
        const unsigned panels = 2u * BETA_THEME_DMA_CLOCK_PANEL_BYTES;
        if ((beta_theme_features(state.header) & BETA_THEME_PANEL) == 0 || cache < panels || dictionary.zero != cache - panels) return false;
    }
    return true;
}

static bool tracks_valid(void)
{
    if (!clock_metadata_valid()) return false;
    const unsigned indicators = BETA_THEME_INDICATORS_BYTES + alternate_indicator_bytes();
    const unsigned first = track_table_offset(state.header, state.clock_split,
        state.footer_offset + indicators + BETA_THEME_EVENT_CLEAN_STRIP_BYTES *
        (state.format >= BETA_THEME_OSD_FORMAT ? 2u : 1u));
    if (first == 0 || first > state.bytes || TRACK_TABLE_BYTES > state.bytes - first) return false;
    if (!dictionary_valid(first)) return false;
    const unsigned tracks_end = state.format >= BETA_THEME_DICTIONARY_FORMAT ? dictionary.pool : state.bytes;
    const unsigned tracks_bytes = tracks_end - first - TRACK_TABLE_BYTES;
    const uint8_t *track = state.footer + indicators;
    if (!indicators_valid(indicators) || get32(track + 8) != 0) return false;
    for (unsigned i = 0; i < BETA_THEME_EVENT_COUNT; ++i, track += BETA_THEME_EVENT_TRACK_BYTES) {
        const unsigned frames = track[4];
        const unsigned start = get32(track + 8);
        const bool raw = state.format >= BETA_THEME_GENERIC_FORMAT ||
                         (state.format >= BETA_THEME_DMA_FORMAT && i < 3u) ||
                         (state.format >= BETA_THEME_OSD_FORMAT && i >= 5u);
        unsigned frame_minimum = raw ? 2u * track[2] * track[3] : 38u + 2u * (track[3] + 1u);
        if (raw && state.format >= BETA_THEME_DICTIONARY_FORMAT)
            frame_minimum = 2u * ((frame_minimum + BETA_THEME_DICTIONARY_BLOCK_BYTES - 1u) /
                                  BETA_THEME_DICTIONARY_BLOCK_BYTES);
        const unsigned raw_bytes = (frames + 1u) * 8u + frames * frame_minimum;
        // Format 8's last raw track ends before pool-alignment padding. The
        // shared dictionary and terminal metadata are not frame payload.
        const unsigned end = i + 1u != BETA_THEME_EVENT_COUNT ? get32(track + 20) :
            state.format >= BETA_THEME_DICTIONARY_FORMAT ? start + raw_bytes : tracks_bytes;
        const unsigned duration = get16(track + 6);
        if (!fits(track, track[2]) || frames == 0 || frames > 120 ||
            (track[5] != UINT8_MAX && track[5] >= frames) || duration == 0 || duration > 5000 ||
            end > tracks_bytes || start >= end ||
            end - start < (frames + 1u) * 8u + frames * frame_minimum ||
            (raw && end - start != (frames + 1u) * 8u + frames * frame_minimum)) return false;
    }
    return true;
}

static bool footer_valid(void)
{
    if (beta_theme_is_movie(state.header))
        return state.clock_reserved == 0 && dictionary_range_valid() && dictionary.zero == 0 &&
            dictionary.pool == get32(state.header + 12) && dictionary.bytes == get32(state.header + 16);
    if (state.format < 2) return true;
    if (!clock_metadata_valid()) return false;
    if (state.format >= 4) return tracks_valid();
    if (!indicators_valid(BETA_THEME_INDICATORS_BYTES)) return false;
    if (state.format == 2) return true;
    const unsigned end = BETA_THEME_INDICATORS_BYTES + EVENT_TABLE_BYTES;
    const unsigned atlas_bytes = state.bytes - state.footer_offset - end;
    unsigned cursor = 0;
    for (unsigned i = BETA_THEME_INDICATORS_BYTES; i < end; i += BETA_THEME_EVENT_ENTRY_BYTES) {
        const uint8_t *sprite = state.footer + i;
        const unsigned length = get16(sprite + 6);
        if (!fits(sprite, sprite[2]) || get16(sprite + 4) != cursor ||
            length < 30u + 2u * (sprite[3] + 1u) || length > atlas_bytes - cursor) return false;
        cursor += length;
    }
    return cursor == atlas_bytes;
}

/* The final seal certifies that installation already checked the entire
   payload CRC and every programmed page. Cold startup rechecks the immutable
   rendering metadata, not megabytes of pixel data. Older commits retain the
   original complete CRC pass. Scalar fields and IDs remain little-endian. */
static uint32_t manifest_crc(void)
{
    const uint32_t prefix[5] = {COMMIT_MAGIC, ~COMMIT_MAGIC, state.token, state.bytes, state.crc};
    uint32_t crc = beta_crc32_update(UINT32_MAX, (const uint8_t *)prefix, sizeof(prefix));
    crc = beta_crc32_update(crc, state.header, sizeof(state.header));
    if (beta_theme_is_movie(state.header)) {
        crc = beta_crc32_update(crc, (const uint8_t *)&state.previous_bytes,
                                sizeof(state.previous_bytes));
    } else {
        const unsigned bytes = BETA_THEME_INDICATORS_BYTES + alternate_indicator_bytes() + TRACK_TABLE_BYTES;
        crc = beta_crc32_update(crc, state.footer, bytes);
        crc = beta_crc32_update(crc, &state.clock_split, 2u);
    }
    return ~beta_crc32_update(crc, (const uint8_t *)&dictionary, sizeof(dictionary));
}

static bool valid_size(uint32_t bytes)
{
    return bytes > BASE_BYTES && bytes <= CAPACITY;
}

static uint32_t payload_address(uint32_t offset)
{
    return offset < LEGACY_CAPACITY ? PAYLOAD + offset : EXPANSION_PAYLOAD + offset - LEGACY_CAPACITY;
}

static unsigned payload_transfer(uint32_t offset, unsigned count)
{
    if (offset < LEGACY_CAPACITY && count > LEGACY_CAPACITY - offset) return LEGACY_CAPACITY - offset;
    return count;
}

static unsigned expansion_sectors(uint32_t bytes)
{
    return bytes <= LEGACY_CAPACITY ? 0 :
           (bytes - LEGACY_CAPACITY + BETA_NOR_SECTOR_BYTES - 1u) / BETA_NOR_SECTOR_BYTES;
}

static void begin_expansion(uint32_t bytes)
{
    state.expansion_needed = (uint16_t)expansion_sectors(bytes);
    state.expansion_owned = state.expansion_erase = 0;
    state.phase = EXPANSION_OWNER;
}

static void prepare_owned_slot(void)
{
    const uint32_t bytes = get32(state.header);
    // An interrupted old write has no valid size. Its owned head may still
    // contain data, so clear that complete head on the next replacement.
    state.previous_bytes = state.ready ? state.bytes : LEGACY_CAPACITY;
    const uint32_t extent = bytes > state.previous_bytes ? bytes : state.previous_bytes;
    begin_expansion(extent);
}

static void drop_fast_window(void)
{
    state.fast_count = 0;
    state.fast_error = false;
}

static void finish(unsigned status, bool keep_session)
{
    const uint32_t mask = lock_interrupts();
    const bool host = state.tx != 0;
    if (!keep_session || state.cancelled || state.reset ||
        (status != STATUS_OK && status != STATUS_WINDOW_DISCARDED)) {
        state.tx = 0;
        state.expansion_reclaim = false;
    }
    drop_fast_window();
    state.phase = IDLE;
    state.cancelled = state.mutating = state.reading = false;
    state.waits = 0;
    restore_interrupts(mask);
    if (host) beta_theme_complete(status);
}

void beta_theme_init(void)
{
    kd_bytes_zero(&state, sizeof(state));
    kd_bytes_zero(&dictionary, sizeof(dictionary));
    state.phase = BOOT_OWNER;
}

bool beta_theme_ready(void) { return state.ready; }
uint32_t beta_theme_payload_size(void) { return state.ready ? state.bytes : 0; }
bool beta_theme_pending(void) { return state.phase != IDLE || state.reset; }

bool beta_theme_contiguous_address(uint32_t offset, unsigned count, uint32_t *address)
{
    if (!address || !state.ready || state.reset || state.phase != IDLE || state.tx != 0 ||
        state.format < BETA_THEME_FRAME_FORMAT || offset >= state.bytes || count == 0 ||
        count > state.bytes - offset || payload_transfer(offset, count) != count) return false;
    *address = payload_address(offset);
    return true;
}

bool beta_theme_dictionary(uint32_t *pool_address, uint32_t *pool_bytes, uint32_t *zero_address)
{
    if (!pool_address || !pool_bytes || !zero_address || !state.ready || state.reset ||
        state.phase != IDLE || state.tx != 0 || state.format < BETA_THEME_DICTIONARY_FORMAT ||
        state.format > BETA_THEME_GENERIC_FORMAT)
        return false;
    // Geometry was checked before READY. A cancelled preparation may have
    // staged the next package header, while the old committed dictionary is
    // still valid; runtime therefore needs only its immutable range metadata.
    if (!dictionary_range_valid() ||
        !beta_theme_contiguous_address(dictionary.pool, dictionary.bytes, pool_address)) return false;
    *pool_bytes = dictionary.bytes;
    *zero_address = 0;
    return dictionary.zero == 0 || beta_theme_contiguous_address(dictionary.zero,
        BETA_THEME_DMA_CLOCK_PANEL_BYTES, zero_address);
}

__attribute__((noinline)) static BetaNorResult read_theme_payload(
    uint32_t offset, uint8_t *out, unsigned count, bool burst)
{
    if (offset >= state.bytes || count > state.bytes - offset) return BETA_NOR_RANGE;
    BetaNorResult (*const read)(uint32_t, uint8_t *, unsigned) =
        burst ? beta_external_read_theme_burst : beta_external_read_chunk;
    const unsigned first = payload_transfer(offset, count);
    const BetaNorResult result = read(payload_address(offset), out, first);
    if (result != BETA_NOR_OK || first == count) return result;
    return read(EXPANSION_PAYLOAD, out + first, count - first);
}

BetaNorResult beta_theme_read(uint32_t offset, uint8_t *out, unsigned count)
{
    if (!state.ready) return BETA_NOR_UNSUPPORTED;
    if (!out || count == 0 || count > BETA_NOR_TRANSFER_BYTES) return BETA_NOR_RANGE;
    return read_theme_payload(offset, out, count, false);
}

BetaNorResult beta_theme_read_restore_row(uint32_t offset)
{
    const unsigned bytes = 240u * 2u;
    _Static_assert(BETA_THEME_FAST_WINDOW_BYTES >= 240u * 2u,
                   "The GMS theme buffer must hold one LCD row");
    /* The theme transfer may reuse fast_buffer when its session is open. */
    if (!state.ready || state.phase != IDLE || state.reset || state.tx != 0) return BETA_NOR_BUSY;
    return read_theme_payload(offset, fast_buffer, bytes, true);
}

void beta_theme_end_session(void)
{
    const uint32_t mask = lock_interrupts();
    if (state.tx != 0) {
        if (state.phase == IDLE) {
            state.tx = 0;
            state.expansion_reclaim = false;
            drop_fast_window();
        }
        else state.cancelled = true;
    }
    restore_interrupts(mask);
}

void beta_theme_request_reset(void) { state.reset = true; }

void beta_theme_fast_push(uint32_t tx, uint32_t offset, const uint8_t *data, unsigned length)
{
    // EP0 only stages one bounded fragment. The normal command below checks
    // the complete window before any NOR operation can consume these bytes.
    if (tx == 0 || tx != state.tx || state.phase != IDLE || state.reset || state.ready ||
        state.fast_error) return;
    if (offset < state.offset) return; // A late copy of an already committed fragment.
    if (!data || length == 0 || length > BETA_THEME_FAST_PACKET_BYTES ||
        offset > state.bytes || length > state.bytes - offset) {
        state.fast_error = true;
        return;
    }
    const uint32_t staged = offset - state.offset;
    if (staged < state.fast_count && length <= state.fast_count - staged) {
        // An explicit BUSY can leave part or all of the window staged.
        for (unsigned i = 0; i < length; ++i) {
            if (fast_buffer[staged + i] != data[i]) {
                state.fast_error = true;
                break;
            }
        }
        return;
    }
    if (staged != state.fast_count || length > BETA_THEME_FAST_WINDOW_BYTES - state.fast_count) {
        state.fast_error = true;
        return;
    }
    for (unsigned i = 0; i < length; ++i) fast_buffer[state.fast_count + i] = data[i];
    state.fast_count += (uint16_t)length;
}

unsigned beta_theme_request(uint32_t tx, const uint8_t *body, unsigned size,
                            uint8_t *out, unsigned *length)
{
    if (!body || !length || size < 4 || body[0] != 1 || body[3] != 0) return STATUS_FORMAT;
    *length = 0;
    const unsigned action = body[1];
    if (action == 0) {
        if (size != 4 || tx != 0 || body[2] > 5 || !out) return STATUS_FORMAT;
        out[0] = STATUS_OK;
        out[1] = 1;
        out[2] = state.ready;
        out[3] = beta_theme_pending();
        put32(out + 4, state.ready ? state.crc : 0);
        put32(out + 8, state.ready ? state.bytes : 0);
        *length = 12;
        if (body[2] != 0) {
            out[12] = (uint8_t)beta_theme_display_status();
            out[13] = out[14] = out[15] = 0;
            *length = 16;
        }
        if (body[2] >= 2) {
            put32(out + 16, CAPACITY);
            *length = 20;
        }
        if (body[2] >= 3) {
            // Read-only format negotiation. Keep earlier info layouts stable;
            // no firmware version string or repurposed capability bit.
            out[20] = BETA_THEME_GENERIC_FORMAT;
            out[21] = 1; // Restored format10 prepared RGB565LE dictionary contract.
            out[22] = body[2] == 5 ? 3u : body[2] == 4 ? 1u : 0u;
            out[23] = 0;
            *length = 24;
        }
        return STATUS_OK;
    }
    if (body[2] > (action == 1 ? 1u : 0u)) return STATUS_FORMAT;
    if (action > 6) return STATUS_UNSUPPORTED;
    if (beta_theme_pending()) return STATUS_BUSY;
    if (action == 1) {
        if (size != 12 || tx == 0) return STATUS_FORMAT;
        if (state.tx != 0) return STATUS_BUSY;
        const uint32_t bytes = get32(body + 4);
        if (body[2] != 0 && bytes <= LEGACY_CAPACITY) return STATUS_FORMAT;
        if (!beta_external_theme_range_allowed() || (!state.owned && !state.claimable) ||
            state.token >= TOKEN_COUNT - 1u) return STATUS_UNSUPPORTED;
        if (!valid_size(bytes)) return STATUS_RANGE;
        state.tx = tx;
        state.expansion_reclaim = body[2] != 0;
        state.offset = 0;
        state.clock_split = state.clock_reserved = 0;
        state.running_crc = UINT32_MAX;
        drop_fast_window();
        // Keep the current theme's metadata readable until its invalidation is verified.
        for (unsigned i = 0; i < 8; ++i) state.header[i] = body[4 + i];
        if (state.owned) prepare_owned_slot();
        else {
            state.cursor = TOKEN_FIRST;
            state.phase = CLAIM_SCAN;
        }
        return STATUS_PENDING;
    }
    if (tx == 0 || tx != state.tx) return STATUS_STALE;
    if (action == 2) {
        if (size < 9 || size > 32) return STATUS_FORMAT;
        const unsigned count = size - 8u;
        if (state.fast_count != 0 || state.fast_error || get32(body + 4) != state.offset ||
            count > state.bytes - state.offset) return STATUS_RANGE;
        for (unsigned i = 0; i < count; ++i) state.buffer[i] = body[8 + i];
        state.count = (uint8_t)count;
        state.part = 0;
        state.phase = DATA;
        return STATUS_PENDING;
    }
    if (action == 5) {
        if (size != 16) return STATUS_FORMAT;
        const uint32_t count = get32(body + 8);
        if (get32(body + 4) != state.offset || count == 0 ||
            count > BETA_THEME_FAST_WINDOW_BYTES || count > state.bytes - state.offset)
            return STATUS_RANGE;
        if (state.fast_error || count != state.fast_count) {
            // Only the uncommitted SRAM window is discarded. A correlated
            // receipt lets the host resend it without erasing or rewriting NOR.
            drop_fast_window();
            return STATUS_WINDOW_DISCARDED;
        }
        state.fast_expected_crc = get32(body + 12);
        state.fast_crc = UINT32_MAX;
        state.part = 0;
        state.phase = FAST_CHECK;
        return STATUS_PENDING;
    }
    if (action == 6) {
        if (size != 20) return STATUS_FORMAT;
        const uint32_t encoded = get32(body + 8), decoded = get32(body + 12);
        if (get32(body + 4) != state.offset || encoded == 0 || decoded == 0 || encoded > decoded ||
            decoded > BETA_THEME_FAST_WINDOW_BYTES || decoded > state.bytes - state.offset)
            return STATUS_RANGE;
        if (state.fast_error || encoded != state.fast_count) {
            drop_fast_window();
            return STATUS_WINDOW_DISCARDED;
        }
        state.decoded_count = (uint16_t)decoded;
        state.fast_expected_crc = get32(body + 16);
        state.fast_crc = UINT32_MAX;
        state.packed_stream_crc = state.running_crc;
        state.part = state.packed_input = state.packed_run = 0;
        state.phase = PACKED_CHECK;
        return STATUS_PENDING;
    }
    if (size != 4) return STATUS_FORMAT;
    if (action == 4) {
        state.tx = 0;
        state.expansion_reclaim = false;
        drop_fast_window();
        return STATUS_OK;
    }
    if (state.fast_count != 0 || state.fast_error || state.offset != state.bytes) return STATUS_RANGE;
    if (~state.running_crc != state.crc) return STATUS_CRC;
    if (!footer_valid()) return STATUS_FORMAT;
    state.phase = COMMIT;
    return STATUS_PENDING;
}

static bool read_step_into(uint32_t address, uint8_t *buffer, unsigned count)
{
    const BetaNorResult result = count > BETA_NOR_TRANSFER_BYTES ?
                                 beta_external_read_theme_burst(address, buffer, count) :
                                 beta_external_read_chunk(address, buffer, count);
    state.reading = result == BETA_NOR_BUSY;
    if (state.reading && ++state.waits < MAX_READ_WAITS) {
        beta_nor_task_recover_idle();
        return false;
    }
    state.waits = 0;
    if (result != BETA_NOR_OK || state.cancelled) {
        finish(result == BETA_NOR_OK ? STATUS_STALE : STATUS_IO, false);
        return false;
    }
    return true;
}

static bool read_step(uint32_t address, unsigned count)
{
    return read_step_into(address, state.buffer, count);
}

static bool begin_mutation(void)
{
    const uint32_t mask = lock_interrupts();
    if (state.reset && state.tx != 0) state.cancelled = true;
    const bool allowed = state.mutating || !state.cancelled;
    if (allowed) state.mutating = true;
    restore_interrupts(mask);
    if (!allowed) finish(STATUS_STALE, false);
    return allowed;
}

static bool mutation_step(BetaNorResult result)
{
    if (result == BETA_NOR_BUSY) return false;
    state.mutating = false;
    if (result == BETA_NOR_OK) return true;
    const bool uncertain_token = state.phase == INVALIDATE || state.phase == RESET;
    if (uncertain_token) {
        state.ready = false;
        state.owned = state.claimable = false;
        state.reset = false;
        beta_theme_changed();
    }
    finish(STATUS_IO, false);
    if (uncertain_token) state.phase = BOOT_OWNER;
    return false;
}

static void verify_boot(void)
{
    const unsigned remaining = state.bytes - state.offset;
    const unsigned count = payload_transfer(state.offset, remaining < BETA_NOR_THEME_INSTALL_BURST_BYTES ?
                                                         remaining : BETA_NOR_THEME_INSTALL_BURST_BYTES);
    if (!read_step_into(payload_address(state.offset), fast_buffer, count)) return;
    if (state.offset == 0) {
        state.clock_split = state.clock_reserved = 0;
        kd_bytes_zero(&dictionary, sizeof(dictionary));
        for (unsigned i = 0; i < BETA_THEME_HEADER_BYTES; ++i) state.header[i] = fast_buffer[i];
        if (!header_valid(state.header)) {
            finish(STATUS_FORMAT, false);
            return;
        }
        state.format = state.header[4];
        state.theme = state.header[5];
    }
    collect_footer(fast_buffer, count);
    state.running_crc = beta_crc32_update(state.running_crc, fast_buffer, count);
    state.offset += count;
    if (state.offset == state.bytes) {
        state.ready = ~state.running_crc == state.crc && footer_valid();
        finish(STATUS_OK, false);
        if (state.ready) beta_theme_changed();
    }
}

static void full_boot_verify(void)
{
    state.fast_error = false;
    state.offset = state.part = 0;
    state.previous_bytes = state.running_crc = UINT32_MAX;
    state.phase = BOOT_VERIFY;
}

/* At most six disjoint metadata spans, or the movie's bounded directory.
   Every span uses the same logical-to-physical split as normal installation. */
static bool boot_metadata_span(uint32_t *first, unsigned *bytes)
{
    if (state.part == 0) {
        *first = 0;
        *bytes = BETA_THEME_HEADER_BYTES;
        return true;
    }
    if (beta_theme_is_movie(state.header)) {
        if (state.part == 1) {
            *first = LEGACY_CAPACITY;
            *bytes = get32(state.header + 12) - LEGACY_CAPACITY;
        } else if (state.part == 2) {
            *first = state.bytes - sizeof(dictionary);
            *bytes = sizeof(dictionary);
        } else return false;
        return true;
    }
    const unsigned alternate = alternate_indicator_bytes();
    const unsigned strip_end = state.footer_offset + BETA_THEME_INDICATORS_BYTES +
        2u * BETA_THEME_EVENT_CLEAN_STRIP_BYTES;
    switch (state.part) {
    case 1: *first = state.footer_offset; *bytes = BETA_THEME_INDICATORS_BYTES; break;
    case 2: *first = strip_end; *bytes = alternate; break;
    case 3:
        *first = clock_cache_base(state.format, state.theme, strip_end + alternate);
        *bytes = 2;
        break;
    case 4:
        *first = track_table_offset(state.header, state.clock_split, strip_end + alternate);
        *bytes = TRACK_TABLE_BYTES;
        break;
    case 5: *first = state.bytes - sizeof(dictionary); *bytes = sizeof(dictionary); break;
    default: return false;
    }
    return true;
}

static void verify_boot_metadata(void)
{
    uint32_t first;
    unsigned bytes;
    if (!boot_metadata_span(&first, &bytes)) {
        if (!footer_valid() || manifest_crc() != state.fast_expected_crc) {
            full_boot_verify();
            return;
        }
        state.ready = true;
        finish(STATUS_OK, false);
        beta_theme_changed();
        return;
    }
    if (first >= state.bytes || bytes == 0 || bytes > state.bytes - first ||
        (state.part == 4 && !clock_metadata_valid())) {
        full_boot_verify();
        return;
    }
    if (state.offset == 0) state.offset = first;
    const unsigned remaining = first + bytes - state.offset;
    const unsigned count = payload_transfer(state.offset,
        remaining < BETA_NOR_THEME_INSTALL_BURST_BYTES ? remaining : BETA_NOR_THEME_INSTALL_BURST_BYTES);
    if (!read_step_into(payload_address(state.offset), fast_buffer, count)) return;
    if (state.part == 0) {
        state.clock_split = state.clock_reserved = 0;
        kd_bytes_zero(&dictionary, sizeof(dictionary));
        for (unsigned i = 0; i < BETA_THEME_HEADER_BYTES; ++i) state.header[i] = fast_buffer[i];
        // The new seal is opt-in for wire-format packages. Older formats and
        // any incomplete seal keep their original full-payload verification.
        if (state.header[4] != BETA_THEME_WIRE_FORMAT || !header_valid(state.header)) {
            full_boot_verify();
            return;
        }
        state.format = state.header[4];
        state.theme = state.header[5];
    }
    collect_footer(fast_buffer, count);
    state.offset += count;
    if (state.offset == first + bytes) {
        ++state.part;
        state.offset = 0;
    }
}

static void verify_fast_data(void)
{
    // A complete staged window is at most 768 bytes and immutable here.
    // Validate it in this existing visit; no NOR command or IRQ mask is used.
    const unsigned count = state.fast_count - state.part;
    const uint8_t *data = fast_buffer + state.part;
    state.fast_crc = beta_crc32_update(state.fast_crc, data, count);
    state.running_crc = beta_crc32_update(state.running_crc, data, count);
    state.part += (uint16_t)count;
    if (~state.fast_crc != state.fast_expected_crc) {
        finish(STATUS_CRC, false);
        return;
    }
    state.part = 0;
    state.phase = FAST_DATA;
}

static void decode_packed_data(void)
{
    const unsigned first = state.part;
    const unsigned limit = state.decoded_count;
    unsigned history_reads = 0;
    while (state.part < limit) {
        if (state.packed_run == 0) {
            if (state.packed_input == state.fast_count) goto discard;
            const unsigned token = fast_buffer[state.packed_input++];
            const bool match = token >= 128u;
            state.packed_run = (uint8_t)((token & 127u) + (match ? 3u : 1u));
            if (state.packed_run > state.decoded_count - state.part) goto discard;
            const unsigned left = state.fast_count - state.packed_input;
            if (left < (match ? 2u : state.packed_run)) goto discard;
            state.packed_distance = 0;
            if (match) {
                state.packed_distance = (uint16_t)get16(fast_buffer + state.packed_input);
                state.packed_input += 2;
                if (state.packed_distance == 0 || state.packed_distance > state.offset + state.part)
                    goto discard;
            }
        }

        const unsigned budget = limit - state.part;
        unsigned count = state.packed_run < budget ? state.packed_run : budget;
        uint8_t *const out = decoded_buffer + state.part;
        const unsigned distance = state.packed_distance;
        if (distance == 0) {
            for (unsigned i = 0; i < count; ++i) out[i] = fast_buffer[state.packed_input + i];
            state.packed_input += (uint16_t)count;
        } else if (distance <= state.part) {
            // A match can grow from bytes produced by this same token.
            const uint8_t *const previous = out - distance;
            for (unsigned i = 0; i < count; ++i) out[i] = previous[i];
        } else {
            if (history_reads == PACKED_HISTORY_READS) break;
            // The source is below the durable offset, and can cross into this
            // window or across the two disjoint physical NOR partitions.
            const unsigned available = distance - state.part;
            const uint32_t source = state.offset - available;
            if (count > available) count = available;
            // A history token can be 130 bytes; keep it whole within the
            // bounded one-window / six-read budget instead of splitting off 2.
            count = payload_transfer(source, count);
            if (!read_step_into(payload_address(source), out, count)) {
                if (state.phase != PACKED_CHECK) return;
                break;
            }
            ++history_reads;
        }
        state.part += (uint16_t)count;
        state.packed_run -= (uint8_t)count;
    }
    const unsigned count = state.part - first;
    if (count != 0) {
        const uint8_t *const bytes = decoded_buffer + first;
        state.fast_crc = beta_crc32_update(state.fast_crc, bytes, count);
        state.packed_stream_crc = beta_crc32_update(state.packed_stream_crc, bytes, count);
    }
    if (state.part != state.decoded_count) return;
    if (state.packed_input != state.fast_count || ~state.fast_crc != state.fast_expected_crc) goto discard;
    state.running_crc = state.packed_stream_crc;
    state.part = 0;
    state.phase = PACKED_DATA;
    return;

discard:
    finish(STATUS_WINDOW_DISCARDED, true);
}

static void write_data(void)
{
    const bool packed = state.phase == PACKED_DATA;
    const bool fast = packed || state.phase == FAST_DATA;
    const unsigned length = packed ? state.decoded_count : fast ? state.fast_count : state.count;
    const uint8_t *buffer = packed ? decoded_buffer : fast ? fast_buffer : state.buffer;
    // At most one completed page readback and one new page issue per visit;
    // up to four already-verified FF spans may be consumed without SPI writes.
    // A newly issued program always returns BUSY until a later WIP check.
    for (unsigned visit = 0; visit < 4; ++visit) {
        const uint32_t offset = state.offset + state.part;
        const uint32_t address = payload_address(offset);
        unsigned count = payload_transfer(offset, length - state.part);
        const unsigned page = BETA_NOR_PAGE_BYTES - (address & (BETA_NOR_PAGE_BYTES - 1u));
        if (count > page) count = page;
        const uint8_t *data = buffer + state.part;
        bool blank = !state.mutating;
        for (unsigned i = 0; blank && i < count; ++i) blank = data[i] == UINT8_MAX;
        // Preparation already verified this whole exclusively-owned range FF.
        // Do not spend a page-program pulse or another read on identical FF.
        if (!blank) {
            if (!begin_mutation()) return;
            const BetaNorResult result = fast ? beta_nor_task_program_theme_page(address, data, count) :
                                               beta_nor_task_program_theme_data(address, data, count);
            if (!mutation_step(result)) return;
        }
        state.part += (uint16_t)count;
        if (state.cancelled) {
            finish(STATUS_STALE, false);
            return;
        }
        if (state.part == length || !fast) break;
    }
    if (state.part != length) return;
    collect_range(buffer, length, 0, state.header, BETA_THEME_HEADER_BYTES);
    const unsigned next = state.offset + length;
    if (state.offset < BETA_THEME_HEADER_BYTES && next >= BETA_THEME_HEADER_BYTES) {
        if (!header_valid(state.header)) {
            finish(STATUS_FORMAT, false);
            return;
        }
        state.format = state.header[4];
        state.theme = state.header[5];
    }
    collect_footer(buffer, length);
    if (!fast) state.running_crc = beta_crc32_update(state.running_crc, buffer, length);
    state.offset = next;
    finish(STATUS_OK, true);
}

static void begin_expansion_sector_scan(void)
{
    state.cursor = EXPANSION_PAYLOAD + (unsigned)state.expansion_owned * BETA_NOR_SECTOR_BYTES;
    state.phase = EXPANSION_DATA_SCAN;
}

static void expansion_occupied(bool owner)
{
    const unsigned active_sectors = state.ready ? expansion_sectors(state.bytes) : 0;
    // A legacy theme has no expansion dependency. Preserve all sectors and
    // ownership marks of an active expanded theme until its token changes.
    if (state.tx == 0 || !state.expansion_reclaim ||
        (owner ? active_sectors != 0 : state.expansion_owned < active_sectors)) {
        finish(STATUS_EXPANSION_OCCUPIED, false);
        return;
    }
    state.phase = owner ? EXPANSION_SEAL_ERASE : EXPANSION_DATA_ERASE;
}

static bool expansion_blank_step(uint32_t end, bool owner)
{
    const unsigned remaining = end - state.cursor;
    const unsigned count = remaining < BETA_NOR_THEME_INSTALL_BURST_BYTES ? remaining : BETA_NOR_THEME_INSTALL_BURST_BYTES;
    if (!read_step_into(state.cursor, fast_buffer, count)) return false;
    for (unsigned i = 0; i < count; ++i) {
        if (fast_buffer[i] != UINT8_MAX) {
            expansion_occupied(owner);
            return false;
        }
    }
    state.cursor += count;
    return state.cursor == end;
}

static void scan_expansion_marks(void)
{
    const unsigned remaining = EXPANSION_SECTORS - state.cursor;
    const unsigned count = remaining < BETA_NOR_THEME_BURST_BYTES ? remaining : BETA_NOR_THEME_BURST_BYTES;
    if (!read_step_into(EXPANSION_MARK_FIRST + state.cursor, fast_buffer, count)) return;
    for (unsigned i = 0; i < count; ++i) {
        if (fast_buffer[i] == UINT8_MAX) continue;
        // An interrupted program can leave a partially cleared ownership
        // byte. It still certifies the sector was checked blank first.
        if (state.expansion_owned != state.cursor + i) {
            expansion_occupied(true);
            return;
        }
        ++state.expansion_owned;
    }
    state.cursor += count;
    if (state.cursor != EXPANSION_SECTORS) return;
    if (state.ready && state.expansion_owned < expansion_sectors(state.bytes)) {
        finish(STATUS_EXPANSION_OCCUPIED, false);
        return;
    }
    if (state.expansion_owned >= state.expansion_needed) {
        state.expansion_erase = state.expansion_owned;
        state.phase = state.tx == 0 ? (state.fast_error ? BOOT_METADATA : BOOT_VERIFY) : INVALIDATE;
    } else if (state.tx == 0) {
        finish(STATUS_EXPANSION_OCCUPIED, false);
    } else {
        state.expansion_erase = state.expansion_owned;
        begin_expansion_sector_scan();
    }
}

static unsigned last_head_sector(void)
{
    const uint32_t extent = state.bytes > state.previous_bytes ? state.bytes : state.previous_bytes;
    return extent >= LEGACY_CAPACITY ? BETA_THEME_SLOT_END - BETA_NOR_SECTOR_BYTES :
           (PAYLOAD + extent - 1u) & ~(BETA_NOR_SECTOR_BYTES - 1u);
}

static void erase_payload(void)
{
    const bool expansion = state.cursor < BETA_THEME_SLOT_START;
    const unsigned end = EXPANSION_PAYLOAD + (unsigned)state.expansion_erase * BETA_NOR_SECTOR_BYTES;
    unsigned bytes = BETA_NOR_SECTOR_BYTES;
    uint32_t address = state.cursor;
    if (expansion) {
        if ((address & (BETA_NOR_BLOCK_BYTES - 1u)) == 0 && end - address >= BETA_NOR_BLOCK_BYTES)
            bytes = BETA_NOR_BLOCK_BYTES;
    } else if (((address + BETA_NOR_SECTOR_BYTES) & (BETA_NOR_BLOCK_BYTES - 1u)) == 0 &&
               address + BETA_NOR_SECTOR_BYTES - BETA_THEME_SLOT_START >= BETA_NOR_BLOCK_BYTES) {
        bytes = BETA_NOR_BLOCK_BYTES;
        address += BETA_NOR_SECTOR_BYTES - bytes;
    }
    if (!begin_mutation() || !mutation_step(beta_nor_task_erase_theme_owned(address, bytes))) return;
    if (expansion) {
        state.cursor += bytes;
        if (state.cursor == end) state.cursor = last_head_sector();
        return;
    }
    // The revoked token stays outside every payload erase range.
    if (address == BETA_THEME_SLOT_START) {
        state.previous_bytes = UINT32_MAX;
        finish(STATUS_OK, true);
    }
    else state.cursor = address - BETA_NOR_SECTOR_BYTES;
}

void beta_theme_step(void)
{
    if (state.phase == IDLE) {
        if (!state.reset) return;
        state.tx = 0;
        state.expansion_reclaim = false;
        if (!state.ready) { state.reset = false; return; }
        state.phase = RESET;
    }
    if (state.reset && state.tx != 0) state.cancelled = true;
    if (state.cancelled && !state.mutating && !state.reading) {
        finish(STATUS_STALE, false);
        return;
    }
    switch (state.phase) {
    case BOOT_OWNER: {
        if (!beta_external_theme_range_allowed()) { finish(STATUS_UNSUPPORTED, false); return; }
        if (!read_step(BETA_THEME_OWNER_SECTOR, 8)) return;
        const uint32_t first = get32(state.buffer), second = get32(state.buffer + 4);
        state.owned = first == OWNER_MAGIC && second == ~OWNER_MAGIC;
        state.claimable = (first & OWNER_MAGIC) == OWNER_MAGIC &&
                          (second & ~OWNER_MAGIC) == ~OWNER_MAGIC;
        state.token = 0;
        state.token_high = TOKEN_COUNT;
        if (state.owned) state.phase = BOOT_TOKENS;
        else finish(STATUS_OK, false);
        return;
    }
    case BOOT_TOKENS: {
        const unsigned index = (state.token + state.token_high) / 2u;
        if (!read_step(TOKEN_FIRST + index, 1)) return;
        if (state.buffer[0] == UINT8_MAX) state.token_high = (uint16_t)index;
        else state.token = (uint16_t)(index + 1u);
        if (state.token != state.token_high) return;
        if (state.token == 0) finish(STATUS_OK, false);
        else state.phase = BOOT_COMMIT;
        return;
    }
    case BOOT_COMMIT:
        if (!read_step(BETA_THEME_SLOT_START, sizeof(ThemeCommit))) return;
        state.bytes = get32(state.buffer + 12);
        state.crc = get32(state.buffer + 16);
        if (get32(state.buffer) != COMMIT_MAGIC || get32(state.buffer + 4) != ~COMMIT_MAGIC ||
            get32(state.buffer + 8) != state.token || !valid_size(state.bytes)) {
            finish(STATUS_OK, false);
            return;
        }
        state.offset = 0;
        state.part = 0;
        state.previous_bytes = state.running_crc = UINT32_MAX;
        state.fast_expected_crc = get32(state.buffer + 20);
        state.fast_error = get32(state.buffer + 28) == 0 &&
            get32(state.buffer + 24) == ~state.fast_expected_crc;
        if (state.bytes > LEGACY_CAPACITY) begin_expansion(state.bytes);
        else state.phase = state.fast_error ? BOOT_METADATA : BOOT_VERIFY;
        return;
    case BOOT_VERIFY:
        verify_boot();
        return;
    case BOOT_METADATA:
        verify_boot_metadata();
        return;
    case CLAIM_SCAN: {
        const unsigned remaining = BETA_THEME_SLOT_END - state.cursor;
        const unsigned count = remaining < BETA_NOR_THEME_INSTALL_BURST_BYTES ? remaining : BETA_NOR_THEME_INSTALL_BURST_BYTES;
        if (!read_step_into(state.cursor, fast_buffer, count)) return;
        for (unsigned i = 0; i < count; ++i) {
            if (fast_buffer[i] != UINT8_MAX) {
                state.claimable = false;
                finish(STATUS_UNSUPPORTED, false);
                return;
            }
        }
        state.cursor += count;
        if (state.cursor == BETA_THEME_SLOT_END) state.phase = CLAIM_WRITE;
        return;
    }
    case CLAIM_WRITE: {
        const uint32_t seal[2] = {OWNER_MAGIC, ~OWNER_MAGIC};
        if (!begin_mutation() || !mutation_step(beta_nor_task_program(BETA_THEME_OWNER_SECTOR,
                                            (const uint8_t *)seal, sizeof(seal)))) return;
        state.owned = true;
        prepare_owned_slot();
        return;
    }
    case EXPANSION_OWNER: {
        if (!read_step(EXPANSION_OWNER_SECTOR, 8)) return;
        const uint32_t first = get32(state.buffer), second = get32(state.buffer + 4);
        if (first == EXPANSION_MAGIC && second == ~EXPANSION_MAGIC) {
            state.cursor = 0;
            state.phase = EXPANSION_MARK_SCAN;
        } else if (state.tx != 0 && state.expansion_needed == 0 &&
                   first != EXPANSION_MAGIC && second != ~EXPANSION_MAGIC) {
            // A short theme needs no new expansion ownership. An unrelated
            // unowned region is outside this operation; a valid old ledger
            // still took the mark-scan branch above and is fully cleared.
            state.phase = INVALIDATE;
        } else if (state.tx != 0 && ((first == UINT32_MAX && second == UINT32_MAX) ||
                   ((first == EXPANSION_MAGIC || second == ~EXPANSION_MAGIC) &&
                    (first & EXPANSION_MAGIC) == EXPANSION_MAGIC &&
                    (second & ~EXPANSION_MAGIC) == ~EXPANSION_MAGIC))) {
            state.cursor = EXPANSION_MARK_FIRST;
            state.phase = EXPANSION_SEAL_SCAN;
        } else {
            expansion_occupied(true);
        }
        return;
    }
    case EXPANSION_SEAL_SCAN:
        if (expansion_blank_step(EXPANSION_PAYLOAD, true))
            state.phase = state.expansion_needed == 0 ? INVALIDATE : EXPANSION_SEAL_WRITE;
        return;
    case EXPANSION_SEAL_ERASE:
        if (!begin_mutation() || !mutation_step(beta_nor_task_erase_theme(EXPANSION_OWNER_SECTOR))) return;
        state.expansion_owned = state.expansion_erase = 0;
        state.phase = state.expansion_needed == 0 ? INVALIDATE : EXPANSION_SEAL_WRITE;
        return;
    case EXPANSION_SEAL_WRITE: {
        const uint32_t seal[2] = {EXPANSION_MAGIC, ~EXPANSION_MAGIC};
        if (!begin_mutation() || !mutation_step(beta_nor_task_program_theme_data(EXPANSION_OWNER_SECTOR,
                                             (const uint8_t *)seal, sizeof(seal)))) return;
        // The whole ledger was verified erased before its seal was written.
        if (state.expansion_needed == 0) state.phase = INVALIDATE;
        else begin_expansion_sector_scan();
        return;
    }
    case EXPANSION_MARK_SCAN:
        scan_expansion_marks();
        return;
    case EXPANSION_DATA_SCAN:
        if (expansion_blank_step(EXPANSION_PAYLOAD + (state.expansion_owned + 1u) * BETA_NOR_SECTOR_BYTES,
                                 false))
            state.phase = EXPANSION_MARK;
        return;
    case EXPANSION_DATA_ERASE: {
        const uint32_t address = EXPANSION_PAYLOAD + (unsigned)state.expansion_owned * BETA_NOR_SECTOR_BYTES;
        if (!begin_mutation() || !mutation_step(beta_nor_task_erase_theme(address))) return;
        state.phase = EXPANSION_MARK;
        return;
    }
    case EXPANSION_MARK: {
        const uint8_t zero = 0;
        if (!begin_mutation() || !mutation_step(beta_nor_task_program_theme_data(EXPANSION_MARK_FIRST +
                                                    state.expansion_owned, &zero, 1))) return;
        ++state.expansion_owned;
        // New sectors need no erase. Verified, possibly dirty sectors from a
        // previous install are the only expansion sectors erased below.
        if (state.expansion_owned == state.expansion_needed) state.phase = INVALIDATE;
        else begin_expansion_sector_scan();
        return;
    }
    case INVALIDATE:
    case RESET: {
        const bool resetting = state.phase == RESET;
        const uint8_t zero = 0;
        // This token is outside the erasable slot. A torn sector erase cannot
        // make a header carrying an older token eligible again.
        if (!begin_mutation() || !mutation_step(beta_nor_task_program(TOKEN_FIRST + state.token, &zero, 1))) return;
        ++state.token;
        state.ready = false;
        kd_bytes_zero(&dictionary, sizeof(dictionary));
        if (resetting) {
            state.reset = false;
            finish(STATUS_OK, false);
        } else {
            state.bytes = get32(state.header);
            state.crc = get32(state.header + 4);
            state.cursor = state.expansion_erase != 0 ? EXPANSION_PAYLOAD : last_head_sector();
            state.phase = ERASE;
        }
        beta_theme_changed();
        return;
    }
    case ERASE:
        erase_payload();
        return;
    case DATA:
    case FAST_DATA:
    case PACKED_DATA:
        write_data();
        return;
    case FAST_CHECK:
        verify_fast_data();
        if (state.phase == FAST_DATA) write_data();
        return;
    case PACKED_CHECK:
        decode_packed_data();
        if (state.phase == PACKED_DATA) write_data();
        return;
    case COMMIT: {
        const bool sealed = state.format == BETA_THEME_WIRE_FORMAT;
        const uint32_t metadata_crc = sealed ? manifest_crc() : 0;
        const ThemeCommit marker = {COMMIT_MAGIC, ~COMMIT_MAGIC, state.token, state.bytes, state.crc,
                                    metadata_crc, ~metadata_crc, UINT32_MAX};
        if (!begin_mutation() || !mutation_step(beta_nor_task_program(BETA_THEME_SLOT_START,
            (const uint8_t *)&marker, sealed ? offsetof(ThemeCommit, seal) :
                                             offsetof(ThemeCommit, metadata_crc)))) return;
        if (sealed) {
            state.phase = COMMIT_SEAL;
            return;
        }
        state.ready = true;
        finish(STATUS_OK, false);
        beta_theme_changed();
        return;
    }
    case COMMIT_SEAL: {
        const uint32_t seal = 0;
        if (!begin_mutation() || !mutation_step(beta_nor_task_program(
            BETA_THEME_SLOT_START + offsetof(ThemeCommit, seal),
            (const uint8_t *)&seal, sizeof(seal)))) return;
        state.ready = true;
        finish(STATUS_OK, false);
        beta_theme_changed();
        return;
    }
    default:
        finish(STATUS_IO, false);
    }
}
