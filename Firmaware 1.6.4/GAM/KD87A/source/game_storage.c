#include "game_storage.h"
#include "game_tile.h"
#include "crc32.h"
#include "external_layout.h"
#include "kd_runtime_support.h"
#include "nor_task.h"
#include "sram_layout.h"

#define GAME_OWNER UINT32_C(0x31474B44)
#define GAME_COMMITTED UINT32_C(0x31444E45)

enum {
    IDLE, INSPECT, BLANK, ERASE, OWN, RECEIVE, WRITE, VERIFY, SEAL_CODE, COMMIT,
    SAVE_DATA, SAVE_SEAL, FAILED,
    SCANNED = 1u, INSTALLED = 2u, SAVING = 8u,
    SAVE_OK = 16u, SAVE_ERROR = 32u,
    HEADER_BYTES = BETA_GAME_HEADER_BYTES, REPORT_BYTES = 32, READ_RETRIES = 600, MAX_STATE = BETA_GAME_SAVE_BYTES,
    CORE_BYTES = HEADER_BYTES + BETA_GAME_ARENA_BYTES,
    SECTOR_DATA = BETA_GAME_ASSET_SECTOR_DATA,
    MAX_PACKAGE = CORE_BYTES + BETA_GAME_ASSET_BYTES,
    CODE_CRC_ADDRESS = BETA_NOR_GAME_END - 16,
    OWNER_ADDRESS = BETA_NOR_GAME_END - 8, COMMIT_ADDRESS = BETA_NOR_GAME_END - 4,
    SECTOR_BITS = 10, SECTOR_MASK = (1u << SECTOR_BITS) - 1u,
    STATE_BYTES_BITS = 7, STATE_BYTES_MASK = (1u << STATE_BYTES_BITS) - 1u,
    OK = 0, FORMAT = 1, STALE = 2, RANGE = 3, BUSY = 4,
};

typedef struct {
    uint32_t crc;
    uint32_t total : 21, phase : 4, flags : 6, wide : 1;
    uint32_t accepted : 21, waits : 10;
    // Transfer cursor is phase-specific. Keep IRQ cancellation in its own
    // byte so cursor or phase updates cannot overwrite a concurrent abort.
    uint16_t cursor_low;
    uint8_t cursor_high, cancelled;
} GameStorage;

#define transfer (*(volatile GameStorage *)(uintptr_t)BETA_WINDOWS_LAMPS_END)
_Static_assert(sizeof(GameStorage) == 16 && sizeof(GameStorage) <= FN_WIRE_ADDRESS - BETA_WINDOWS_LAMPS_END,
               "Game transfer exceeds its 16-byte workspace");
_Static_assert(MAX_PACKAGE < (1u << 21) && BETA_GAME_ASSET_SECTORS < (1u << 10) &&
               READ_RETRIES < (1u << 10) && FAILED < (1u << 4) && MAX_STATE <= STATE_BYTES_MASK,
               "Game package exceeds the transfer fields");
_Static_assert(((BETA_GAME_ASSET_BYTES - 1u) / BETA_NOR_SECTOR_BYTES) *
               (BETA_NOR_SECTOR_BYTES - SECTOR_DATA) + BETA_NOR_SECTOR_BYTES - 1u < 2u * SECTOR_DATA,
               "Asset sector mapping requires at most one carry");
_Static_assert(BETA_NOR_GAME_START + CORE_BYTES <= CODE_CRC_ADDRESS,
               "Game code overlaps its commit record");

static unsigned u16(const uint8_t *p) { return (unsigned)p[0] | (unsigned)p[1] << 8; }
static unsigned u24(const uint8_t *p) { return u16(p) | (unsigned)p[2] << 16; }
static uint32_t u32(const uint8_t *p) { return u16(p) | (uint32_t)u16(p + 2) << 16; }

static unsigned transfer_cursor(void)
{
    return transfer.cursor_low | (unsigned)transfer.cursor_high << 16;
}

static void set_transfer_cursor(unsigned cursor)
{
    transfer.cursor_low = (uint16_t)cursor;
    transfer.cursor_high = (uint8_t)(cursor >> 16);
}

