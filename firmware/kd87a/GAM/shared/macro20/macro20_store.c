#include "macro20_store.h"
#include <stdatomic.h>

_Static_assert(sizeof(Mm20Metadata) == 400u, "Macro metadata must remain separate and exact");
_Static_assert(sizeof(Mm20Store) <= 368u, "Macro store exceeds the caller control budget");

enum {
    S_IDLE, S_SCAN, S_LOAD, S_ERASE, S_RX, S_WRITE, S_VERIFY, S_HEADER, S_HEADER_VERIFY,
    PAYLOAD_MAGIC = 0x30324D4D,
    BANK_MAGIC = 0x3142324D
};
#define COMMIT_MARKER UINT32_C(0xA55A20C3)

static uint32_t get32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 |
           (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}
static void put32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) p[i] = (uint8_t)(value >> (i * 8u));
}
static uint32_t crc_byte(uint32_t crc, uint8_t byte)
{
    crc ^= byte;
    for (unsigned i = 0; i < 8; ++i)
        crc = (crc >> 1) ^ ((crc & 1u) != 0 ? UINT32_C(0xEDB88320) : 0);
    return crc;
}
static uint32_t crc_data(uint32_t crc, const uint8_t *p, unsigned count)
{
    for (unsigned i = 0; i < count; ++i) crc = crc_byte(crc, p[i]);
    return crc;
}
static uint32_t header_crc(const uint8_t *p)
{
    uint32_t crc = UINT32_MAX;
    for (unsigned i = 0; i < 64; ++i)
        crc = crc_byte(crc, i >= 60u ? 0xFFu : i >= 24u && i < 28u ? 0u : p[i]);
    return ~crc;
}
static bool valid_total(const Mm20Store *s, uint32_t total)
{
    return total >= MM20_STORE_PREFIX_BYTES && total <= s->config->capacity && (total & 7u) == 0;
}
static uint32_t slot_offset(const Mm20Store *s, unsigned slot)
{
    return get32(s->metadata->bytes + slot * 4u);
}
static uint32_t next_offset(const Mm20Store *s, uint32_t offset, uint32_t total)
{
    uint32_t next = total;
    for (unsigned i = 0; i < MM20_SLOTS; ++i) {
        const uint32_t value = slot_offset(s, i);
        if (value > offset && value < next) next = value;
    }
    return next;
}
static void empty_metadata(Mm20Store *s)
{
    for (unsigned i = 0; i < MM20_STORE_METADATA_BYTES; ++i) s->metadata->bytes[i] = i < 80u ? 0xFFu : 0;
}
static bool valid_metadata(const Mm20Store *s, uint32_t total)
{
    uint32_t first = total;
    for (unsigned i = 0; i < MM20_SLOTS; ++i) {
        const uint32_t offset = slot_offset(s, i);
        if (offset != UINT32_MAX) {
            if (offset < MM20_STORE_PREFIX_BYTES || offset > total - 8u || (offset & 7u) != 0) return false;
            if (offset < first) first = offset;
        }
        const uint8_t *a = s->metadata->bytes + 80u + i * 16u;
        if ((a[0] & 1u) == 0) {
            for (unsigned j = 0; j < 16; ++j) if (a[j] != 0) return false;
            continue;
        }
        if ((a[0] & ~3u) != 0 || a[1] > 4u || a[2] == 0 || a[3] != 0 || offset == UINT32_MAX ||
            ((a[0] & 2u) != 0 && !s->config->allow_fn)) return false;
        bool any = false;
        for (unsigned j = 0; j < 12; ++j) {
            const unsigned base = j * 8u;
            const unsigned usable = base >= s->config->key_count ? 0u :
                s->config->key_count - base >= 8u ? 0xFFu : (1u << (s->config->key_count - base)) - 1u;
            unsigned forbidden = s->config->forbidden != 0 ? s->config->forbidden[j] : 0;
            if ((a[0] & 2u) != 0 && s->config->fn_forbidden != 0) forbidden |= s->config->fn_forbidden[j];
            if ((a[4 + j] & (~usable | forbidden)) != 0) return false;
            any = any || a[4 + j] != 0;
        }
        if (!any) return false;
        for (unsigned other = 0; other < i; ++other) {
            const uint8_t *b = s->metadata->bytes + 80u + other * 16u;
            if ((b[0] & 1u) == 0 || (a[0] & 2u) != (b[0] & 2u)) continue;
            bool a_subset = true, b_subset = true;
            for (unsigned j = 0; j < 12; ++j) {
                if ((a[4 + j] & ~b[4 + j]) != 0) a_subset = false;
                if ((b[4 + j] & ~a[4 + j]) != 0) b_subset = false;
            }
            if (a_subset || b_subset) return false;
        }
    }
    return first == MM20_STORE_PREFIX_BYTES || (first == total && total == MM20_STORE_PREFIX_BYTES);
}
static bool payload_header_piece(const Mm20Store *s, uint32_t offset,
                                  const uint8_t p[8], uint32_t total)
{
    if (offset == 0) return get32(p) == PAYLOAD_MAGIC && p[4] == 1 && p[5] == 20 &&
        p[6] == s->config->key_count && p[7] == 16;
    if (offset == 8) return get32(p) == s->config->map_id && get32(p + 4) == total;
    if (offset == 16) return get32(p) == 64 && get32(p + 4) == 10000;
    if (offset == 24) return get32(p) == 80 && get32(p + 4) == 320;
    for (unsigned i = 0; i < 8; ++i) if (p[i] != 0) return false;
    return true;
}
static bool parse_bank_header(const Mm20Store *s, Mm20BankRecord *bank)
{
    const uint8_t *p = s->page;
    if (get32(p) != BANK_MAGIC || get32(p + 4) != 1 || get32(p + 8) == 0 ||
        !valid_total(s, get32(p + 12)) || get32(p + 60) != COMMIT_MARKER ||
        get32(p + 24) != header_crc(p)) return false;
    for (unsigned i = 28; i < 60; ++i) if (p[i] != 0) return false;
    bank->generation = get32(p + 8); bank->total = get32(p + 12);
    bank->crc = get32(p + 16); bank->meta_crc = get32(p + 20);
    return true;
}
static void build_bank_header(Mm20Store *s)
{
    for (unsigned i = 0; i < 64; ++i) s->page[i] = 0;
    put32(s->page, BANK_MAGIC); put32(s->page + 4, 1);
    put32(s->page + 8, s->revision + 1u); put32(s->page + 12, s->save_total);
    put32(s->page + 16, s->expected_crc); put32(s->page + 20, ~s->meta_running);
    put32(s->page + 60, COMMIT_MARKER); put32(s->page + 24, header_crc(s->page));
}
static void ready_empty(Mm20Store *s)
{
    empty_metadata(s);
    s->active_bank = 0xFFu;
    s->revision = s->total = s->payload_crc = s->active_meta_crc = 0;
    s->cache_valid = s->read_pending = s->read_error = 0;
    if (s->abort_requested != 0) {
        s->request_length = 0; s->abort_requested = 0; s->abort_done = 1; s->abort_error = 0;
    }
    s->ready = 1; s->phase = S_IDLE;
}
static void start_load(Mm20Store *s, unsigned bank, unsigned purpose)
{
    s->target_bank = (uint8_t)bank; s->load_purpose = (uint8_t)purpose;
    s->load_offset = 0; s->meta_running = UINT32_MAX;
    s->ready = 0; s->cache_valid = s->read_pending = s->read_error = 0;
    s->phase = S_LOAD;
}
static void choose_boot_bank(Mm20Store *s)
{
    const unsigned available = s->valid_banks & ~s->attempted;
    if (available == 0) {
        if (s->last_error == MM20_STORE_IO) { s->ready = 0; s->phase = S_IDLE; }
        else ready_empty(s);
        return;
    }
    if (available == 3u && s->banks[0].generation == s->banks[1].generation &&
        (s->banks[0].total != s->banks[1].total || s->banks[0].crc != s->banks[1].crc ||
         s->banks[0].meta_crc != s->banks[1].meta_crc)) {
        s->last_error = MM20_STORE_CONFLICT; s->ready = 0; s->phase = S_IDLE;
        return;
    }
    unsigned bank = (available & 1u) != 0 ? 0u : 1u;
    if (available == 3u && s->banks[1].generation > s->banks[0].generation) bank = 1;
    s->attempted |= (uint8_t)(1u << bank);
    start_load(s, bank, 0);
}
static void reload_old(Mm20Store *s, unsigned error)
{
    /* Close the RX mailbox before releasing its prior command. An IRQ must
     * never queue DATA into the brief transition back to old-bank metadata. */
    s->ready = 0; s->phase = S_LOAD;
    s->last_error = (uint8_t)error;
    s->command_status = (uint8_t)(error != 0 ? error : MM20_STORE_CONFLICT);
    s->request_pending = 0; s->operation_started = 0;
    if (s->clear_active != 0) {
        s->clear_active = 0;
        if (error != 0) s->clear_requested = 0;
    }
    if (s->active_bank < 2u) start_load(s, s->active_bank, 1);
    else ready_empty(s);
}
static void finish_load(Mm20Store *s)
{
    const Mm20BankRecord *bank = &s->banks[s->target_bank];
    s->active_bank = s->target_bank;
    s->revision = bank->generation; s->total = bank->total;
    s->payload_crc = bank->crc; s->active_meta_crc = bank->meta_crc;
    if (s->load_purpose == 0) s->last_error = 0;
    if (s->abort_requested != 0) {
        s->request_length = 0; s->abort_requested = 0; s->abort_done = 1; s->abort_error = 0;
    }
    s->ready = 1; s->phase = S_IDLE;
}
static void load_failed(Mm20Store *s)
{
    if (s->load_purpose == 0) choose_boot_bank(s);
    else {
        s->last_error = s->command_status = MM20_STORE_IO;
        s->ready = 0; s->phase = S_IDLE;
        s->abort_requested = 0; s->abort_done = 1; s->abort_error = MM20_STORE_IO;
        s->clear_active = s->clear_requested = 0;
    }
}

