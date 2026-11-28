#include "macro20_player.h"

#include <limits.h>

enum {
    PHASE_IDLE,
    PHASE_HEADER,
    PHASE_EVENT,
    PHASE_COPY,
    PHASE_DELAY,
    PHASE_RELEASE
};

static uint32_t read32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 |
           (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}

static bool valid_usage(unsigned usage)
{
    return (usage >= 4u && usage <= 0x77u) ||
           (usage >= 0xE0u && usage <= 0xE7u) ||
           (usage >= 0xB0u && usage <= 0xCFu) ||
           (usage >= 0xA8u && usage <= 0xAAu);
}

bool mm20_validate_header(const uint8_t header[MM20_HEADER_BYTES],
                          uint32_t body_bytes, uint16_t *event_count)
{
    if (header == 0 || event_count == 0) return false;
    const unsigned words = (unsigned)header[0] | (unsigned)header[1] << 8;
    if ((words & 1u) != 0 || body_bytes != 8u + (uint32_t)words * 4u) return false;
    for (unsigned i = 2; i < MM20_HEADER_BYTES; ++i) if (header[i] != 0) return false;
    *event_count = (uint16_t)(words / 2u);
    return true;
}

bool mm20_validate_event(const uint8_t event[MM20_EVENT_BYTES], uint32_t *duration_ms)
{
    if (event == 0 || duration_ms == 0 || *duration_ms > MM20_MAX_DURATION_MS ||
        event[0] != 0 || event[1] != 0 || (event[3] & 0x0Fu) != 0) return false;
    const unsigned kind = event[3] & 0x70u;
    const bool down = (event[3] & 0x80u) != 0;
    if (kind == 0) {
        if (event[2] != 0 || down) return false;
    } else if (kind == 0x10u) {
        if (event[2] == 0 || event[2] > 0x1Fu) return false;
    } else if (kind == 0x20u) {
        if (event[2] == 0 || down) return false;
    } else if (kind == 0x30u) {
        if (!valid_usage(event[2])) return false;
    } else return false;
    const uint32_t delay = read32(event + 4);
    if (delay > MM20_MAX_DURATION_MS - *duration_ms) return false;
    *duration_ms += delay;
    return true;
}

static bool valid_request(const Mm20Request *request)
{
    return request != 0 && request->slot < MM20_SLOTS && request->mode <= 4u &&
           request->repeat != 0 && request->body_bytes >= MM20_HEADER_BYTES &&
           request->body_bytes <= 8u + UINT32_C(65534) * 4u &&
           (request->body_bytes & 7u) == 0 &&
           request->body_offset <= UINT32_MAX - request->body_bytes;
}

static bool same_owner(const Mm20Request *request, uint32_t owner, unsigned slot)
{
    return request->owner == owner && request->slot == slot;
}

static bool same_step_run(const Mm20Request *a, const Mm20Request *b)
{
    return a->mode == 4u && b->mode == 4u && same_owner(a, b->owner, b->slot) &&
           a->body_offset == b->body_offset && a->body_bytes == b->body_bytes;
}

static void add_credit(uint16_t *credits)
{
    if (*credits != UINT16_MAX) ++*credits;
}

static unsigned held_kinds(const Mm20Snapshot *output)
{
    unsigned kinds = output->modifiers != 0 ? MM20_KEYBOARD : 0;
    for (unsigned i = 0; i < MM20_KEY_BYTES; ++i)
        if (output->keys[i] != 0) kinds |= MM20_KEYBOARD | MM20_NKRO;
    if (output->consumer != 0) kinds |= MM20_CONSUMER;
    if (output->system != 0) kinds |= MM20_SYSTEM;
    if (output->mouse != 0 || output->wheel != 0) kinds |= MM20_MOUSE;
    return kinds;
}

static void clear_holds(Mm20Snapshot *output)
{
    for (unsigned i = 0; i < MM20_KEY_BYTES; ++i) output->keys[i] = 0;
    output->modifiers = output->system = output->mouse = 0;
    output->consumer = 0;
    output->consumer_code = 0;
    output->wheel = 0;
}