static unsigned package_span(unsigned offset, uint32_t *address)
{
    if (offset < CORE_BYTES) {
        *address = BETA_NOR_GAME_START + offset;
        return CORE_BYTES - offset;
    }
    offset -= CORE_BYTES;
    // Each sector reserves its final eight bytes. At this package size the
    // reserved bytes can move an offset into at most one extra sector.
    unsigned sector = offset / BETA_NOR_SECTOR_BYTES;
    unsigned within = offset % BETA_NOR_SECTOR_BYTES + sector * (BETA_NOR_SECTOR_BYTES - SECTOR_DATA);
    if (within >= SECTOR_DATA) {
        ++sector;
        within -= SECTOR_DATA;
    }
    *address = BETA_NOR_GAME_SAVE_END + sector * BETA_NOR_SECTOR_BYTES + within;
    return SECTOR_DATA - within;
}

static uint32_t save_seal(const uint8_t *p, unsigned count)
{
    // Erased bytes can never represent a committed save.
    return ~beta_crc32_update(UINT32_MAX, p, count) & UINT32_C(0x7FFFFFFF);
}

static unsigned checked_header(const uint8_t *p, unsigned total)
{
    const uint32_t flags = u32(p + 20), assets = flags >> 8;
    const unsigned format = flags & 255u;
    if (u32(p) != UINT32_C(0x4756444D) || u32(p + 4) != UINT32_C(0x31454D41) ||
        (flags != BETA_GAME_LEGACY && ((format < BETA_GAME_BANKED || format > BETA_GAME_PREPARED) ||
                                     assets == 0 || assets > (format == BETA_GAME_PREPARED ?
                                         BETA_GAME_ASSET_BYTES : UINT16_MAX - CORE_BYTES))) ||
        u32(p + 28) != ~beta_crc32_update(UINT32_MAX, p, 28)) return 0;
    const uint32_t bytes = u32(p + 8);
    const unsigned state_bytes = u16(p + 12);
    if (bytes < 2 || bytes > BETA_GAME_ARENA_BYTES || state_bytes == 0 || state_bytes > MAX_STATE ||
        (total != 0 && total != (assets ? CORE_BYTES + assets : HEADER_BYTES + bytes))) return 0;
    if (assets) {
        if (bytes % BETA_GAME_BANK_RECORD_BYTES != 0 ||
            bytes / BETA_GAME_BANK_RECORD_BYTES > BETA_GAME_MAX_BANKS) return 0;
    } else if (((bytes + 3u) & ~3u) + state_bytes > BETA_GAME_ARENA_BYTES) return 0;
    for (unsigned pos = 14; pos <= 18; pos += 2) {
        const unsigned entry = u16(p + pos);
        if (assets ? entry >= bytes / BETA_GAME_BANK_RECORD_BYTES :
            (entry & 1u) != 0 || entry >= bytes - 1u) return 0;
    }
    return (unsigned)bytes;
}

void beta_game_storage_init(void)
{
    transfer.phase = IDLE;
    transfer.flags = 0;
    transfer.total = 0;
    transfer.accepted = 0;
    transfer.cancelled = 0;
}

bool beta_game_storage_busy(void)
{
    return transfer.phase != IDLE && transfer.phase != FAILED;
}

static void stop(unsigned phase)
{
    if (transfer.flags & SAVING) {
        transfer.flags = (uint8_t)((transfer.flags & ~SAVING) |
                                   (phase == IDLE ? SAVE_OK : SAVE_ERROR));
        transfer.phase = IDLE;
        return;
    }
    transfer.total = 0;
    if (phase == FAILED) transfer.accepted = 0;
    transfer.phase = (uint8_t)phase;
}

void beta_game_storage_abort(void)
{
    if (beta_game_storage_busy() && !(transfer.flags & SAVING)) transfer.cancelled = 1;
}

__attribute__((minsize)) static bool read_completed(BetaNorResult result)
{
    if (result == BETA_NOR_OK) {
        transfer.waits = 0;
        return true;
    }
    if (result != BETA_NOR_BUSY || ++transfer.waits >= READ_RETRIES) stop(FAILED);
    return false;
}

static bool read_progress(uint32_t address, uint8_t *out, unsigned count)
{
    return read_completed(beta_external_read_chunk(address, out, count));
}

