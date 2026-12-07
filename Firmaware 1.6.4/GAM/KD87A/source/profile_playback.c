#include "profile_playback.h"
#include "lcd_frame.h"
#include "lcd_theme.h"
#include "rgb_control.h"
#include "sram_layout.h"

/* A request is metadata only. Validation, submission, full-frame completion
   and scene restoration have separate visits in the native LCD worker. */
enum {
    HOLD,
    VALIDATE_TAIL,
    VALIDATE_CARD,
    SEEK_CARD,
    VALIDATE_FINAL,
    VALIDATE_OLD_CROP,
    ACCEPT_AFTER_CROP,
    SUBMIT_BLANK,
    SUBMIT_CARD,
    SUBMIT_FINAL,
    SUBMIT_SCENE,
    SUBMIT_FOOTER,
    SUBMIT_CLEAR,
    SUBMIT_OLD_CROP,
    WAIT_FULL_FRAME,
};
enum {
    FLIGHT_BLANK, FLIGHT_CARD, FLIGHT_FINAL, FLIGHT_SCENE,
    FLIGHT_FOOTER, FLIGHT_CLEAR, FLIGHT_OLD_CROP,
    CLOCK = 1u, SUBSTRATE = 2u, VISIBLE = 4u, RUNNING = 8u,
    RESET_CLOCK = 16u, CLEARED = 32u, OSD = 64u, DICTIONARY = 128u,
    MAIL_CLOCK = 1u, MAIL_FORMAT7 = 2u, MAIL_DICTIONARY = 4u, MAIL_FRESH = 8u,
    BLOCK_BYTES = 512u, WIDTH = 240u, HEIGHT = 135u, FOOTER_Y = 100u,
    RECORD_BYTES = 8u, ENTRY_BYTES = 12u,
    PANEL_BYTES = WIDTH * HEIGHT * 2u,
    FOOTER_BYTES = WIDTH * (HEIGHT - FOOTER_Y) * 2u,
};

typedef struct {
    uint32_t table, blank, scene;
    uint32_t mail_table, mail_blank, mail_scene;
    uint32_t track, track_end, payload, epoch;
    uint32_t mail_at;
    uint16_t duration, next_ms, seek_ms;
    BetaProfileRect rect;
    uint8_t stage;
    volatile uint8_t request;
    uint8_t index, count, frame, lower, upper_or_flight, flags;
    volatile uint8_t stop;
    uint8_t mail_flags;
} ProfilePlayback;

#define playback (*(ProfilePlayback *)(uintptr_t)BETA_PROFILE_STATE_ADDRESS)
_Static_assert(sizeof(ProfilePlayback) == 64u &&
               sizeof(ProfilePlayback) <= BETA_PROFILE_STATE_END - BETA_PROFILE_STATE_ADDRESS,
               "Prepared player must occupy only the existing64-byte slot");
_Static_assert((BETA_PROFILE_STATE_ADDRESS & 3u) == 0 && (BETA_PROFILE_STATE_END & 3u) == 0,
               "Prepared player requires aligned state words");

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

static void clear_slot(void)
{
    volatile uint32_t *word = (volatile uint32_t *)(uintptr_t)BETA_PROFILE_STATE_ADDRESS;
    while ((uintptr_t)word < BETA_PROFILE_STATE_END) *word++ = 0;
}

static unsigned read16(const uint8_t *p)
{
    return p[0] | (unsigned)p[1] << 8;
}

static uint32_t read32(const uint8_t *p)
{
    return read16(p) | (uint32_t)read16(p + 2) << 16;
}

void beta_profile_init(void) { clear_slot(); }

