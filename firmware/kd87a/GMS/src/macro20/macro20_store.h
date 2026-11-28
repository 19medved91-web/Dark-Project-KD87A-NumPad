#ifndef MEDVED_MACRO20_STORE_H
#define MEDVED_MACRO20_STORE_H

#include "macro20_player.h"

/* Caller supplies two disjoint banks of 64+capacity bytes. Only the callbacks
 * access storage. Reads are <=32B, writes are whole configured pages, erases
 * are aligned. BUSY write/erase callbacks are retried with the SAME buffer and
 * offset until terminal; the platform owns that in-flight operation. A read
 * returning BUSY must not retain its destination. No callback may re-enter.
 *
 * request() is an IRQ-safe RAM mailbox, with one producer and one foreground
 * step() consumer on a single core. It performs no I/O or can_write callback.
 * A queued mutation returns BUSY until processed. An exact replay then returns
 * its terminal status without repeating it. INFO does not consume the mailbox.
 * Only request() may interrupt step(); all accessors and player reads are FG.
 */
enum {
    MM20_STORE_METADATA_BYTES = 400,
    MM20_STORE_PREFIX_BYTES = 464,
    MM20_STORE_BANK_HEADER_BYTES = 64,
    MM20_STORE_OK = 0,
    MM20_STORE_FORMAT = 1,
    MM20_STORE_BUSY = 4,
    MM20_STORE_CONFLICT = 8,
    MM20_STORE_IO = 9,
    MM20_STORE_READY_FLAG = 1,
    MM20_STORE_BUSY_FLAG = 2
};

typedef struct { uint8_t bytes[MM20_STORE_METADATA_BYTES]; } Mm20Metadata;
typedef Mm20ReadResult (*Mm20BankRead)(unsigned bank, uint32_t offset, uint8_t *data,
    unsigned count, void *context, uint32_t driver[2]);
typedef Mm20ReadResult (*Mm20BankWrite)(unsigned bank, uint32_t offset,
    const uint8_t *page, void *context, uint32_t driver[2]);
typedef Mm20ReadResult (*Mm20BankErase)(unsigned bank, uint32_t offset,
    void *context, uint32_t driver[2]);

typedef struct {
    uint32_t map_id, capacity;
    unsigned key_count, page_bytes, erase_bytes;
    bool allow_fn;
    const uint8_t *forbidden;    /* Optional 12B bitmap of unbindable positions. */
    const uint8_t *fn_forbidden; /* Optional additional 12B bitmap for Fn chords. */
    Mm20BankRead read;
    Mm20BankWrite write;
    Mm20BankErase erase;
    bool (*can_write)(void *context); /* FG-only, no I/O; player+physical idle. */
} Mm20StoreConfig;

typedef struct { uint32_t generation, total, crc, meta_crc; } Mm20BankRecord;

/* Fixed control storage, separate from the caller's 400B metadata. Target
 * budget <=368B with 32-bit pointers; no dynamic allocation or payload buffer.
 * Fields are private except driver[2], which the callbacks may own. */
typedef struct {
    const Mm20StoreConfig *config;
    Mm20Metadata *metadata;
    void *context;
    uint32_t driver[2];
    Mm20BankRecord banks[2];
    uint8_t page[64], cache[32];
    volatile uint8_t request[32];
    Mm20Snapshot balance;
    volatile uint32_t revision, total, accepted;
    uint32_t payload_crc, active_meta_crc;
    volatile uint32_t save_total;
    uint32_t expected_crc;
    uint32_t running_crc, meta_running, erase_offset, erase_end, write_offset;
    uint32_t load_offset;
    volatile uint32_t cache_offset, cache_revision;
    uint32_t body_end, duration;
    uint16_t body_events, body_index;
    volatile uint8_t phase, ready, last_error, request_length, request_pending;
    volatile uint8_t command_status, abort_requested, abort_done;
    volatile uint8_t clear_requested;
    uint8_t active_bank, target_bank, scan_bank, attempted, valid_banks, load_purpose;
    uint8_t page_used, verify_offset, header_offset;
    volatile uint8_t request_cursor;
    uint8_t operation_started;
    uint8_t clear_active, commit_uncertain, abort_error;
    volatile uint8_t cache_count, cache_valid, read_pending, read_error;
} Mm20Store;

/* Initializes a bounded boot scan; call step() until ready or terminal error.
 * Invalid/no banks yield an empty ready revision0. Equal-generation differing
 * committed banks fail closed with CONFLICT. No full body boot scan is made. */
bool mm20_store_init(Mm20Store *store, const Mm20StoreConfig *config,
                      Mm20Metadata *metadata, void *context);
void mm20_store_step(Mm20Store *store);
/* Idempotent IRQ-safe flag only. The same transaction engine persists a
 * minimal empty464B library. It waits for any prior commit to resolve. A
 * durable success is !clear_busy && ready && error==0; errors never imply
 * a successful clear. A normal wire ABORT cannot cancel this reset request. */
void mm20_store_request_clear(Mm20Store *store);
bool mm20_store_clear_busy(const Mm20Store *store);

/* Commands: 4B INFO/COMMIT/ABORT; BEGIN16 {1,1,0,0,rev,total,crc};
 * DATA8+8..24 {1,2,0,0,offset,data}; READ8 {1,4,0,0,offset}.
 * Replies are always32B. INFO p0 is always0 for a valid INFO, with error in
 * stateword bits8..15. READ uses {status,1,4,count,offset,data[24]}.
 * Before final header programming, ABORT drains a pending payload operation
 * and reloads old metadata. Once header programming starts it cannot promise
 * rollback: ABORT waits for terminal commit/readback and INFO reports its rev.
 * COMMIT success is returned only after all pages and the final header verify.
 */
unsigned mm20_store_request(Mm20Store *store, const uint8_t *request, unsigned length,
                            uint8_t reply[32]);

bool mm20_store_ready(const Mm20Store *store);
bool mm20_store_busy(const Mm20Store *store);
bool mm20_store_needs_step(const Mm20Store *store);
uint32_t mm20_store_revision(const Mm20Store *store);
uint32_t mm20_store_total(const Mm20Store *store);
unsigned mm20_store_error(const Mm20Store *store);
unsigned mm20_store_phase(const Mm20Store *store);
/* These getters are metadata-only. Offset is relative to the payload (not
 * the bank header); add no further rebasing when passing it to read_active. */
bool mm20_store_body(const Mm20Store *store, unsigned slot,
                      uint32_t *body_offset, uint32_t *body_bytes);
const uint8_t *mm20_store_binding(const Mm20Store *store, unsigned slot);
Mm20ReadResult mm20_store_read_active(Mm20Store *store, uint32_t offset,
                                      uint8_t *data, unsigned count);

#endif