static bool blank_progress(uint32_t address, bool *erased)
{
    const BetaNorResult result = beta_external_game_claim();
    if (result != BETA_NOR_OK) return read_completed(result);
    const BetaNorResult checked = beta_nor_check_erased(address, BETA_NOR_GAME_BLANK_BYTES, erased, false);
    beta_nor_release();
    return read_completed(checked);
}

__attribute__((minsize)) void beta_game_storage_step(const uint8_t *staged)
{
    const unsigned phase = transfer.phase;
    const bool saving = (transfer.flags & SAVING) != 0;
    const unsigned cursor = transfer_cursor();
    const unsigned sector = saving ? 0u : cursor & SECTOR_MASK;
    const uint32_t base = saving ? BETA_NOR_GAME_END : sector == 0 ? BETA_NOR_GAME_START :
        BETA_NOR_GAME_SAVE_END + (sector - 1u) * BETA_NOR_SECTOR_BYTES;
    const uint32_t owner_address = base + BETA_NOR_SECTOR_BYTES - 8u;
    if (!saving && transfer.cancelled && phase != ERASE && phase != OWN &&
        phase != WRITE && phase != SEAL_CODE && phase != COMMIT) {
        stop(IDLE);
        return;
    }
    BetaNorResult result;
    uint8_t data[BETA_NOR_TRANSFER_BYTES];
    switch (phase) {
    case INSPECT: {
        if (!read_progress(owner_address, data, 8)) return;
        const uint32_t owner = u32(data);
        if (!saving && sector == 0) transfer.flags = (uint8_t)(SCANNED |
            (owner == GAME_OWNER && u32(data + 4) == GAME_COMMITTED ? INSTALLED : 0));
        if (!saving && transfer.total == 0) stop(IDLE);
        else if (owner == GAME_OWNER) transfer.phase = ERASE;
        else if (owner == UINT32_MAX && u32(data + 4) == UINT32_MAX) {
            set_transfer_cursor(sector);
            transfer.phase = BLANK;
        } else stop(FAILED);
        return;
    }
    case BLANK: {
        const unsigned index = cursor >> SECTOR_BITS;
        bool erased;
        if (!blank_progress(base + index * BETA_NOR_GAME_BLANK_BYTES, &erased)) return;
        if (!erased) { stop(FAILED); return; }
        if (index + 1u == BETA_NOR_SECTOR_BYTES / BETA_NOR_GAME_BLANK_BYTES) transfer.phase = OWN;
        else set_transfer_cursor(cursor + (1u << SECTOR_BITS));
        return;
    }
    case ERASE:
        if (!saving) transfer.flags &= (uint8_t)~INSTALLED;
        result = beta_nor_task_erase_game_owned(base);
        if (result == BETA_NOR_OK) transfer.phase = OWN;
        else if (result != BETA_NOR_BUSY) stop(FAILED);
        return;
    case OWN: {
        const uint32_t owner = GAME_OWNER;
        result = beta_nor_task_program(owner_address, (const uint8_t *)&owner, sizeof(owner));
        if (result == BETA_NOR_OK) {
            if (!saving && transfer.cancelled) stop(IDLE);
            else if (!saving && transfer.total > CORE_BYTES + sector * SECTOR_DATA) {
                set_transfer_cursor(sector + 1u);
                transfer.phase = INSPECT;
            } else {
                // The first post-preparation WRITE sets its own cursor. Keep
                // the sector progress valid until the IRQ can see RECEIVE.
                if (saving) set_transfer_cursor(0);
                transfer.phase = saving ? SAVE_DATA : RECEIVE;
            }
        } else if (result != BETA_NOR_BUSY) stop(FAILED);
        return;
    }
    case WRITE: {
        const unsigned written = cursor & 31u;
        const unsigned pending = cursor >> 5;
        const unsigned offset = transfer.accepted + written;
        uint32_t address;
        const unsigned available = package_span(offset, &address);
        unsigned count = BETA_NOR_PAGE_BYTES - (address & (BETA_NOR_PAGE_BYTES - 1u));
        const unsigned remaining = pending - written;
        if (count > remaining) count = remaining;
        if (count > available) count = available;
        result = beta_nor_task_program_game_data(address, staged + written, count);
        if (result == BETA_NOR_OK) {
            if (transfer.cancelled) { stop(IDLE); return; }
            if (count == remaining) {
                transfer.accepted += pending;
                transfer.phase = RECEIVE;
            } else set_transfer_cursor(cursor + count);
        } else if (result != BETA_NOR_BUSY) stop(FAILED);
        return;
    }
    case VERIFY:
        if (cursor < transfer.total) {
            uint32_t address;
            const unsigned available = package_span(cursor, &address);
            unsigned count = transfer.total - cursor;
            if (count > sizeof(data)) count = sizeof(data);
            if (count > available) count = available;
            if (!read_progress(address, data, count)) return;
            transfer.crc = beta_crc32_update(transfer.crc, data, count);
            set_transfer_cursor(cursor + count);
            if (cursor + count == CORE_BYTES && cursor + count < transfer.total) transfer.phase = SEAL_CODE;
            return;
        }
        if (!read_progress(BETA_NOR_GAME_START, data, HEADER_BYTES)) return;
        if (checked_header(data, transfer.total) == 0 || u32(data + 24) != ~transfer.crc) {
            stop(FAILED);
            return;
        }
        transfer.phase = COMMIT;
        return;
    case SEAL_CODE: {
        // Save the resident code checksum before extending the running CRC
        // over all assets. The install commit follows the aggregate check.
        const uint32_t code_crc[2] = {~transfer.crc, transfer.crc};
        result = beta_nor_task_program(CODE_CRC_ADDRESS, (const uint8_t *)code_crc, sizeof(code_crc));
        if (result == BETA_NOR_OK) {
            if (transfer.cancelled) stop(IDLE);
            else transfer.phase = VERIFY;
        } else if (result != BETA_NOR_BUSY) stop(FAILED);
        return;
    }
    case COMMIT: {
        const uint32_t commit = GAME_COMMITTED;
        result = beta_nor_task_program(COMMIT_ADDRESS, (const uint8_t *)&commit, sizeof(commit));
        if (result == BETA_NOR_OK) {
            transfer.flags |= INSTALLED;
            stop(IDLE);
        } else if (result != BETA_NOR_BUSY) stop(FAILED);
        return;
    }
    case SAVE_DATA: {
        const unsigned end = (transfer.total & STATE_BYTES_MASK) + 4u;
        unsigned count = end - cursor;
        if (count > BETA_NOR_TRANSFER_BYTES) count = BETA_NOR_TRANSFER_BYTES;
        result = beta_nor_task_program(base + cursor, staged + cursor, count);
        if (result == BETA_NOR_OK) {
            set_transfer_cursor(cursor + count);
            if (cursor + count == end) transfer.phase = SAVE_SEAL;
        } else if (result != BETA_NOR_BUSY) stop(FAILED);
        return;
    }
    case SAVE_SEAL: {
        const uint32_t seal = save_seal(staged, cursor);
        result = beta_nor_task_program(base + cursor, (const uint8_t *)&seal, sizeof(seal));
        if (result != BETA_NOR_BUSY) stop(result == BETA_NOR_OK ? IDLE : FAILED);
        return;
    }
    default:
        return;
    }
}