void beta_profile_request(unsigned index, uint32_t table, uint32_t black,
                          uint32_t scene, bool clock, unsigned format)
{
    if (index >= BETA_THEME_EVENT_COUNT || format < 6u || format > BETA_THEME_GENERIC_FORMAT ||
        (format == 6u && index >= 3u) ||
        ((index == 3u || index == 4u) && format < BETA_THEME_GENERIC_FORMAT)) return;
    const uint32_t mask = lock_interrupts();
    const bool fresh = playback.stop ||
        (playback.request != 0 && (playback.mail_flags & MAIL_FRESH) != 0);
    playback.mail_table = table;
    playback.mail_blank = black;
    playback.mail_scene = scene;
    playback.mail_at = beta_rgb_tick_time();
    playback.mail_flags = (clock ? MAIL_CLOCK : 0u) |
        (format >= 7u ? MAIL_FORMAT7 : 0u) | (format >= 8u ? MAIL_DICTIONARY : 0u) |
        (fresh ? MAIL_FRESH : 0u);
    playback.stop = 0;
    // Publish last: the foreground validates this entire mailbox snapshot.
    playback.request = (uint8_t)(index + 1u);
    restore_interrupts(mask);
}

void beta_profile_stop(void)
{
    const uint32_t mask = lock_interrupts();
    playback.request = 0;
    playback.stop = 1;
    restore_interrupts(mask);
}

void beta_profile_cancel(void)
{
    beta_lcd_frame_cancel();
    const uint32_t mask = lock_interrupts();
    clear_slot();
    restore_interrupts(mask);
}

bool beta_profile_pending(void)
{
    return playback.stage != HOLD || playback.request != 0 || (playback.flags & VISIBLE) != 0;
}

static BetaProfileResult fail(void)
{
    beta_profile_cancel();
    return BETA_PROFILE_ERROR;
}

static BetaProfileResult deferred(BetaNorResult result)
{
    return result == BETA_NOR_BUSY ? BETA_PROFILE_WAIT : fail();
}

static BetaProfileResult finish(void)
{
    const uint32_t mask = lock_interrupts();
    playback.stage = HOLD;
    playback.flags = 0;
    playback.stop = 0;
    const bool queued = playback.request != 0;
    restore_interrupts(mask);
    return queued ? BETA_PROFILE_MORE : BETA_PROFILE_FINISHED;
}

static bool same_rect(BetaProfileRect a, BetaProfileRect b)
{
    return a.x == b.x && a.y == b.y && a.width == b.width && a.height == b.height;
}

static unsigned card_group(unsigned index)
{
    return index < 3u ? 0u : index < 5u ? 1u : index <= 10u ? 2u : index <= 12u ? 3u : 4u;
}

static bool restoring(void)
{
    return playback.stage == VALIDATE_FINAL || playback.stage == VALIDATE_OLD_CROP ||
        playback.stage == ACCEPT_AFTER_CROP || playback.stage == SUBMIT_FINAL ||
        playback.stage == SUBMIT_SCENE || playback.stage == SUBMIT_FOOTER ||
        playback.stage == SUBMIT_CLEAR || playback.stage == SUBMIT_OLD_CROP;
}

static void restore_scene(void)
{
    if ((playback.flags & CLOCK) != 0) playback.stage = SUBMIT_SCENE;
    else {
        playback.frame = playback.count - 1u;
        playback.stage = VALIDATE_FINAL;
    }
}

/* An entry may be replaced by an IRQ while its NOR read is pending. Never
   consume the replacement using the preceding entry's crop, timing or pool. */
