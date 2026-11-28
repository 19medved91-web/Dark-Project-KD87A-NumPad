#ifndef MEDVED_MACRO20_PLAYER_H
#define MEDVED_MACRO20_PLAYER_H

#include <stdbool.h>
#include <stdint.h>

/* Portable foreground player. No USB, trigger discovery, storage ownership,
 * allocation, timer or physical-key state lives here. An adapter must keep the
 * selected body immutable and CRC-validated until its run has ended.
 *
 * Body: LE16 word count, six zero bytes, then word_count / 2 events of 8 bytes.
 * The count must be even; body_bytes must equal 8 + word_count * 4. An empty
 * body is a safe no-op. Each event is {0, 0, operand, kind | down_bit,
 * LE32 post_delay_ms}. Kinds are 00 wait, 10 mouse buttons, 20 signed wheel,
 * 30 usage; bit 80 is make. All other bits are zero. Wait requires operand=0
 * and no make bit; wheel requires a nonzero int8 operand and no make bit.
 * Post delays, including the last one, total at most 10000 ms per cycle.
 * Validate every event before committing a body; the player also checks each
 * event on read, but does not scan the entire body before its first output.
 */
enum {
    MM20_SLOTS = 20,
    MM20_MAX_DURATION_MS = 10000,
    MM20_HEADER_BYTES = 8,
    MM20_EVENT_BYTES = 8,
    MM20_KEY_BYTES = 15, /* HID usages 00..77; 00..03 are never emitted. */
    MM20_KEYBOARD = 1,
    MM20_NKRO = 2,
    MM20_CONSUMER = 4,
    MM20_SYSTEM = 8,
    MM20_MOUSE = 16,
    MM20_ALL_KINDS = 31
};

typedef enum {
    MM20_READ_OK = 0,
    MM20_READ_BUSY = 1,
    MM20_READ_ERROR = 2
} Mm20ReadResult;

/* Each call reads exactly 8 bytes; never called from an interrupt. BUSY means
 * no event was consumed. The callback must not change the player recursively. */
typedef Mm20ReadResult (*Mm20Read)(uint32_t offset, uint8_t *buffer,
                                  unsigned count, void *context);

typedef enum {
    MM20_ERROR_NONE,
    MM20_ERROR_BODY,
    MM20_ERROR_IO,
    MM20_ERROR_GENERATION
} Mm20Error;

typedef enum {
    MM20_IDLE,
    MM20_RUNNING,
    MM20_WAITING,
    MM20_FAILED
} Mm20Status;

typedef struct {
    uint32_t body_offset;
    uint32_t body_bytes;
    uint32_t owner; /* Adapter's latched physical/chord/Fn trigger identity. */
    uint8_t slot;   /* 0..19, independent of the owner identity. */
    uint8_t mode;   /* 0 once, 1 repeat, 2 toggle, 3 while held, 4 edge step. */
    uint8_t repeat; /* 1..255; mode 3 completes at least this many cycles. */
} Mm20Request;

typedef struct {
    uint32_t consumer; /* Bits 0..31 correspond to native usages B0..CF. */
    uint32_t generation;
    uint8_t keys[MM20_KEY_BYTES];
    uint8_t modifiers; /* HID E0..E7. */
    uint8_t system;    /* Bits 0..2 correspond to native usages A8..AA. */
    uint8_t mouse;     /* Held button mask 1F. */
    int8_t wheel;      /* Relative pulse; consumed only by a matching copy. */
    uint8_t pending_kinds;
    uint8_t consumer_code; /* Last make B0..CF, or lowest held code on its break. */
} Mm20Snapshot;

/* Caller-owned fixed state. Treat fields as private except for reading error.
 * All APIs are foreground-only, except request_cancel(), which writes one
 * volatile byte and never changes output immediately. */
typedef struct {
    Mm20Snapshot output;
    Mm20Request current, queued;
    uint32_t wait_started, post_delay, cycle_duration;
    uint16_t event_count, event_index, cycles, credits, queued_credits;
    uint8_t phase, error, released, queued_valid, queued_released;
    volatile uint8_t cancel_requested;
} Mm20Player;

bool mm20_validate_header(const uint8_t header[MM20_HEADER_BYTES],
                          uint32_t body_bytes, uint16_t *event_count);
/* Start with *duration_ms=0. On failure it is unchanged. */
bool mm20_validate_event(const uint8_t event[MM20_EVENT_BYTES],
                         uint32_t *duration_ms);

void mm20_init(Mm20Player *player);
/* Latest replacement wins. Its output starts only after the preceding
 * macro-only release has been copied. Same-owner/slot mode 2 toggles off;
 * same-body mode 4 make adds one step credit rather than resetting its index.
 * A pending cancellation wins over a concurrent new foreground start. */
bool mm20_start(Mm20Player *player, const Mm20Request *request, uint32_t now);
/* Only the matching latched owner AND slot can release a run or its queued
 * replacement. Mode 3 requests end after the minimum complete cycles; mode 4
 * break adds a step credit. Other modes ignore the break. */
bool mm20_release(Mm20Player *player, uint32_t owner, unsigned slot);
void mm20_request_cancel(Mm20Player *player);
/* Foreground domain cancellation: match (owner & mask) == value. Drop only a
 * matching queued run; release only a matching current run. Other domains'
 * current/queued requests are preserved. value must contain no bits outside
 * mask. This does not override a previously requested global cancellation. */
void mm20_cancel_owner_mask(Mm20Player *player, uint32_t mask, uint32_t value);
/* Only for an actual disconnected/reset USB transport: no release receipt is
 * required, and the adapter must discard all receipts from the old session. */
void mm20_reset_usb(Mm20Player *player);
bool mm20_player_active(const Mm20Player *player);
/* At most one 8-byte read and one event per call; no catch-up/read busy loops.
 * Even when FAILED, the adapter must drain output.pending_kinds. A post delay
 * starts at the first step observing all matching copies accepted; USB BUSY
 * therefore never shortens the delivered hold time. Unsigned elapsed time
 * tolerates a uint32 millisecond-clock wrap. */
Mm20Status mm20_step(Mm20Player *player, uint32_t now, Mm20Read read,
                     void *context);
/* A receipt means that the exact composed report was COPIED into the native
 * FIFO, not host ACK. Identify report kinds, not shared endpoint numbers.
 * Stale generations and unrelated kinds are ignored. Relative wheel data must
 * not be included again after its matching MOUSE receipt. */
void mm20_accepted(Mm20Player *player, unsigned kinds, uint32_t generation);
void mm20_snapshot(const Mm20Player *player, Mm20Snapshot *snapshot);

#endif