static void begin_release(Mm20Player *player)
{
    if (player->phase == PHASE_RELEASE) return;
    const unsigned kinds = held_kinds(&player->output) | player->output.pending_kinds;
    clear_holds(&player->output);
    if (kinds == 0) {
        player->phase = PHASE_IDLE;
        return;
    }
    /* Ordinary changes reserve the last generation for this final release.
     * Once exhausted, only an actual USB reset may reuse generation numbers. */
    if (player->output.generation != UINT32_MAX) ++player->output.generation;
    player->output.pending_kinds = (uint8_t)kinds;
    player->phase = PHASE_RELEASE;
}

static bool activate(Mm20Player *player, const Mm20Request *request,
                      bool released, uint16_t credits, uint32_t now)
{
    if (player->output.generation >= UINT32_MAX - 1u) {
        player->error = MM20_ERROR_GENERATION;
        player->phase = PHASE_IDLE;
        return false;
    }
    player->current = *request;
    player->released = (uint8_t)released;
    player->credits = credits;
    player->cycles = player->event_count = player->event_index = 0;
    player->cycle_duration = player->post_delay = 0;
    player->wait_started = now;
    player->error = MM20_ERROR_NONE;
    player->phase = PHASE_HEADER;
    return true;
}

void mm20_init(Mm20Player *player)
{
    unsigned char *bytes = (unsigned char *)player;
    for (unsigned i = 0; i < sizeof(*player); ++i) bytes[i] = 0;
    player->output.generation = 1;
}

bool mm20_start(Mm20Player *player, const Mm20Request *request, uint32_t now)
{
    if (player == 0 || !valid_request(request) || player->cancel_requested != 0) return false;
    if (player->phase != PHASE_IDLE && player->phase != PHASE_RELEASE) {
        if (player->current.mode == 2u && request->mode == 2u &&
            same_owner(&player->current, request->owner, request->slot)) {
            player->queued_valid = 0;
            begin_release(player);
            return true;
        }
        if (same_step_run(&player->current, request)) {
            add_credit(&player->credits);
            return true;
        }
    }
    if (player->queued_valid != 0) {
        if (player->queued.mode == 2u && request->mode == 2u &&
            same_owner(&player->queued, request->owner, request->slot)) {
            player->queued_valid = 0;
            return true;
        }
        if (same_step_run(&player->queued, request)) {
            add_credit(&player->queued_credits);
            return true;
        }
    }
    if (player->phase == PHASE_IDLE && player->output.pending_kinds == 0) {
        player->queued_valid = 0;
        return activate(player, request, false, request->mode == 4u ? 1u : 0u, now);
    }
    player->queued = *request;
    player->queued_valid = 1;
    player->queued_released = 0;
    player->queued_credits = request->mode == 4u ? 1u : 0u;
    begin_release(player);
    return true;
}

bool mm20_release(Mm20Player *player, uint32_t owner, unsigned slot)
{
    if (player == 0 || slot >= MM20_SLOTS) return false;
    if (player->queued_valid != 0 && same_owner(&player->queued, owner, slot)) {
        if (player->queued.mode == 3u) player->queued_released = 1;
        else if (player->queued.mode == 4u) add_credit(&player->queued_credits);
        return true;
    }
    if (player->phase == PHASE_IDLE || player->phase == PHASE_RELEASE ||
        !same_owner(&player->current, owner, slot)) return false;
    if (player->current.mode == 3u) player->released = 1;
    else if (player->current.mode == 4u) add_credit(&player->credits);
    return true;
}

void mm20_request_cancel(Mm20Player *player)
{
    player->cancel_requested = 1;
}

void mm20_cancel_owner_mask(Mm20Player *player, uint32_t mask, uint32_t value)
{
    if (player == 0 || (value & ~mask) != 0) return;
    if (player->queued_valid != 0 && (player->queued.owner & mask) == value)
        player->queued_valid = 0;
    if (player->phase != PHASE_IDLE && (player->current.owner & mask) == value)
        begin_release(player);
}