static BetaProfileResult validate_request(bool old_crop_restored)
{
    uint32_t mask = lock_interrupts();
    const unsigned request = playback.request, mail_flags = playback.mail_flags;
    const uint32_t table = playback.mail_table, blank = playback.mail_blank;
    const uint32_t scene = playback.mail_scene, at = playback.mail_at;
    restore_interrupts(mask);
    if (request == 0) return BETA_PROFILE_MORE;

    const unsigned index = request - 1u;
    const uint32_t size = beta_theme_payload_size();
    const unsigned table_bytes = BETA_THEME_EVENT_COUNT * ENTRY_BYTES;
    if (table >= size || table_bytes > size - table) return fail();
    const uint32_t first = table + table_bytes;
    const bool last = index + 1u == BETA_THEME_EVENT_COUNT;
    uint8_t entry[2u * ENTRY_BYTES];
    const BetaNorResult result = beta_theme_read(table + index * ENTRY_BYTES, entry,
                                                last ? ENTRY_BYTES : sizeof(entry));
    if (result != BETA_NOR_OK) return deferred(result);
    const BetaProfileRect rect = {entry[0], entry[1], entry[2], entry[3]};
    const unsigned frames = entry[4], repeat = entry[5], duration = read16(entry + 6);
    const uint32_t start = read32(entry + 8);
    const bool dictionary = (mail_flags & MAIL_DICTIONARY) != 0;
    const unsigned pixels = 2u * rect.width * rect.height;
    const unsigned stored = dictionary ? 2u * ((pixels + BLOCK_BYTES - 1u) / BLOCK_BYTES) : pixels;
    const uint32_t end = last ? (dictionary ? start + (frames + 1u) * RECORD_BYTES + frames * stored : size - first) :
                                read32(entry + ENTRY_BYTES + 8);
    const bool entry_valid = !(rect.width == 0 || rect.height == 0 || (unsigned)rect.x + rect.width > WIDTH ||
        (unsigned)rect.y + rect.height > HEIGHT || frames == 0 || frames > 120u ||
        (repeat != UINT8_MAX && (repeat >= frames || (mail_flags & MAIL_FORMAT7) == 0)) ||
        duration == 0 || duration > 5000u || start >= end || end > size - first ||
        end - start < (frames + 1u) * RECORD_BYTES);

    mask = lock_interrupts();
    if (playback.request != request || playback.mail_flags != mail_flags ||
        playback.mail_table != table || playback.mail_blank != blank ||
        playback.mail_scene != scene || playback.mail_at != at) {
        restore_interrupts(mask);
        return BETA_PROFILE_MORE;
    }
    if (!entry_valid) {
        restore_interrupts(mask);
        return fail();
    }
    const bool clock = (mail_flags & MAIL_CLOCK) != 0;
    const bool source = playback.table == table && playback.blank == blank &&
        playback.scene == scene && ((playback.flags & CLOCK) != 0) == clock;
    const bool visible = (playback.flags & VISIBLE) != 0;
    const bool cleared = (playback.flags & CLEARED) != 0;
    const bool level_pair = visible && source && (playback.flags & OSD) != 0 &&
        index >= 5u && repeat != UINT8_MAX;
    const bool level_update = level_pair && (mail_flags & MAIL_FRESH) == 0 &&
        (old_crop_restored || (!cleared && (int32_t)(at - playback.epoch) < (int32_t)playback.duration));
    if (level_update && !old_crop_restored && !same_rect(playback.rect, rect)) {
        playback.frame = playback.count - 1u;
        playback.stage = VALIDATE_OLD_CROP;
        restore_interrupts(mask);
        return BETA_PROFILE_MORE;
    }
    const bool replace = visible && source && (cleared || level_update ||
        (old_crop_restored && level_pair) ||
        (card_group(playback.index) == card_group(index) && same_rect(playback.rect, rect)));
    if (visible && !replace) {
        if ((playback.flags & CLOCK) != 0 && source) playback.stage = SUBMIT_CLEAR;
        else restore_scene();
        restore_interrupts(mask);
        return BETA_PROFILE_MORE;
    }
    const unsigned substrate = replace ? playback.flags & SUBSTRATE : 0u;
    playback.table = table;
    playback.blank = blank;
    playback.scene = scene;
    playback.track = first + start;
    playback.track_end = first + end;
    playback.rect = rect;
    playback.index = (uint8_t)index;
    playback.count = (uint8_t)frames;
    playback.frame = (uint8_t)(level_update ? repeat : 0u);
    playback.duration = (uint16_t)duration;
    playback.flags = substrate | (visible ? VISIBLE : 0u) | (clock ? CLOCK : 0u) |
        (index >= 5u ? OSD : 0u) | (dictionary ? DICTIONARY : 0u) |
        (level_update ? RUNNING | RESET_CLOCK : 0u);
    playback.epoch = at;
    playback.seek_ms = 0;
    playback.request = 0;
    playback.stop = 0;
    playback.stage = VALIDATE_TAIL;
    restore_interrupts(mask);
    return BETA_PROFILE_MORE;
}