bool mm20_store_init(Mm20Store *s, const Mm20StoreConfig *config,
                      Mm20Metadata *metadata, void *context)
{
    if (s == 0 || config == 0 || metadata == 0 || config->key_count == 0 || config->key_count > 96u ||
        (config->page_bytes != 32u && config->page_bytes != 64u) ||
        (config->erase_bytes != 64u && config->erase_bytes != 4096u) ||
        config->capacity < MM20_STORE_PREFIX_BYTES || config->capacity > UINT32_MAX - 64u ||
        ((config->capacity + 64u) % config->erase_bytes) != 0 || config->read == 0 ||
        config->write == 0 || config->erase == 0 || config->can_write == 0) return false;
    volatile unsigned char *bytes = (volatile unsigned char *)s;
    for (unsigned i = 0; i < sizeof(*s); ++i) bytes[i] = 0;
    s->config = config; s->metadata = metadata; s->context = context;
    s->active_bank = 0xFFu; s->phase = S_SCAN;
    empty_metadata(s);
    return true;
}

static bool balance_byte(uint8_t *held, unsigned mask, bool down)
{
    if (!down && (mask & ~*held) != 0) return false;
    *held = (uint8_t)(down ? *held | mask : *held & ~mask);
    return true;
}
static bool balance_event(Mm20Store *s, const uint8_t p[8])
{
    if (!mm20_validate_event(p, &s->duration)) return false;
    const unsigned kind = p[3] & 0x70u, usage = p[2];
    const bool down = (p[3] & 0x80u) != 0;
    if (kind == 0 || kind == 0x20u) return true;
    if (kind == 0x10u) return balance_byte(&s->balance.mouse, usage, down);
    if (usage >= 0xE0u) return balance_byte(&s->balance.modifiers, 1u << (usage - 0xE0u), down);
    if (usage >= 0xB0u) {
        const uint32_t mask = UINT32_C(1) << (usage - 0xB0u);
        if (!down && (s->balance.consumer & mask) == 0) return false;
        if (down) s->balance.consumer |= mask; else s->balance.consumer &= ~mask;
        return true;
    }
    if (usage >= 0xA8u) return balance_byte(&s->balance.system, 1u << (usage - 0xA8u), down);
    return balance_byte(&s->balance.keys[usage / 8u], 1u << (usage & 7u), down);
}
static bool balanced(const Mm20Store *s)
{
    if (s->balance.modifiers != 0 || s->balance.consumer != 0 || s->balance.system != 0 || s->balance.mouse != 0) return false;
    for (unsigned i = 0; i < MM20_KEY_BYTES; ++i) if (s->balance.keys[i] != 0) return false;
    return true;
}
static bool parse_eight(Mm20Store *s, const uint8_t p[8])
{
    const uint32_t offset = s->accepted;
    if (offset < 64u) {
        if (!payload_header_piece(s, offset, p, s->save_total)) return false;
    } else if (offset < MM20_STORE_PREFIX_BYTES) {
        for (unsigned i = 0; i < 8; ++i) s->metadata->bytes[offset - 64u + i] = p[i];
        if (offset + 8u == MM20_STORE_PREFIX_BYTES && !valid_metadata(s, s->save_total)) return false;
    } else if (offset == s->body_end) {
        const unsigned words = (unsigned)p[0] | (unsigned)p[1] << 8;
        const uint32_t bytes = 8u + (uint32_t)words * 4u;
        const uint32_t end = next_offset(s, offset, s->save_total);
        if (bytes > s->save_total - offset || offset + bytes != end ||
            !mm20_validate_header(p, bytes, &s->body_events)) return false;
        s->body_end = end; s->body_index = 0; s->duration = 0;
        s->balance = (Mm20Snapshot){0};
    } else {
        if (offset >= s->body_end || s->body_index >= s->body_events || !balance_event(s, p)) return false;
        ++s->body_index;
        if (s->body_index == s->body_events && !balanced(s)) return false;
    }
    s->running_crc = crc_data(s->running_crc, p, 8);
    if (offset < MM20_STORE_PREFIX_BYTES) s->meta_running = crc_data(s->meta_running, p, 8);
    return true;
}
static void clear_page(Mm20Store *s)
{
    for (unsigned i = 0; i < 64; ++i) s->page[i] = 0xFFu;
    s->page_used = 0;
}
static void begin_save(Mm20Store *s, uint32_t total, uint32_t expected_crc)
{
    s->save_total = total;
    s->expected_crc = expected_crc;
    s->target_bank = s->active_bank < 2u ? (uint8_t)(s->active_bank ^ 1u) : 0;
    s->erase_offset = 0;
    s->erase_end = (64u + s->save_total + s->config->erase_bytes - 1u) / s->config->erase_bytes * s->config->erase_bytes;
    s->accepted = 0; s->running_crc = s->meta_running = UINT32_MAX;
    s->body_end = MM20_STORE_PREFIX_BYTES; s->body_events = s->body_index = 0;
    s->balance = (Mm20Snapshot){0}; s->duration = 0;
    s->last_error = 0; s->ready = 0; s->abort_done = 0;
    s->cache_valid = s->read_pending = s->read_error = 0; clear_page(s);
    s->operation_started = 0; s->command_status = MM20_STORE_BUSY;
    s->request_pending = 0; s->phase = S_ERASE;
}
static void finish_save(Mm20Store *s)
{
    Mm20BankRecord *bank = &s->banks[s->target_bank];
    bank->generation = s->revision + 1u; bank->total = s->save_total;
    bank->crc = s->expected_crc; bank->meta_crc = ~s->meta_running;
    s->valid_banks |= (uint8_t)(1u << s->target_bank);
    s->active_bank = s->target_bank;
    s->revision = bank->generation; s->total = bank->total;
    s->payload_crc = bank->crc; s->active_meta_crc = bank->meta_crc;
    s->last_error = 0; s->command_status = 0; s->request_pending = 0;
    s->cache_valid = s->read_error = 0; s->commit_uncertain = 0;
    if (s->clear_active != 0) s->clear_active = s->clear_requested = 0;
    if (s->abort_requested != 0) {
        s->request_length = 0; s->abort_requested = 0; s->abort_done = 1; s->abort_error = 0;
    }
    s->ready = 1; s->phase = S_IDLE;
}
static void unknown_commit(Mm20Store *s)
{
    s->last_error = s->command_status = MM20_STORE_IO;
    s->ready = 0; s->request_pending = 0; s->phase = S_IDLE;
    s->commit_uncertain = 1;
    if (s->abort_requested != 0) { s->abort_done = 1; s->abort_error = MM20_STORE_IO; }
    s->abort_requested = 0;
    s->clear_active = s->clear_requested = 0;
}
static void process_command(Mm20Store *s)
{
    const unsigned op = s->request[1];
    if (op == 1u) {
        if (!s->config->can_write(s->context)) return;
        s->cache_valid = s->read_pending = 0;
        atomic_signal_fence(memory_order_seq_cst);
        for (unsigned i = 0; i < 16; ++i) s->cache[i] = s->request[i];
        if (get32(s->cache + 4) != s->revision || s->revision == UINT32_MAX) {
            s->command_status = MM20_STORE_CONFLICT; s->request_pending = 0; return;
        }
        begin_save(s, get32(s->cache + 8), get32(s->cache + 12));
    } else if (op == 2u) {
        while (s->request_cursor < s->request_length) {
            uint8_t data[8];
            for (unsigned i = 0; i < 8; ++i) data[i] = s->request[s->request_cursor + i];
            if (!parse_eight(s, data)) { reload_old(s, MM20_STORE_FORMAT); return; }
            for (unsigned i = 0; i < 8; ++i) s->page[s->page_used + i] = data[i];
            s->page_used = (uint8_t)(s->page_used + 8u);
            s->accepted += 8u; s->request_cursor = (uint8_t)(s->request_cursor + 8u);
            if (s->page_used == s->config->page_bytes || s->accepted == s->save_total) {
                s->write_offset = s->accepted - s->page_used;
                s->operation_started = 0; s->phase = S_WRITE;
                break;
            }
        }
        if (s->request_cursor == s->request_length) {
            s->command_status = 0; s->request_pending = 0;
        }
    } else if (op == 3u) {
        if (!s->config->can_write(s->context)) return;
        if (s->accepted != s->save_total || s->body_end != s->save_total ||
            s->body_index != s->body_events || !balanced(s) || ~s->running_crc != s->expected_crc) {
            reload_old(s, MM20_STORE_FORMAT); return;
        }
        build_bank_header(s); s->header_offset = s->verify_offset = 0;
        s->operation_started = 0; s->phase = S_HEADER;
    }
}