unsigned beta_game_storage_request(const uint8_t *body, unsigned size, uint8_t *reply,
                                   unsigned *length, uint8_t *staged, bool available)
{
    if (size < 2 || size > REPORT_BYTES || (body[0] != 1 && body[0] != 2)) return FORMAT;
    const bool wide = body[0] == 2;
    const unsigned prefix = wide ? 5u : 4u;
    switch (body[1]) {
    case 0:
        if (size != 2) return FORMAT;
        if (transfer.phase == IDLE && (transfer.flags & SCANNED) == 0 && available) {
            transfer.waits = 0;
            transfer.cancelled = 0;
            set_transfer_cursor(0);
            transfer.phase = INSPECT;
        }
        break;
    case 1: {
        if (size != prefix) return FORMAT;
        if (!available || beta_game_storage_busy()) return BUSY;
        const unsigned total = wide ? u24(body + 2) : u16(body + 2);
        if (total < HEADER_BYTES + 2 || total > (wide ? MAX_PACKAGE : UINT16_MAX)) return RANGE;
        transfer.wide = wide;
        transfer.total = total;
        transfer.accepted = 0;
        transfer.cancelled = 0;
        set_transfer_cursor(0);
        transfer.waits = 0;
        transfer.phase = INSPECT;
        break;
    }
    case 2:
        if (size <= prefix) return FORMAT;
        if (transfer.phase != RECEIVE) return BUSY;
        if (wide != transfer.wide) return FORMAT;
        if ((wide ? u24(body + 2) : u16(body + 2)) != transfer.accepted ||
            size - prefix > transfer.total - transfer.accepted)
            return RANGE;
        for (unsigned i = prefix; i < size; ++i) staged[i - prefix] = body[i];
        set_transfer_cursor((size - prefix) << 5);
        transfer.phase = WRITE;
        break;
    case 3:
        if (size != 2) return FORMAT;
        if (transfer.phase != RECEIVE) return BUSY;
        if (wide != transfer.wide) return FORMAT;
        if (transfer.accepted != transfer.total) return STALE;
        set_transfer_cursor(HEADER_BYTES);
        transfer.crc = UINT32_MAX;
        transfer.phase = VERIFY;
        break;
    case 4:
        if (size != 2) return FORMAT;
        if (beta_game_storage_busy() && transfer.total && wide != transfer.wide) return FORMAT;
        beta_game_storage_abort();
        break;
    case 5: /* Read-only capability for tiled packages. */
    case 6: /* Read-only preparation progress. */
        if (size != 2) return FORMAT;
        break;
    default:
        return FORMAT;
    }
    const unsigned phase = transfer.phase;
    const unsigned accepted = transfer.accepted;
    const unsigned legacy_accepted = accepted > UINT16_MAX ? 0u : accepted;
    reply[1] = body[0];
    reply[2] = phase == IDLE ? 0 : phase == FAILED ? 3 : phase == RECEIVE ? 2 : 1;
    reply[3] = (transfer.flags & INSTALLED) != 0;
    reply[4] = (uint8_t)(wide ? accepted : legacy_accepted);
    reply[5] = (uint8_t)((wide ? accepted : legacy_accepted) >> 8);
    *length = 6;
    if (wide) {
        reply[6] = (uint8_t)(accepted >> 16);
        *length = 7;
        if (body[1] == 5) {
            reply[7] = (uint8_t)MAX_PACKAGE;
            reply[8] = (uint8_t)(MAX_PACKAGE >> 8);
            reply[9] = (uint8_t)(MAX_PACKAGE >> 16);
            *length = 10;
        }
    }
    if (body[1] == 6) {
        unsigned progress = 0;
        if (transfer.total && !(transfer.flags & SAVING)) {
            if (phase >= RECEIVE && phase <= COMMIT) progress = 100;
            else if (phase >= INSPECT && phase <= OWN) {
                const unsigned bytes = transfer.total;
                const unsigned tail = bytes > CORE_BYTES ? bytes - CORE_BYTES : 0;
                const unsigned estimate = (tail + BETA_NOR_SECTOR_BYTES - 1u) / BETA_NOR_SECTOR_BYTES;
                const unsigned sectors = 1u + estimate + (tail > estimate * SECTOR_DATA);
                kd_divmod32 result;
                (void)kd_divide_u32((transfer_cursor() & SECTOR_MASK) * 100u, sectors, &result);
                progress = result.quotient;
            }
        }
        reply[(*length)++] = (uint8_t)progress;
    }
    return OK;
}