static BetaProfileResult validate_tail(void)
{
    uint8_t tail[RECORD_BYTES];
    const BetaNorResult result = beta_theme_read(playback.track + playback.count * RECORD_BYTES,
                                                tail, sizeof(tail));
    if (result != BETA_NOR_OK) return deferred(result);
    if (read16(tail) != playback.duration ||
        read16(tail + 2) != ((playback.flags & DICTIONARY) != 0 ? 1u : 0u) ||
        read32(tail + 4) != playback.track_end - playback.track) return fail();
    playback.stage = VALIDATE_CARD;
    return BETA_PROFILE_MORE;
}

static BetaProfileResult validate_frame(void)
{
    if (playback.frame >= playback.count) return fail();
    uint8_t record[2u * RECORD_BYTES];
    const BetaNorResult result = beta_theme_read(playback.track + playback.frame * RECORD_BYTES,
                                                record, sizeof(record));
    if (result != BETA_NOR_OK) return deferred(result);
    const unsigned time = read16(record), next = read16(record + RECORD_BYTES);
    const uint32_t first = read32(record + 4), end = read32(record + RECORD_BYTES + 4);
    const unsigned pixels = 2u * playback.rect.width * playback.rect.height;
    const bool dictionary = (playback.flags & DICTIONARY) != 0;
    const unsigned stored = dictionary ? 2u * ((pixels + BLOCK_BYTES - 1u) / BLOCK_BYTES) : pixels;
    const unsigned encoding = dictionary ? 1u : 0u;
    if ((playback.frame == 0 && time != 0) || time >= next || next > playback.duration ||
        (playback.frame + 1u == playback.count && next != playback.duration) ||
        read16(record + 2) != encoding || read16(record + RECORD_BYTES + 2) != encoding ||
        first < (playback.count + 1u) * RECORD_BYTES || first > end ||
        end > playback.track_end - playback.track || end - first != stored) return fail();
    if (playback.stage == VALIDATE_CARD && (playback.flags & RUNNING) != 0) {
        if ((playback.flags & RESET_CLOCK) != 0) playback.flags &= (uint8_t)~RESET_CLOCK;
        else if (time > playback.seek_ms || next <= playback.seek_ms) return fail();
    }
    playback.payload = playback.track + first;
    playback.next_ms = (uint16_t)next;
    if (playback.stage == VALIDATE_FINAL) playback.stage = SUBMIT_FINAL;
    else if (playback.stage == VALIDATE_OLD_CROP) playback.stage = SUBMIT_OLD_CROP;
    else playback.stage = (playback.flags & (CLOCK | OSD)) != 0 &&
        (playback.flags & SUBSTRATE) == 0 ? SUBMIT_BLANK : SUBMIT_CARD;
    return BETA_PROFILE_MORE;
}

static BetaProfileResult seek_card(void)
{
    if (playback.lower + 1u >= playback.upper_or_flight) {
        playback.frame = playback.lower;
        playback.stage = VALIDATE_CARD;
        return BETA_PROFILE_MORE;
    }
    const unsigned middle = (playback.lower + playback.upper_or_flight) / 2u;
    uint8_t stamp[2];
    const BetaNorResult result = beta_theme_read(playback.track + middle * RECORD_BYTES, stamp, sizeof(stamp));
    if (result != BETA_NOR_OK) return deferred(result);
    const unsigned time = read16(stamp);
    if (time >= playback.duration) return fail();
    if (time <= playback.seek_ms) playback.lower = (uint8_t)middle;
    else playback.upper_or_flight = (uint8_t)middle;
    return BETA_PROFILE_MORE;
}

/* This is the only submission site. No directory read, new mailbox or restore
   may re-use its crop until WAIT_FULL_FRAME confirms that the lease closed. */