static void queue_request(Mm20Store *s, const uint8_t *q, unsigned length);
static void empty_piece(const Mm20Store *s, uint32_t offset, uint8_t p[8])
{
    for (unsigned i = 0; i < 8; ++i) p[i] = offset >= 64u && offset < 144u ? 0xFFu : 0;
    if (offset == 0) {
        put32(p, PAYLOAD_MAGIC); p[4] = 1; p[5] = 20;
        p[6] = (uint8_t)s->config->key_count; p[7] = 16;
    } else if (offset == 8) { put32(p, s->config->map_id); put32(p + 4, MM20_STORE_PREFIX_BYTES); }
    else if (offset == 16) { put32(p, 64); put32(p + 4, 10000); }
    else if (offset == 24) { put32(p, 80); put32(p + 4, 320); }
}
void mm20_store_request_clear(Mm20Store *s)
{
    s->clear_requested = 1;
}
bool mm20_store_clear_busy(const Mm20Store *s)
{
    return s != 0 && (s->clear_requested != 0 || s->clear_active != 0);
}
static bool service_clear(Mm20Store *s)
{
    if (s->clear_requested != 0 && s->clear_active == 0) {
        if (s->phase == S_IDLE) {
            if (s->commit_uncertain != 0) { s->abort_requested = 1; return false; }
            if (s->ready == 0 || s->revision == UINT32_MAX) {
                s->last_error = s->revision == UINT32_MAX ? MM20_STORE_CONFLICT : MM20_STORE_IO;
                s->clear_requested = 0; return true;
            }
            if (!s->config->can_write(s->context)) return true;
            uint8_t data[8]; uint32_t crc = UINT32_MAX;
            for (unsigned offset = 0; offset < MM20_STORE_PREFIX_BYTES; offset += 8u) {
                empty_piece(s, offset, data); crc = crc_data(crc, data, 8);
            }
            s->request_length = s->request_pending = 0;
            begin_save(s, MM20_STORE_PREFIX_BYTES, ~crc);
            s->clear_active = 1;
            return true;
        }
        if (s->phase != S_SCAN && s->phase != S_LOAD && s->phase != S_HEADER && s->phase != S_HEADER_VERIFY)
            s->abort_requested = 1;
    }
    if (s->clear_active != 0 && s->phase == S_RX && s->request_pending == 0) {
        uint8_t request[32] = {1, 2, 0, 0};
        if (s->accepted < s->save_total) {
            put32(request + 4, s->accepted);
            const unsigned count = s->save_total - s->accepted >= 24u ? 24u : (unsigned)(s->save_total - s->accepted);
            for (unsigned i = 0; i < count; i += 8u) empty_piece(s, s->accepted + i, request + 8u + i);
            queue_request(s, request, 8u + count);
        } else { request[1] = 3; queue_request(s, request, 4); }
    }
    return false;
}