static BetaNorResult game_read_ready(void)
{
    const BetaNorResult result = beta_external_game_claim();
    if (result == BETA_NOR_OK) beta_nor_release();
    return result;
}

static BetaNorResult read_assets_owned(unsigned offset, uint8_t *out, unsigned count)
{
    BetaNorResult result = BETA_NOR_OK;
    while (count) {
        uint32_t address;
        const unsigned available = package_span(CORE_BYTES + offset, &address);
        const unsigned size = count > available ? available : count;
        result = beta_nor_read_game_assets(address, out, size);
        if (result != BETA_NOR_OK) break;
        out += size;
        offset += size;
        count -= size;
    }
    return result;
}

static bool asset_range(uint32_t offset, const uint8_t *out, unsigned count)
{
    const unsigned assets = transfer.accepted;
    return out && count && offset < assets && count <= assets - offset && !beta_game_storage_busy();
}

bool beta_game_read_assets_owned(uint32_t offset, uint8_t *out, unsigned count)
{
    return asset_range(offset, out, count) && read_assets_owned(offset, out, count) == BETA_NOR_OK;
}

BetaNorResult beta_game_load(void *arena, uint16_t *entry_offsets, void **state, uint8_t *format,
                           uint8_t *draw_prepare)
{
    uint8_t header[HEADER_BYTES];
    if (beta_game_storage_busy()) return BETA_NOR_BUSY;
    const BetaNorResult result = game_read_ready();
    if (result != BETA_NOR_OK) return result;
    if (!beta_external_boot_read(CODE_CRC_ADDRESS, header, 16)) return BETA_NOR_IO;
    if (u32(header + 8) != GAME_OWNER || u32(header + 12) != GAME_COMMITTED) return BETA_NOR_RANGE;
    const uint32_t code_crc = u32(header), code_crc_inverse = u32(header + 4);
    if (!beta_external_boot_read(BETA_NOR_GAME_START, header, sizeof(header))) return BETA_NOR_IO;
    const unsigned bytes = checked_header(header, 0), assets = u32(header + 20) >> 8;
    if (bytes == 0) return BETA_NOR_RANGE;
    const unsigned code_data = assets ? BETA_GAME_ARENA_BYTES : bytes;
    if (!beta_external_boot_read(BETA_NOR_GAME_START + HEADER_BYTES, arena, code_data))
        return BETA_NOR_IO;
    const uint32_t crc = ~beta_crc32_update(UINT32_MAX, arena, code_data);
    if (assets ? code_crc != ~code_crc_inverse || code_crc != crc : u32(header + 24) != crc)
        return BETA_NOR_RANGE;
    *draw_prepare = UINT8_MAX;
    if (header[20] >= BETA_GAME_FULLSCREEN) {
        const unsigned draw = u16(header + 18);
        const uint8_t *const record = (const uint8_t *)arena + draw * BETA_GAME_BANK_RECORD_BYTES;
        const unsigned prepare = u16(record + 8);
        if (header[20] >= BETA_GAME_TILED &&
            (prepare == UINT16_MAX || u16(record + 4) > GAME_TILE_BRIDGE_BYTES)) return BETA_NOR_RANGE;
        if (prepare != UINT16_MAX) {
            if (prepare >= bytes / BETA_GAME_BANK_RECORD_BYTES || prepare == draw) return BETA_NOR_RANGE;
            *draw_prepare = (uint8_t)prepare;
        }
    }
    uint8_t *const data = (uint8_t *)arena + (assets ? BETA_GAME_ARENA_BYTES - MAX_STATE : ((bytes + 3u) & ~3u));
    const unsigned state_bytes = u16(header + 12);
    for (unsigned i = 0; i < state_bytes; ++i) data[i] = 0;
    if (assets) {
        for (unsigned i = 0; i < BETA_GAME_WORK_BYTES; ++i) data[(int)i - BETA_GAME_WORK_BYTES] = 0;
    }
    for (unsigned i = 0; i < 3; ++i) entry_offsets[i] = (uint16_t)u16(header + 14 + 2u * i);
    __asm volatile("dsb\n\tisb" ::: "memory");
    const unsigned banks = assets ? bytes / BETA_GAME_BANK_RECORD_BYTES : 0;
    transfer.total = state_bytes | (banks << STATE_BYTES_BITS);
    transfer.accepted = assets;
    transfer.crc = u32(header + 24);
    transfer.flags = SCANNED | INSTALLED;
    *state = data;
    *format = header[20];
    return BETA_NOR_OK;
}