static BetaProfileResult submit(void)
{
    const BetaProfileRect panel = {0, 0, WIDTH, HEIGHT};
    const BetaProfileRect footer = {0, FOOTER_Y, WIDTH, HEIGHT - FOOTER_Y};
    BetaProfileRect rect = playback.rect;
    uint32_t offset = playback.payload;
    unsigned flight;
    bool dictionary = false;
    switch (playback.stage) {
    case SUBMIT_BLANK:
        rect = (playback.flags & CLOCK) != 0 ? panel : footer;
        offset = playback.blank; flight = FLIGHT_BLANK; break;
    case SUBMIT_CARD:
        dictionary = (playback.flags & DICTIONARY) != 0;
        flight = FLIGHT_CARD; break;
    case SUBMIT_FINAL:
        dictionary = (playback.flags & DICTIONARY) != 0;
        flight = FLIGHT_FINAL; break;
    case SUBMIT_OLD_CROP:
        dictionary = (playback.flags & DICTIONARY) != 0;
        flight = FLIGHT_OLD_CROP; break;
    case SUBMIT_SCENE:
        rect = panel;
        // The full scene contains the default four-label layout. Restore
        // its body, then the matching footer before publishing FINISHED.
        if (beta_theme_has_prepared_footer()) rect.height = FOOTER_Y;
        offset = playback.scene; flight = FLIGHT_SCENE; break;
    case SUBMIT_FOOTER: {
        const bool num = beta_theme_num_layout_selected();
        rect = footer;
        if ((playback.flags & CLOCK) != 0) {
            // Clock panels follow the three prepared35-row footer frames:
            // clean, default and NUM. 'blank' points immediately after them.
            if (!beta_theme_has_prepared_footer() || playback.blank < 2u * FOOTER_BYTES) return fail();
            offset = playback.blank - (num ? FOOTER_BYTES : 2u * FOOTER_BYTES);
        } else {
            if (playback.scene > UINT32_MAX - FOOTER_BYTES) return fail();
            offset = playback.scene + (num ? FOOTER_BYTES : 0u);
        }
        flight = FLIGHT_FOOTER; break;
    }
    case SUBMIT_CLEAR:
        rect = panel; offset = playback.blank; flight = FLIGHT_CLEAR; break;
    default:
        return fail();
    }
    const unsigned pixels = 2u * rect.width * rect.height;
    const unsigned stored = dictionary ? 2u * ((pixels + BLOCK_BYTES - 1u) / BLOCK_BYTES) : pixels;
    uint32_t address;
    if (!beta_theme_contiguous_address(offset, stored, &address))
        return beta_theme_pending() ? BETA_PROFILE_WAIT : fail();
    BetaNorResult result;
    if (dictionary) {
        uint32_t pool, bytes, zero;
        if (!beta_theme_dictionary(&pool, &bytes, &zero))
            return beta_theme_pending() ? BETA_PROFILE_WAIT : fail();
        result = beta_lcd_frame_start_dictionary(rect.x, rect.y, rect.width, rect.height,
                                                 address, pool, bytes, zero);
    } else result = beta_lcd_frame_start(rect.x, rect.y, rect.width, rect.height, address);
    if (result != BETA_NOR_OK) return deferred(result);
    if (flight == FLIGHT_CARD && (playback.flags & RUNNING) == 0) {
        playback.epoch = beta_rgb_tick_time();
        playback.flags |= RUNNING;
    }
    playback.upper_or_flight = (uint8_t)flight;
    playback.stage = WAIT_FULL_FRAME;
    return BETA_PROFILE_MORE;
}