void mm20_store_step(Mm20Store *s)
{
    if (s == 0 || s->config == 0) return;
    if (service_clear(s)) return;
    if (s->abort_requested != 0 && s->commit_uncertain != 0) {
        s->commit_uncertain = 0; s->command_status = MM20_STORE_BUSY;
        s->phase = S_HEADER_VERIFY;
    }
    if (s->abort_requested != 0 && s->phase != S_SCAN && s->phase != S_LOAD &&
        s->phase != S_HEADER && s->phase != S_HEADER_VERIFY &&
        !((s->phase == S_WRITE || s->phase == S_ERASE) && s->operation_started != 0)) {
        reload_old(s, 0); return;
    }
    Mm20ReadResult result;
    if (s->phase == S_SCAN) {
        result = s->config->read(s->scan_bank, s->load_offset, s->page + s->load_offset,
                                 32, s->context, s->driver);
        if (result == MM20_READ_BUSY) return;
        if (result == MM20_READ_OK) {
            s->load_offset += 32u;
            if (s->load_offset < 64u) return;
            if (parse_bank_header(s, &s->banks[s->scan_bank])) s->valid_banks |= (uint8_t)(1u << s->scan_bank);
        } else s->last_error = MM20_STORE_IO;
        s->load_offset = 0;
        if (++s->scan_bank == 2u) choose_boot_bank(s);
        return;
    }
    if (s->phase == S_LOAD) {
        const Mm20BankRecord *bank = &s->banks[s->target_bank];
        const unsigned count = MM20_STORE_PREFIX_BYTES - s->load_offset >= 32u ? 32u :
            (unsigned)(MM20_STORE_PREFIX_BYTES - s->load_offset);
        result = s->config->read(s->target_bank, 64u + s->load_offset, s->cache, count, s->context, s->driver);
        if (result == MM20_READ_BUSY) return;
        if (result != MM20_READ_OK) { s->last_error = MM20_STORE_IO; load_failed(s); return; }
        for (unsigned i = 0; i < count; i += 8u) {
            const uint32_t offset = s->load_offset + i;
            if (offset < 64u) {
                if (!payload_header_piece(s, offset, s->cache + i, bank->total)) { load_failed(s); return; }
            } else for (unsigned j = 0; j < 8; ++j) s->metadata->bytes[offset - 64u + j] = s->cache[i + j];
        }
        s->meta_running = crc_data(s->meta_running, s->cache, count); s->load_offset += count;
        if (s->load_offset == MM20_STORE_PREFIX_BYTES) {
            if (~s->meta_running != bank->meta_crc || !valid_metadata(s, bank->total)) load_failed(s);
            else finish_load(s);
        }
        return;
    }
    if (s->phase == S_ERASE) {
        s->operation_started = 1;
        result = s->config->erase(s->target_bank, s->erase_offset, s->context, s->driver);
        if (result == MM20_READ_BUSY) return;
        s->operation_started = 0;
        if (result != MM20_READ_OK) { reload_old(s, MM20_STORE_IO); return; }
        if (s->abort_requested != 0) { reload_old(s, 0); return; }
        s->erase_offset += s->config->erase_bytes;
        if (s->erase_offset == s->erase_end) { s->phase = S_RX; s->command_status = 0; }
        return;
    }
    if (s->phase == S_WRITE || s->phase == S_HEADER) {
        const bool header = s->phase == S_HEADER;
        const uint32_t offset = header ? s->header_offset : 64u + s->write_offset;
        const uint8_t *page = header ? s->page + s->header_offset : s->page;
        s->operation_started = 1;
        result = s->config->write(s->target_bank, offset, page, s->context, s->driver);
        if (result == MM20_READ_BUSY) return;
        s->operation_started = 0;
        if (!header && result != MM20_READ_OK) { reload_old(s, MM20_STORE_IO); return; }
        /* A header delivery error may still have programmed its commit page.
         * Its mandatory readback, not delivery status, decides publication. */
        s->verify_offset = 0; s->phase = header ? S_HEADER_VERIFY : S_VERIFY;
        return;
    }
    if (s->phase == S_VERIFY || s->phase == S_HEADER_VERIFY) {
        const bool header = s->phase == S_HEADER_VERIFY;
        const unsigned count = s->config->page_bytes - s->verify_offset >= 32u ? 32u :
            s->config->page_bytes - s->verify_offset;
        const uint32_t offset = header ? s->header_offset : 64u + s->write_offset;
        const uint8_t *expected = s->page + (header ? s->header_offset : 0u) + s->verify_offset;
        result = s->config->read(s->target_bank, offset + s->verify_offset, s->cache, count, s->context, s->driver);
        if (result == MM20_READ_BUSY) return;
        if (result != MM20_READ_OK) {
            if (header) unknown_commit(s); else reload_old(s, MM20_STORE_IO);
            return;
        }
        for (unsigned i = 0; i < count; ++i)
            if (s->cache[i] != expected[i]) { reload_old(s, MM20_STORE_IO); return; }
        s->verify_offset = (uint8_t)(s->verify_offset + count);
        if (s->verify_offset < s->config->page_bytes) return;
        if (header) {
            s->header_offset = (uint8_t)(s->header_offset + s->config->page_bytes);
            if (s->header_offset == 64u) finish_save(s);
            else s->phase = S_HEADER;
        } else { clear_page(s); s->phase = S_RX; }
        return;
    }
    if (s->request_pending != 0 && (s->phase == S_IDLE || s->phase == S_RX)) {
        process_command(s);
        if (s->phase != S_IDLE || s->read_pending == 0) return;
    }
    if (s->phase == S_IDLE && s->read_pending != 0) {
        const unsigned count = s->total - s->cache_offset >= 24u ? 24u : (unsigned)(s->total - s->cache_offset);
        result = count == 0 ? MM20_READ_OK : s->config->read(s->active_bank, 64u + s->cache_offset,
            s->cache, count, s->context, s->driver);
        if (result == MM20_READ_BUSY) return;
        s->read_error = result == MM20_READ_OK ? 0 : MM20_STORE_IO;
        s->cache_count = (uint8_t)count; s->cache_revision = s->revision;
        atomic_signal_fence(memory_order_seq_cst);
        s->cache_valid = result == MM20_READ_OK ? 1 : 0; s->read_pending = 0;
    }
}