#include "game_bank_crc.h"

static uint32_t bank_crc(const uint8_t *data, unsigned bytes)
{
    uint32_t crc = UINT32_MAX;
    for (; bytes >= 4u; data += 4u, bytes -= 4u) {
        uint32_t word;
        __builtin_memcpy(&word, __builtin_assume_aligned(data, 4), sizeof(word));
        word ^= crc;
        crc = game_bank_crc[3][word & 255u] ^ game_bank_crc[2][(word >> 8) & 255u] ^
              game_bank_crc[1][(word >> 16) & 255u] ^ game_bank_crc[0][word >> 24];
    }
    for (; bytes != 0; --bytes) crc = (crc >> 8) ^ game_bank_crc[0][(crc ^ *data++) & 255u];
    return ~crc;
}

BetaNorResult beta_game_load_bank_owned(unsigned bank, void *arena, BetaGameBank *loaded, bool full_width)
{
    if (beta_game_storage_busy()) return BETA_NOR_BUSY;
    const unsigned assets = transfer.accepted;
    const unsigned banks = transfer.total >> STATE_BYTES_BITS;
    if (assets == 0 || bank >= banks) return BETA_NOR_RANGE;
    uint8_t record[BETA_GAME_BANK_RECORD_BYTES];
    const BetaNorResult read = beta_nor_read(BETA_NOR_GAME_START + HEADER_BYTES + bank * sizeof(record),
                                            record, sizeof(record));
    if (read != BETA_NOR_OK) return read;
    const uint32_t offset = u32(record), crc = u32(record + 12);
    const unsigned bytes = u16(record + 4), entry = u16(record + 6), prepare = u16(record + 8);
    const bool valid_prepare = prepare == UINT16_MAX || (full_width ?
        prepare < banks && prepare != bank : (prepare & 1u) == 0 && prepare < bytes - 1u);
    if (bytes < 2 || bytes > BETA_GAME_BANK_BYTES || offset >= assets || bytes > assets - offset ||
        (entry & 1u) != 0 || entry >= bytes - 1u || u16(record + 10) != 0 || !valid_prepare) {
        // The directory CRC was checked at launch. Retry this read before
        // treating the record as unusable.
        return BETA_NOR_IO;
    }
    const BetaNorResult result = read_assets_owned(offset, arena, bytes);
    if (result != BETA_NOR_OK) return result;
    // A valid directory entry can still suffer a transient read error.
    if (bank_crc(arena, bytes) != crc) return BETA_NOR_IO;
    *loaded = (BetaGameBank){(uint16_t)bytes, (uint16_t)entry, (uint16_t)prepare};
    __asm volatile("dsb\n\tisb" ::: "memory");
    return BETA_NOR_OK;
}