static BetaProfileResult complete_frame(void)
{
    const BetaLcdFrameResult result = beta_lcd_frame_poll();
    if (result == BETA_LCD_FRAME_BUSY) return BETA_PROFILE_WAIT;
    if (result != BETA_LCD_FRAME_DONE) return fail();
    switch (playback.upper_or_flight) {
    case FLIGHT_BLANK:
        playback.flags |= VISIBLE | SUBSTRATE;
        playback.stage = SUBMIT_CARD;
        break;
    case FLIGHT_CARD:
        playback.flags |= VISIBLE;
        playback.stage = HOLD;
        break;
    case FLIGHT_FINAL:
        if ((playback.flags & OSD) == 0 &&
            (!beta_theme_has_prepared_footer() ||
             (unsigned)playback.rect.y + playback.rect.height <= FOOTER_Y)) return finish();
        // A queued avatar card can retain the cleaned label substrate.
        if ((playback.flags & (CLOCK | OSD)) == OSD && playback.request >= 6u && !playback.stop &&
            playback.mail_table == playback.table && playback.mail_blank == playback.blank &&
            playback.mail_scene == playback.scene && (playback.mail_flags & MAIL_CLOCK) == 0) {
            // Keep ownership of the clean substrate during a queued OSD
            // handoff. A concurrent Fn-overlay stop must still see VISIBLE
            // and complete the footer instead of abandoning it in HOLD.
            const uint32_t mask = lock_interrupts();
            playback.flags |= VISIBLE | SUBSTRATE | CLEARED;
            playback.stage = HOLD;
            restore_interrupts(mask);
            return BETA_PROFILE_MORE;
        }
        playback.stage = SUBMIT_FOOTER;
        break;
    case FLIGHT_SCENE:
        if (beta_theme_has_prepared_footer()) {
            playback.stage = SUBMIT_FOOTER;
            break;
        }
        return finish();
    case FLIGHT_FOOTER:
        return finish();
    case FLIGHT_CLEAR:
        playback.flags |= VISIBLE | SUBSTRATE | CLEARED;
        playback.stage = HOLD;
        break;
    case FLIGHT_OLD_CROP:
        playback.stage = ACCEPT_AFTER_CROP;
        break;
    default:
        return fail();
    }
    return BETA_PROFILE_MORE;
}

BetaProfileResult beta_profile_step(void)
{
    // Completion has absolute precedence over the reactive mailbox. DONE is
    // the full LCD frame boundary, not a DMA-segment interrupt or READY byte.
    if (playback.stage == WAIT_FULL_FRAME) return complete_frame();
    if (playback.stage == ACCEPT_AFTER_CROP) {
        if (playback.request != 0 && !playback.stop) return validate_request(true);
        if ((playback.flags & CLOCK) != 0) restore_scene();
        else playback.stage = SUBMIT_FOOTER;
        return BETA_PROFILE_MORE;
    }
    if (!restoring()) {
        if (playback.request != 0) return validate_request(false);
        if (playback.stop && playback.stage != VALIDATE_TAIL) {
            if ((playback.flags & VISIBLE) == 0) return finish();
            restore_scene();
            return BETA_PROFILE_MORE;
        }
    }
    switch (playback.stage) {
    case VALIDATE_TAIL: return validate_tail();
    case VALIDATE_CARD:
    case VALIDATE_FINAL:
    case VALIDATE_OLD_CROP: return validate_frame();
    case SEEK_CARD: return seek_card();
    case SUBMIT_BLANK:
    case SUBMIT_CARD:
    case SUBMIT_FINAL:
    case SUBMIT_SCENE:
    case SUBMIT_FOOTER:
    case SUBMIT_CLEAR:
    case SUBMIT_OLD_CROP: return submit();
    case HOLD: {
        if ((playback.flags & VISIBLE) == 0) return BETA_PROFILE_FINISHED;
        if ((playback.flags & CLEARED) != 0) {
            restore_scene();
            return BETA_PROFILE_MORE;
        }
        const uint32_t elapsed = beta_rgb_tick_time() - playback.epoch;
        if (elapsed >= playback.duration) {
            playback.stop = 1;
            return BETA_PROFILE_MORE;
        }
        if (elapsed < playback.next_ms) return BETA_PROFILE_WAIT;
        playback.seek_ms = (uint16_t)elapsed;
        playback.lower = playback.frame;
        playback.upper_or_flight = playback.count;
        playback.stage = SEEK_CARD;
        return BETA_PROFILE_MORE;
    }
    default: return fail();
    }
}