bool mm20_store_ready(const Mm20Store *s) { return s != 0 && s->ready != 0 && s->phase == S_IDLE; }
bool mm20_store_busy(const Mm20Store *s)
{
    return s != 0 && (s->phase != S_IDLE || s->clear_requested != 0 || s->clear_active != 0);
}
bool mm20_store_needs_step(const Mm20Store *s)
{
    return s != 0 && (s->phase != S_IDLE || s->request_pending != 0 || s->abort_requested != 0 ||
        s->read_pending != 0 || s->clear_requested != 0 || s->clear_active != 0);
}
uint32_t mm20_store_revision(const Mm20Store *s) { return s->revision; }
uint32_t mm20_store_total(const Mm20Store *s) { return s->total; }
unsigned mm20_store_error(const Mm20Store *s) { return s->last_error; }
unsigned mm20_store_phase(const Mm20Store *s) { return s->phase; }

bool mm20_store_body(const Mm20Store *s, unsigned slot, uint32_t *offset, uint32_t *bytes)
{
    if (!mm20_store_ready(s) || slot >= MM20_SLOTS || offset == 0 || bytes == 0) return false;
    const uint32_t start = slot_offset(s, slot);
    if (start == UINT32_MAX || start < MM20_STORE_PREFIX_BYTES || start > s->total - 8u) return false;
    *offset = start; *bytes = next_offset(s, start, s->total) - start;
    return true;
}
const uint8_t *mm20_store_binding(const Mm20Store *s, unsigned slot)
{
    return mm20_store_ready(s) && slot < MM20_SLOTS ? s->metadata->bytes + 80u + slot * 16u : 0;
}
Mm20ReadResult mm20_store_read_active(Mm20Store *s, uint32_t offset, uint8_t *data, unsigned count)
{
    if (s == 0 || data == 0 || count > 32u || offset > s->total || count > s->total - offset) return MM20_READ_ERROR;
    if (!mm20_store_ready(s) || s->read_pending != 0) return MM20_READ_BUSY;
    if (count == 0) return MM20_READ_OK;
    return s->config->read(s->active_bank, 64u + offset, data, count, s->context, s->driver);
}