bool beta_game_stage_save(const void *state, uint8_t *staged)
{
    const unsigned size = transfer.total & STATE_BYTES_MASK;
    if (beta_game_storage_busy() || size == 0 || size > MAX_STATE) return false;
    const uint32_t crc = transfer.crc;
    for (unsigned i = 0; i < 4; ++i) staged[i] = (uint8_t)(crc >> (8u * i));
    for (unsigned i = 0; i < size; ++i) staged[4 + i] = ((const uint8_t *)state)[i];
    transfer.waits = 0;
    transfer.flags = (uint8_t)((transfer.flags & ~(SAVE_OK | SAVE_ERROR)) | SAVING);
    transfer.phase = INSPECT;
    return true;
}

uint32_t beta_game_save_result(void)
{
    const unsigned flags = transfer.flags;
    transfer.flags = (uint8_t)(flags & ~(SAVE_OK | SAVE_ERROR));
    return (flags & SAVE_OK) != 0 ? UINT32_C(0x10000) :
           (flags & SAVE_ERROR) != 0 ? UINT32_C(0x40000) : 0;
}

bool beta_game_restore(void *state)
{
    const unsigned size = transfer.total & STATE_BYTES_MASK;
    if (beta_game_storage_busy() || size == 0 || size > MAX_STATE) return false;
    uint8_t record[MAX_STATE + 8];
    if (game_read_ready() != BETA_NOR_OK ||
        !beta_external_boot_read(BETA_NOR_GAME_END, record, size + 8) ||
        u32(record) != transfer.crc || u32(record + size + 4) != save_seal(record, size + 4)) return false;
    for (unsigned i = 0; i < size; ++i) ((uint8_t *)state)[i] = record[4 + i];
    return true;
}
