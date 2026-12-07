#include "animation_playback.h"
#include "lcd_frame.h"
#include "lcd_theme.h"
#include "rgb_control.h"
#include "sram_layout.h"
#include <stddef.h>

/* GIF, media and prepared profile tracks share one full-frame writer.
   The profile player never runs in this mutually exclusive state slot. */
enum {
    RESET, VALIDATE_RECORD, SUBMIT_GIF, SUBMIT_MEDIA, WAIT_FULL_FRAME,
    HOLD_GIF, HOLD_MEDIA,
    VALIDATE_PROFILE, SUBMIT_PROFILE, HOLD_PROFILE,
};
enum {
    RESET_EPOCH = 1u, CYCLE_KNOWN = 2u, WAKE_POSTED = 4u,
    GIF_SHOWN = 8u, RESTORE_PENDING = 16u,
    PROFILE_TIMING = 32u,
    TABLE = 131040u, REFS_BYTES = 254u, RECORD_BYTES = 8u,
    MEDIA_FIRST = 5u, MEDIA_END = 15u, MEDIA_HOLD_MS = 1800u,
    PROFILE_TAG_FIRST = 11u, PROFILE_TAG_END = 14u,
};
typedef union {
    struct { uint32_t epoch, delay; } gif;
    struct { uint32_t track; uint16_t next; uint8_t frame, count; } profile;
} MovieTiming;
typedef struct {
    uint32_t cycle_ms;
    MovieTiming timing;
    volatile uint32_t mail_at;
    uint32_t card_at;
    volatile uint8_t stage;
    uint8_t frame;
    volatile uint8_t flags;
    uint8_t shown_media;
    volatile uint8_t request;
    uint8_t flight_media, shown_frame, counted;
} AnimationPlayback;
#define movie (*(AnimationPlayback *)(uintptr_t)BETA_PROFILE_STATE_ADDRESS)
_Static_assert(sizeof(AnimationPlayback) == 28u &&
               sizeof(AnimationPlayback) <= BETA_PROFILE_STATE_END - BETA_PROFILE_STATE_ADDRESS,
               "Movie and media cursor exceed the mutually exclusive profile slot");
_Static_assert(sizeof(MovieTiming) == 8u && offsetof(AnimationPlayback, timing) == 4u &&
               offsetof(AnimationPlayback, mail_at) == 12u && offsetof(AnimationPlayback, card_at) == 16u &&
               offsetof(AnimationPlayback, stage) == 20u && offsetof(AnimationPlayback, counted) == 27u,
               "Movie timing union must preserve every existing SRAM field");

static uint32_t lock_interrupts(void)
{
    uint32_t mask;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(mask) :: "memory");
    return mask;
}

static void restore_interrupts(uint32_t mask)
{
    __asm volatile("msr primask, %0" :: "r"(mask) : "memory");
}

static uint32_t read32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 | (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}

static unsigned read16(const uint8_t *p)
{ return p[0] | (unsigned)p[1] << 8; }

static void restore_gif_locked(void)
{
    if ((movie.flags & GIF_SHOWN) != 0) movie.frame = movie.shown_frame;
    movie.flags = (movie.flags | RESET_EPOCH | RESTORE_PENDING) & (uint8_t)~WAKE_POSTED;
    movie.stage = VALIDATE_RECORD;
}

void beta_animation_media_event(unsigned index)
{
    const unsigned request = index < BETA_THEME_MOVIE_PROFILE_COUNT ? PROFILE_TAG_FIRST + index :
        index >= MEDIA_FIRST && index < MEDIA_END ? index - MEDIA_FIRST + 1u : 0u;
    if (request == 0) return;
    const uint32_t mask = lock_interrupts();
    movie.mail_at = beta_rgb_tick_time();
    movie.request = (uint8_t)request;
    restore_interrupts(mask);
}