void mm20_reset_usb(Mm20Player *player)
{
    mm20_init(player);
}

bool mm20_player_active(const Mm20Player *player)
{
    return player != 0 && (player->phase != PHASE_IDLE || player->queued_valid != 0 ||
        player->cancel_requested != 0 || player->output.pending_kinds != 0);
}

static Mm20Status status(const Mm20Player *player)
{
    if (player->error != MM20_ERROR_NONE) return MM20_FAILED;
    if (player->phase == PHASE_IDLE) return MM20_IDLE;
    if (player->phase == PHASE_COPY || player->phase == PHASE_RELEASE ||
        player->phase == PHASE_DELAY) return MM20_WAITING;
    return MM20_RUNNING;
}

static Mm20Status fail(Mm20Player *player, Mm20Error error)
{
    player->error = (uint8_t)error;
    player->queued_valid = 0;
    begin_release(player);
    return MM20_FAILED;
}

static bool publish_byte(Mm20Player *player, uint8_t *value, unsigned mask,
                          bool down, unsigned kinds)
{
    const uint8_t next = (uint8_t)(down ? *value | mask : *value & ~mask);
    if (next == *value) return true;
    if (player->output.generation >= UINT32_MAX - 1u) return false;
    *value = next;
    ++player->output.generation;
    player->output.pending_kinds = (uint8_t)kinds;
    return true;
}

static bool apply_event(Mm20Player *player, const uint8_t event[MM20_EVENT_BYTES])
{
    const unsigned kind = event[3] & 0x70u;
    const unsigned operand = event[2];
    const bool down = (event[3] & 0x80u) != 0;
    if (kind == 0) return true;
    if (kind == 0x10u)
        return publish_byte(player, &player->output.mouse, operand, down, MM20_MOUSE);
    if (kind == 0x20u) {
        if (player->output.generation >= UINT32_MAX - 1u) return false;
        /* Avoid an implementation-defined unsigned-to-int8 conversion. */
        player->output.wheel = operand <= 127u ? (int8_t)operand : (int8_t)((int)operand - 256);
        ++player->output.generation;
        player->output.pending_kinds = MM20_MOUSE;
        return true;
    }
    if (operand >= 0xE0u)
        return publish_byte(player, &player->output.modifiers, 1u << (operand - 0xE0u),
                             down, MM20_KEYBOARD);
    if (operand >= 0xB0u) {
        const uint32_t bit = UINT32_C(1) << (operand - 0xB0u);
        const uint32_t next = down ? player->output.consumer | bit : player->output.consumer & ~bit;
        unsigned code = player->output.consumer_code;
        if (down) code = operand;
        else if (code == operand) {
            code = 0;
            for (unsigned i = 0; i < 32u; ++i)
                if ((next & (UINT32_C(1) << i)) != 0) { code = 0xB0u + i; break; }
        }
        if (next == player->output.consumer && code == player->output.consumer_code) return true;
        if (player->output.generation >= UINT32_MAX - 1u) return false;
        player->output.consumer = next;
        player->output.consumer_code = (uint8_t)code;
        ++player->output.generation;
        player->output.pending_kinds = MM20_CONSUMER;
        return true;
    }
    if (operand >= 0xA8u)
        return publish_byte(player, &player->output.system, 1u << (operand - 0xA8u),
                             down, MM20_SYSTEM);
    return publish_byte(player, &player->output.keys[operand / 8u], 1u << (operand & 7u),
                         down, MM20_KEYBOARD | MM20_NKRO);
}

static void finish_cycle(Mm20Player *player)
{
    if (player->cycles != UINT16_MAX) ++player->cycles;
    const unsigned mode = player->current.mode;
    if (mode == 0u || (mode == 1u && player->cycles >= player->current.repeat) ||
        (mode == 3u && player->released != 0 && player->cycles >= player->current.repeat)) {
        begin_release(player);
        return;
    }
    player->event_index = 0;
    player->cycle_duration = 0;
    player->phase = PHASE_EVENT;
}