static void info(const Mm20Store *s, uint8_t reply[32], unsigned status_code)
{
    for (unsigned i = 0; i < 32; ++i) reply[i] = 0;
    reply[0] = (uint8_t)status_code; reply[1] = 1; reply[2] = 20;
    reply[3] = (uint8_t)s->config->key_count;
    put32(reply + 4, s->config->map_id); put32(reply + 8, s->config->capacity);
    put32(reply + 12, s->revision); put32(reply + 16, s->total); put32(reply + 20, s->accepted);
    const uint32_t flags = (mm20_store_ready(s) ? MM20_STORE_READY_FLAG : 0u) |
        (mm20_store_busy(s) ? MM20_STORE_BUSY_FLAG : 0u) | (uint32_t)s->last_error << 8;
    put32(reply + 24, flags); reply[28] = 0x10; reply[29] = 0x27; reply[30] = 1; reply[31] = 16;
}
static bool same_request(const Mm20Store *s, const uint8_t *q, unsigned length)
{
    if (length != s->request_length) return false;
    for (unsigned i = 0; i < length; ++i) if (s->request[i] != q[i]) return false;
    return true;
}
static void queue_request(Mm20Store *s, const uint8_t *q, unsigned length)
{
    for (unsigned i = 0; i < length; ++i) s->request[i] = q[i];
    s->request_length = (uint8_t)length; s->request_cursor = q[1] == 2u ? 8u : 0u;
    if (q[1] == 1u) s->abort_done = 0;
    s->command_status = MM20_STORE_BUSY; s->request_pending = 1;
}
unsigned mm20_store_request(Mm20Store *s, const uint8_t *q, unsigned length, uint8_t reply[32])
{
    if (s == 0 || s->config == 0 || q == 0 || reply == 0) return 0;
    unsigned result = MM20_STORE_FORMAT;
    if (length < 4u || length > 32u || q[0] != 1 || q[2] != 0 || q[3] != 0) {
        info(s, reply, result); return 32;
    }
    const unsigned op = q[1];
    if (op == 0u && length == 4u) { info(s, reply, 0); return 32; }
    if (op == 4u && length == 8u) {
        for (unsigned i = 0; i < 32; ++i) reply[i] = 0;
        reply[1] = 1; reply[2] = 4;
        const uint32_t offset = get32(q + 4); put32(reply + 4, offset);
        if (!mm20_store_ready(s)) result = MM20_STORE_BUSY;
        else if (offset > s->total) result = MM20_STORE_FORMAT;
        else if (s->cache_valid != 0 && s->cache_offset == offset && s->cache_revision == s->revision) {
            atomic_signal_fence(memory_order_seq_cst);
            reply[3] = s->cache_count;
            for (unsigned i = 0; i < s->cache_count; ++i) reply[8 + i] = s->cache[i];
            result = 0;
        } else if (s->read_pending != 0) result = MM20_STORE_BUSY;
        else if (s->read_error != 0 && s->cache_offset == offset) { result = s->read_error; s->read_error = 0; }
        else {
            s->cache_offset = offset; s->cache_valid = s->read_error = 0; s->read_pending = 1;
            result = MM20_STORE_BUSY;
        }
        reply[0] = (uint8_t)result; return 32;
    }
    if (op == 5u && length == 4u) {
        if (mm20_store_clear_busy(s) || s->phase == S_SCAN || (s->phase == S_LOAD && s->load_purpose == 0)) result = MM20_STORE_BUSY;
        else if (s->abort_done != 0) {
            result = s->abort_error;
            if (result != 0) s->abort_done = 0;
            else s->request_length = 0;
        } else if (s->phase == S_IDLE && s->request_pending == 0 && s->ready != 0) {
            s->request_length = 0; result = 0;
        }
        else if (s->phase == S_IDLE && s->ready == 0 && s->active_bank >= 2u && s->commit_uncertain == 0) result = MM20_STORE_IO;
        else { s->abort_requested = 1; result = MM20_STORE_BUSY; }
        info(s, reply, result); return 32;
    }
    if ((op == 1u && length != 16u) || (op == 2u &&
        (length < 16u || ((length - 8u) & 7u) != 0)) || (op == 3u && length != 4u) || op < 1u || op > 3u) {
        info(s, reply, result); return 32;
    }
    if (mm20_store_clear_busy(s)) result = MM20_STORE_BUSY;
    else if (same_request(s, q, length)) result = s->request_pending != 0 ? MM20_STORE_BUSY : s->command_status;
    else if (s->request_pending != 0 || s->abort_requested != 0) result = MM20_STORE_BUSY;
    else if (op == 1u) {
        if (!mm20_store_ready(s)) result = MM20_STORE_BUSY;
        else if (get32(q + 4) != s->revision || s->revision == UINT32_MAX) result = MM20_STORE_CONFLICT;
        else if (!valid_total(s, get32(q + 8))) result = MM20_STORE_FORMAT;
        else { queue_request(s, q, length); result = MM20_STORE_BUSY; }
    } else if (s->phase != S_RX) result = mm20_store_busy(s) ? MM20_STORE_BUSY :
        s->last_error != 0 ? s->last_error : MM20_STORE_CONFLICT;
    else if (op == 2u) {
        const uint32_t offset = get32(q + 4), count = length - 8u;
        if (offset != s->accepted) result = MM20_STORE_CONFLICT;
        else if (offset > s->save_total || count > s->save_total - offset) result = MM20_STORE_FORMAT;
        else { queue_request(s, q, length); result = MM20_STORE_BUSY; }
    } else if (s->accepted != s->save_total) result = MM20_STORE_FORMAT;
    else { queue_request(s, q, length); result = MM20_STORE_BUSY; }
    info(s, reply, result); return 32;
}