bool beta_animation_busy(void) { return movie.stage == WAIT_FULL_FRAME; }
bool beta_animation_holding(void)
{
    return movie.stage == HOLD_GIF || movie.stage == HOLD_MEDIA || movie.stage == HOLD_PROFILE;
}

bool beta_animation_due(void)
{
    if (movie.stage == HOLD_PROFILE) {
        const uint32_t elapsed = beta_rgb_tick_time() - movie.card_at;
        return movie.request != 0 || elapsed >= BETA_THEME_MOVIE_PROFILE_DURATION ||
               elapsed >= movie.timing.profile.next;
    }
    if (movie.stage == HOLD_MEDIA)
        return movie.request != 0 || (uint32_t)(beta_rgb_tick_time() - movie.card_at) >= MEDIA_HOLD_MS;
    if (movie.stage == HOLD_GIF)
        return movie.request != 0 || (uint32_t)(beta_rgb_tick_time() - movie.timing.gif.epoch) >= movie.timing.gif.delay;
    return true;
}

bool beta_animation_wake_due(void)
{
    return beta_animation_holding() && (movie.flags & WAKE_POSTED) == 0 && beta_animation_due();
}

void beta_animation_wake_queued(void)
{
    const uint32_t mask = lock_interrupts();
    if (beta_animation_holding()) movie.flags |= WAKE_POSTED;
    restore_interrupts(mask);
}

BetaAnimationResult beta_animation_finish(void)
{
    if (movie.stage != WAIT_FULL_FRAME) return BETA_ANIMATION_DRAWN;
    const BetaLcdFrameResult result = beta_lcd_frame_poll();
    if (result == BETA_LCD_FRAME_BUSY) return BETA_ANIMATION_WAIT;
    if (result != BETA_LCD_FRAME_DONE) return BETA_ANIMATION_ERROR;
    const uint32_t mask = lock_interrupts();
    movie.flags &= (uint8_t)~WAKE_POSTED;
    movie.shown_media = movie.flight_media;
    if (movie.flight_media >= PROFILE_TAG_FIRST) movie.stage = HOLD_PROFILE;
    else if (movie.flight_media != 0) movie.stage = HOLD_MEDIA;
    else {
        movie.shown_frame = movie.frame;
        movie.flags = (movie.flags | GIF_SHOWN) & (uint8_t)~(RESTORE_PENDING | PROFILE_TIMING);
        movie.stage = HOLD_GIF;
    }
    restore_interrupts(mask);
    return BETA_ANIMATION_DRAWN;
}