Mm20Status mm20_step(Mm20Player *player, uint32_t now, Mm20Read read, void *context)
{
    if (player == 0) return MM20_FAILED;
    if (player->cancel_requested != 0) {
        player->cancel_requested = 0;
        player->queued_valid = 0;
        begin_release(player);
        return status(player);
    }
    if (player->phase == PHASE_RELEASE) {
        if (player->output.pending_kinds != 0) return status(player);
        player->phase = PHASE_IDLE;
    }
    if (player->phase == PHASE_IDLE) {
        if (player->queued_valid == 0) return status(player);
        player->queued_valid = 0;
        if (!activate(player, &player->queued, player->queued_released != 0,
                       player->queued_credits, now)) return status(player);
    }
    if (player->phase == PHASE_COPY) {
        if (player->output.pending_kinds != 0) return status(player);
        player->wait_started = now;
        player->phase = PHASE_DELAY;
    }
    if (player->phase == PHASE_DELAY) {
        if ((uint32_t)(now - player->wait_started) < player->post_delay) return status(player);
        if (player->event_index == player->event_count) finish_cycle(player);
        else player->phase = PHASE_EVENT;
        if (player->phase != PHASE_EVENT) return status(player);
    }
    if (read == 0) return fail(player, MM20_ERROR_IO);
    uint8_t buffer[MM20_EVENT_BYTES];
    if (player->phase == PHASE_HEADER) {
        const Mm20ReadResult result = read(player->current.body_offset, buffer, sizeof(buffer), context);
        if (result == MM20_READ_BUSY) return MM20_WAITING;
        if (result != MM20_READ_OK) return fail(player, MM20_ERROR_IO);
        if (!mm20_validate_header(buffer, player->current.body_bytes, &player->event_count))
            return fail(player, MM20_ERROR_BODY);
        if (player->event_count == 0) begin_release(player);
        else player->phase = PHASE_EVENT;
        return status(player);
    }
    if (player->phase != PHASE_EVENT) return fail(player, MM20_ERROR_BODY);
    if (player->current.mode == 4u && player->credits == 0) return MM20_WAITING;
    if (player->event_index >= player->event_count) return fail(player, MM20_ERROR_BODY);
    const uint32_t offset = MM20_HEADER_BYTES + (uint32_t)player->event_index * MM20_EVENT_BYTES;
    if (offset > player->current.body_bytes - MM20_EVENT_BYTES) return fail(player, MM20_ERROR_BODY);
    const Mm20ReadResult result = read(player->current.body_offset + offset, buffer, sizeof(buffer), context);
    if (result == MM20_READ_BUSY) return MM20_WAITING;
    if (result != MM20_READ_OK) return fail(player, MM20_ERROR_IO);
    uint32_t duration = player->cycle_duration;
    if (!mm20_validate_event(buffer, &duration)) return fail(player, MM20_ERROR_BODY);
    if (!apply_event(player, buffer)) return fail(player, MM20_ERROR_GENERATION);
    player->cycle_duration = duration;
    player->post_delay = read32(buffer + 4);
    ++player->event_index;
    if (player->current.mode == 4u) --player->credits;
    if (player->output.pending_kinds != 0) player->phase = PHASE_COPY;
    else {
        player->wait_started = now;
        player->phase = PHASE_DELAY;
    }
    return status(player);
}

void mm20_accepted(Mm20Player *player, unsigned kinds, uint32_t generation)
{
    if (player == 0 || generation != player->output.generation) return;
    const unsigned matched = kinds & player->output.pending_kinds & MM20_ALL_KINDS;
    if ((matched & MM20_MOUSE) != 0) player->output.wheel = 0;
    player->output.pending_kinds &= (uint8_t)~matched;
}

void mm20_snapshot(const Mm20Player *player, Mm20Snapshot *snapshot)
{
    *snapshot = player->output;
}