static BetaAnimationResult validate_record(const uint8_t header[32])
{
    uint8_t record[RECORD_BYTES];
    const BetaNorResult result = beta_theme_read(TABLE + movie.frame * RECORD_BYTES,
                                                record, sizeof(record));
    if (result == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
    if (result != BETA_NOR_OK) return BETA_ANIMATION_ERROR;
    const uint32_t delay = read32(record + 4);
    if (read32(record) != TABLE + header[6] * RECORD_BYTES + movie.frame * REFS_BYTES ||
        delay < 20u || delay > 655350u) return BETA_ANIMATION_ERROR;
    const uint32_t mask = lock_interrupts();
    movie.timing.gif.delay = delay;
    // Overlay restoration may revisit an already counted GIF record. Count
    // its authored delay only once while learning the first complete cycle.
    if ((movie.flags & CYCLE_KNOWN) == 0 && movie.frame == movie.counted) {
        movie.cycle_ms += delay;
        if (++movie.counted == header[6]) movie.flags |= CYCLE_KNOWN;
    }
    movie.stage = SUBMIT_GIF;
    restore_interrupts(mask);
    return BETA_ANIMATION_MORE;
}

static BetaNorResult submit_prepared(uint32_t offset)
{
    uint32_t refs, pool, bytes, zero;
    if (!beta_theme_contiguous_address(offset, REFS_BYTES, &refs) ||
        !beta_theme_dictionary(&pool, &bytes, &zero))
        return beta_theme_pending() ? BETA_NOR_BUSY : BETA_NOR_RANGE;
    if (zero != 0) return BETA_NOR_RANGE;
    return beta_lcd_frame_start_dictionary(0, 0, 240, 135, refs, pool, bytes, 0);
}

static BetaAnimationResult submit_gif(const uint8_t header[32])
{
    const uint32_t offset = TABLE + header[6] * RECORD_BYTES + movie.frame * REFS_BYTES;
    const BetaNorResult result = submit_prepared(offset);
    if (result == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
    if (result != BETA_NOR_OK) return BETA_ANIMATION_ERROR;
    const uint32_t now = beta_rgb_tick_time();
    const uint32_t mask = lock_interrupts();
    if ((movie.flags & RESET_EPOCH) != 0 || (uint32_t)(now - movie.timing.gif.epoch) > movie.cycle_ms) {
        movie.timing.gif.epoch = now;
        movie.flags &= (uint8_t)~RESET_EPOCH;
    }
    movie.flags &= (uint8_t)~WAKE_POSTED;
    movie.flight_media = 0;
    movie.stage = WAIT_FULL_FRAME;
    restore_interrupts(mask);
    return BETA_ANIMATION_WAIT;
}

static BetaAnimationResult submit_media(const uint8_t header[32])
{
    if (!beta_theme_movie_has_media(header)) return BETA_ANIMATION_ERROR;
    uint32_t mask = lock_interrupts();
    const unsigned request = movie.request;
    const uint32_t at = movie.mail_at;
    if (request == 0) {
        if ((movie.flags & PROFILE_TIMING) != 0) restore_gif_locked();
        else movie.stage = movie.shown_media != 0 ? HOLD_MEDIA : HOLD_GIF;
        restore_interrupts(mask);
        return BETA_ANIMATION_MORE;
    }
    if (request >= PROFILE_TAG_FIRST) {
        movie.stage = VALIDATE_PROFILE;
        restore_interrupts(mask);
        return BETA_ANIMATION_MORE;
    }
    if (request == movie.shown_media) {
        // An unchanged level card renews the same visible image. It has no
        // transition to restart and does not touch the saved GIF timeline.
        movie.card_at = at;
        movie.request = 0;
        movie.flags &= (uint8_t)~WAKE_POSTED;
        movie.stage = HOLD_MEDIA;
        restore_interrupts(mask);
        return BETA_ANIMATION_DRAWN;
    }
    restore_interrupts(mask);
    const uint32_t offset = read32(header + 20) + (request - 1u) * REFS_BYTES;
    const BetaNorResult result = submit_prepared(offset);
    if (result == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
    if (result != BETA_NOR_OK) return BETA_ANIMATION_ERROR;
    mask = lock_interrupts();
    movie.card_at = at;
    movie.flight_media = (uint8_t)request;
    movie.flags &= (uint8_t)~WAKE_POSTED;
    // A newer event may arrive while refs are read. Finish this exact full
    // frame first, and keep that newer mailbox for the next visible update.
    if (movie.request == request && movie.mail_at == at) movie.request = 0;
    movie.stage = WAIT_FULL_FRAME;
    restore_interrupts(mask);
    return BETA_ANIMATION_WAIT;
}

static BetaAnimationResult accept_profile(const uint8_t header[32])
{
    uint32_t mask = lock_interrupts();
    const unsigned request = movie.request;
    const uint32_t at = movie.mail_at;
    if (request < PROFILE_TAG_FIRST || request >= PROFILE_TAG_END) {
        if (request != 0) movie.stage = SUBMIT_MEDIA;
        else restore_gif_locked();
        restore_interrupts(mask);
        return BETA_ANIMATION_MORE;
    }
    restore_interrupts(mask);
    if (!beta_theme_movie_has_profiles(header)) return BETA_ANIMATION_ERROR;
    const uint32_t table = read32(header + 28), pool = read32(header + 12);
    const uint32_t size = beta_theme_payload_size();
    const unsigned entries = BETA_THEME_MOVIE_PROFILE_COUNT * 12u;
    if (table != TABLE + header[6] * (RECORD_BYTES + REFS_BYTES) +
                     BETA_THEME_MOVIE_MEDIA_COUNT * REFS_BYTES ||
        table > size || entries > size - table || pool > size || pool < table + entries)
        return BETA_ANIMATION_ERROR;
    uint8_t directory[BETA_THEME_MOVIE_PROFILE_COUNT * 12u], tail[RECORD_BYTES];
    BetaNorResult result;
    // The three-entry directory is36bytes; the shared theme reader accepts
    // at most32bytes. Keep validation local until every bounded read succeeds.
    for (unsigned first = 0; first < sizeof(directory);) {
        const unsigned left = sizeof(directory) - first;
        const unsigned count = left < BETA_NOR_TRANSFER_BYTES ? left : BETA_NOR_TRANSFER_BYTES;
        result = beta_theme_read(table + first, directory + first, count);
        if (result == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
        if (result != BETA_NOR_OK) return BETA_ANIMATION_ERROR;
        first += count;
    }
    uint32_t expected = 0, track = 0;
    unsigned count = 0;
    bool valid = true;
    for (unsigned slot = 0; slot < BETA_THEME_MOVIE_PROFILE_COUNT; ++slot) {
        const uint8_t *entry = directory + slot * 12u;
        const unsigned n = entry[4];
        if (entry[0] != 0 || entry[1] != 0 || entry[2] != 240 || entry[3] != 135 ||
            n == 0 || n > BETA_THEME_MOVIE_PROFILE_MAX_FRAMES || entry[5] != UINT8_MAX ||
            read16(entry + 6) != BETA_THEME_MOVIE_PROFILE_DURATION || read32(entry + 8) != expected) {
            valid = false;
            break;
        }
        if (slot == request - PROFILE_TAG_FIRST) { track = table + entries + expected; count = n; }
        expected += (n + 1u) * RECORD_BYTES + n * REFS_BYTES;
    }
    const uint32_t end = table + entries + expected;
    valid = valid && end <= pool && pool == TABLE + ((end - TABLE + 511u) & ~511u);
    if (valid) {
        result = beta_theme_read(track + count * RECORD_BYTES, tail, sizeof(tail));
        if (result == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
        if (result != BETA_NOR_OK) return BETA_ANIMATION_ERROR;
        valid = read16(tail) == BETA_THEME_MOVIE_PROFILE_DURATION && read16(tail + 2) == 1u &&
                read32(tail + 4) == (count + 1u) * RECORD_BYTES + count * REFS_BYTES;
    }
    mask = lock_interrupts();
    // Validate the latest immutable mailbox before consuming even a rejected
    // entry. A replacement must never inherit an earlier profile's timing.
    if (movie.request != request || movie.mail_at != at) {
        restore_interrupts(mask);
        return BETA_ANIMATION_MORE;
    }
    if (!valid) { restore_interrupts(mask); return BETA_ANIMATION_ERROR; }
    movie.timing.profile.track = track;
    movie.timing.profile.next = 0;
    movie.timing.profile.frame = 0;
    movie.timing.profile.count = (uint8_t)count;
    movie.card_at = at;
    movie.flight_media = (uint8_t)request;
    movie.flags = (movie.flags | PROFILE_TIMING | RESET_EPOCH) & (uint8_t)~WAKE_POSTED;
    movie.request = 0;
    movie.stage = SUBMIT_PROFILE;
    restore_interrupts(mask);
    return BETA_ANIMATION_MORE;
}

static BetaAnimationResult submit_profile(const uint8_t header[32])
{
    if (!beta_theme_movie_has_profiles(header) || (movie.flags & PROFILE_TIMING) == 0)
        return BETA_ANIMATION_ERROR;
    const uint32_t elapsed = beta_rgb_tick_time() - movie.card_at;
    if (elapsed >= BETA_THEME_MOVIE_PROFILE_DURATION) {
        const uint32_t mask = lock_interrupts();
        restore_gif_locked();
        restore_interrupts(mask);
        return BETA_ANIMATION_MORE;
    }
    const unsigned count = movie.timing.profile.count;
    const uint32_t track = movie.timing.profile.track;
    if (count == 0 || count > BETA_THEME_MOVIE_PROFILE_MAX_FRAMES) return BETA_ANIMATION_ERROR;
    // Like the generic prepared player, seek the current authored time instead
    // of replaying late images. At most six bounded timestamp reads for62frames;
    // all pixels remain prepared references sent by the unchanged frame writer.
    unsigned lower = movie.timing.profile.frame, upper = count;
    if (lower >= count) return BETA_ANIMATION_ERROR;
    while (lower + 1u < upper) {
        const unsigned middle = (lower + upper) / 2u;
        uint8_t stamp[2];
        const BetaNorResult result = beta_theme_read(track + middle * RECORD_BYTES, stamp, sizeof(stamp));
        if (result == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
        if (result != BETA_NOR_OK || read16(stamp) >= BETA_THEME_MOVIE_PROFILE_DURATION)
            return BETA_ANIMATION_ERROR;
        if (read16(stamp) <= elapsed) lower = middle;
        else upper = middle;
    }
    uint8_t record[2u * RECORD_BYTES];
    const BetaNorResult read = beta_theme_read(track + lower * RECORD_BYTES, record, sizeof(record));
    if (read == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
    if (read != BETA_NOR_OK) return BETA_ANIMATION_ERROR;
    const unsigned time = read16(record), next = read16(record + RECORD_BYTES);
    const unsigned first = (count + 1u) * RECORD_BYTES + lower * REFS_BYTES;
    if ((lower == 0 && time != 0) || time > elapsed || elapsed >= next || time >= next ||
        next > BETA_THEME_MOVIE_PROFILE_DURATION ||
        (lower + 1u == count && next != BETA_THEME_MOVIE_PROFILE_DURATION) ||
        read16(record + 2) != 1u || read16(record + RECORD_BYTES + 2) != 1u ||
        read32(record + 4) != first || read32(record + RECORD_BYTES + 4) != first + REFS_BYTES)
        return BETA_ANIMATION_ERROR;
    const BetaNorResult result = submit_prepared(track + first);
    if (result == BETA_NOR_BUSY) return BETA_ANIMATION_WAIT;
    if (result != BETA_NOR_OK) return BETA_ANIMATION_ERROR;
    const uint32_t mask = lock_interrupts();
    movie.timing.profile.frame = (uint8_t)lower;
    movie.timing.profile.next = (uint16_t)next;
    movie.flags &= (uint8_t)~WAKE_POSTED;
    movie.stage = WAIT_FULL_FRAME;
    restore_interrupts(mask);
    return BETA_ANIMATION_WAIT;
}

BetaAnimationResult beta_animation_step(const uint8_t header[32], bool restore)
{
    if (!beta_theme_is_movie(header) || header[6] == 0 || header[6] > BETA_THEME_MOVIE_MAX_FRAMES)
        return BETA_ANIMATION_ERROR;
    if (movie.stage == WAIT_FULL_FRAME) return beta_animation_finish();
    if (movie.stage == RESET) {
        const uint32_t mask = lock_interrupts();
        movie.frame = movie.shown_frame = movie.counted = 0;
        movie.cycle_ms = 0;
        movie.flags = RESET_EPOCH;
        // The zeroed shared slot initializes the mailbox. Do not erase an
        // event already posted between header publication and this visit.
        movie.shown_media = movie.flight_media = 0;
        movie.stage = VALIDATE_RECORD;
        restore_interrupts(mask);
    }
    if (restore && (movie.flags & RESTORE_PENDING) == 0) {
        const uint32_t mask = lock_interrupts();
        restore_gif_locked();
        restore_interrupts(mask);
    }
    if ((movie.flags & RESTORE_PENDING) == 0 && movie.request != 0 &&
        (beta_animation_holding() || movie.stage == VALIDATE_PROFILE ||
         movie.stage == SUBMIT_PROFILE || movie.stage == SUBMIT_MEDIA)) {
        const uint32_t mask = lock_interrupts();
        movie.stage = movie.request >= PROFILE_TAG_FIRST ? VALIDATE_PROFILE : SUBMIT_MEDIA;
        movie.flags &= (uint8_t)~WAKE_POSTED;
        restore_interrupts(mask);
    }
    if (movie.stage == HOLD_GIF || movie.stage == HOLD_MEDIA || movie.stage == HOLD_PROFILE) {
        const uint32_t mask = lock_interrupts();
        movie.flags &= (uint8_t)~WAKE_POSTED;
        if (movie.stage == HOLD_PROFILE) {
            if ((uint32_t)(beta_rgb_tick_time() - movie.card_at) >= BETA_THEME_MOVIE_PROFILE_DURATION)
                restore_gif_locked();
            else if ((uint32_t)(beta_rgb_tick_time() - movie.card_at) < movie.timing.profile.next) {
                restore_interrupts(mask);
                return BETA_ANIMATION_DRAWN;
            } else movie.stage = SUBMIT_PROFILE;
        } else if (movie.stage == HOLD_MEDIA) {
            if ((uint32_t)(beta_rgb_tick_time() - movie.card_at) < MEDIA_HOLD_MS) {
                restore_interrupts(mask);
                return BETA_ANIMATION_DRAWN;
            }
            // Restore the same GIF frame, then resume its authored delay from
            // a fresh epoch. GIF frame indices never advance under a card.
            restore_gif_locked();
        } else {
            if ((uint32_t)(beta_rgb_tick_time() - movie.timing.gif.epoch) < movie.timing.gif.delay) {
                restore_interrupts(mask);
                return BETA_ANIMATION_DRAWN;
            }
            movie.timing.gif.epoch += movie.timing.gif.delay;
            movie.frame = (uint8_t)(movie.frame + 1u == header[6] ? 0u : movie.frame + 1u);
            movie.stage = VALIDATE_RECORD;
        }
        restore_interrupts(mask);
    }
    switch (movie.stage) {
    case VALIDATE_RECORD: return validate_record(header);
    case SUBMIT_GIF: return submit_gif(header);
    case SUBMIT_MEDIA: return submit_media(header);
    case VALIDATE_PROFILE: return accept_profile(header);
    case SUBMIT_PROFILE: return submit_profile(header);
    default: return BETA_ANIMATION_ERROR;
    }
}

BetaAnimationResult beta_animation_prepare_overlay(const uint8_t header[32], bool *restored)
{
    if (restored != 0) *restored = false;
    const uint32_t mask = lock_interrupts();
    movie.request = 0;
    // A requested card that never acquired the writer has changed no pixels.
    if (movie.stage == SUBMIT_MEDIA && movie.shown_media == 0 && (movie.flags & PROFILE_TIMING) == 0) {
        movie.stage = HOLD_GIF;
        movie.flags &= (uint8_t)~WAKE_POSTED;
    }
    restore_interrupts(mask);
    if (movie.stage == WAIT_FULL_FRAME) {
        const bool gif_restore = movie.flight_media == 0 && (movie.flags & RESTORE_PENDING) != 0;
        const BetaAnimationResult result = beta_animation_finish();
        if (result != BETA_ANIMATION_DRAWN) return result;
        if (gif_restore && restored != 0) *restored = true;
    }
    // Keep servicing the same restore until GIF DONE clears shown_media.
    // Do not call restore again once the GIF is ready for the CPU text.
    if (movie.shown_media != 0 || (movie.flags & (RESTORE_PENDING | PROFILE_TIMING)) != 0)
        return beta_animation_step(header, true);
    return BETA_ANIMATION_DRAWN;
}
