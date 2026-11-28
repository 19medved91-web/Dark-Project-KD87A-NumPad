#include <stddef.h>
#include "crc32.h"
#include "device_ram.h"
#include "nor_bus.h"
#include "nor_clear.h"
#include "rgb_storage.h"
#include "external_layout.h"
#include "fn_bindings.h"
#include "fn_matrix_map.h"
#include "fn_state.h"
#include "rgb_control.h"
#include "rgb_engine.h"
#include "windows_lighting.h"
#include "lamp_usb.h"
#include "lcd_assets.h"
#include "lcd_theme.h"
#include "key_remap.h"
#include "macro_kd.h"
#include "calculator.h"
#include "game_runtime.h"
#include "game_storage.h"

#define RAM8(address) (*(volatile uint8_t *)(uintptr_t)(address))
#define RAM32(address) (*(volatile uint32_t *)(uintptr_t)(address))
#define STOCK(address, type) ((type)(uintptr_t)((address) | 1u))

typedef void (*StockAction)(void);
typedef void (*FifoRead)(unsigned offset);
typedef void (*FifoWrite)(unsigned offset, uint32_t word);
typedef void (*EndpointArm)(unsigned endpoint, unsigned length);
typedef unsigned (*EndpointSend)(unsigned endpoint, const uint8_t *data, unsigned length);

enum {
    MVE_MAGIC = 0x3245564D,
    STATUS_OK = 0,
    STATUS_FORMAT = 1,
    STATUS_STALE = 2,
    STATUS_RANGE = 3,
    STATUS_BUSY = 4,
    STATUS_UNSUPPORTED = 5,
    STATUS_IO = 7,
    STATUS_PENDING = 10,
    WORK_IDLE = 0,
    WORK_SAVE = 1,
    WORK_WRITING = 2,
    WORK_SEND = 3,
    WORK_FACTORY_SAVE = 4,
    WORK_ASSET = 5,
    WORK_THEME = 6,
    WORK_KEYMAP_RESET = 7,
    CLEAR_OPERATION = 32,
    THEME_OPERATION = 40,
    INDICATORS_OPERATION = 41,
    INDICATORS_EVENT = 0x62,
    FN_INTENT_OPERATION = 42,
    CALCULATOR_OPERATION = 44,
    GAME_OPERATION = 45,
    NOR_ID_OPERATION = 46,
    FN_INTENT_EVENT = 0x63,
    INTENT_SUBSCRIBED = 1u, INTENT_DIRTY = 2u, INTENT_EXHAUSTED = 4u,
    INDICATORS_MASK = 0x17,
    THEME_NUM_SHIFT = 5,
    THEME_NUM_MASK = 3u << THEME_NUM_SHIFT,
    SEND_TIMEOUT_TICKS = 1000,
};

typedef struct {
    volatile uint8_t work;
    volatile bool request_ready, session, feature_owned;
    uint16_t received;
    uint16_t send_ticks;
    volatile bool factory_pending;
    bool factory_writing;
    volatile bool profiles_subscribed, rgb_levels_v2;
    uint32_t generation, sequence, transaction, expected_crc, revision;
    uint32_t commit_sequence;
    uint32_t rgb_sequence, rgb_transaction;
    uint32_t intent_sequence; // Reuses the former reserved word at offset44.
    uint32_t indicator_revision;
    volatile uint8_t rgb_op;
    volatile bool profile_dirty, theme_reply_valid;
    volatile bool indicators_subscribed, indicators_dirty;
    uint8_t indicator_flags;
    uint8_t object_kind; // Former padding; request/staged offsets stay fixed.
    uint32_t request[16], reply[16], completion[16];
    uint8_t staged[FN_OBJECT_BYTES];
    uint32_t intent_first;
    int8_t intent_shift;
    uint8_t intent_low, intent_high, intent_flags;
} FnWire;

// USER-only SRAM beyond the stock stack. Initialized before use.
#define wire (*(FnWire *)(uintptr_t)FN_WIRE_ADDRESS)
_Static_assert(offsetof(FnWire, request_ready) == FN_WIRE_REQUEST_OFFSET,
               "Assembly must read the same Feature ownership flag");
_Static_assert(offsetof(FnWire, feature_owned) == FN_WIRE_SET_OWNER_OFFSET,
               "Native SET completion must use the separate transport ownership flag");
_Static_assert(BETA_THEME_RX_REPORT_END - BETA_THEME_RX_REPORT_ADDRESS == 64,
               "The separate transport report must fit the complete Feature packet");
_Static_assert(FN_WIRE_ADDRESS + sizeof(FnWire) <= BETA_FN_STORAGE_STATE_ADDRESS,
               "Fn wire overlaps the RGB engine");
_Static_assert(offsetof(FnWire, request) == 60 && offsetof(FnWire, staged) == 252 &&
               offsetof(FnWire, intent_sequence) == 44 && offsetof(FnWire, intent_first) == 436 &&
               sizeof(FnWire) == 444, "Fn intent must preserve all established wire offsets");
#define EP0_FLAGS RAM32(0x200012D4u)
#define BOOT_TOKEN UINT32_C(0x4B44000B)
#define THEME_FAST_MAGIC UINT32_C(0x3146544D)

static uint32_t get32(const uint8_t *p)
{
    return (uint32_t)p[0] | (uint32_t)p[1] << 8 |
           (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}

static void put32(uint8_t *p, uint32_t value)
{
    for (unsigned i = 0; i < 4; ++i) {
        p[i] = (uint8_t)value;
        value >>= 8;
    }
}

static uint32_t crc32(const uint8_t *data, unsigned length)
{
    return ~beta_crc32_update(UINT32_MAX, data, length);
}

static bool setup_is(uint32_t first)
{
    return RAM32(0x200012C4u) == first && RAM32(0x200012C8u) == 0x00400003u;
}

static uint32_t lock_interrupts(void)
{
    uint32_t state;
    __asm volatile("mrs %0, primask\n\tcpsid i" : "=r"(state) :: "memory");
    return state;
}

static void restore_interrupts(uint32_t state)
{
    __asm volatile("msr primask, %0" :: "r"(state) : "memory");
}

static unsigned intent_clamp(int value)
{
    return value < 0 ? 0u : value > 5 ? 5u : (unsigned)value;
}

void beta_fn_brightness_intent(unsigned command)
{
    if (command != 15 && command != 16) return;
    const uint32_t interrupts = lock_interrupts();
    if (wire.session && (wire.intent_flags & INTENT_SUBSCRIBED) != 0) {
        if (wire.intent_sequence == UINT32_MAX) {
            wire.intent_flags |= INTENT_DIRTY | INTENT_EXHAUSTED;
        } else if ((wire.intent_flags & INTENT_EXHAUSTED) == 0) {
            const int step = command == 15 ? 1 : -1;
            if ((wire.intent_flags & INTENT_DIRTY) == 0) {
                wire.intent_first = wire.intent_sequence;
                wire.intent_shift = 0; wire.intent_low = 0; wire.intent_high = 5;
            }
            ++wire.intent_sequence;
            const unsigned low = intent_clamp((int)wire.intent_low + step);
            const unsigned high = intent_clamp((int)wire.intent_high + step);
            wire.intent_shift = low == high ? 0 : (int8_t)(wire.intent_shift + step);
            wire.intent_low = (uint8_t)low; wire.intent_high = (uint8_t)high;
            wire.intent_flags |= INTENT_DIRTY;
        }
    }
    restore_interrupts(interrupts);
}

bool beta_feature_receive(void)
{
    const FifoRead read = STOCK(0x1358u, FifoRead);
    read(0);
    const uint32_t first = RAM32(0x20000034u);
    const bool medved = (first == MVE_MAGIC || first == THEME_FAST_MAGIC) && setup_is(0x03000921u);
    const bool fragment = medved && first == THEME_FAST_MAGIC;
    volatile uint32_t *target = fragment ? (volatile uint32_t *)(uintptr_t)BETA_THEME_RX_REPORT_ADDRESS :
        medved ? wire.request : (volatile uint32_t *)(uintptr_t)0x200012ECu;
    // Only theme commands can replay the prior report.
    bool identical = medved && !fragment && first == target[0] &&
        ((target[1] >> 8) & 0xFFu) == THEME_OPERATION;
    target[0] = first;
    for (unsigned i = 1; i < 16; ++i) {
        read(i * 4);
        const uint32_t word = RAM32(0x20000034u);
        if (identical && target[i] != word) identical = false;
        target[i] = word;
    }
    wire.feature_owned = medved;
    if (!fragment) {
        const bool replay = identical && wire.session &&
            ((const uint8_t *)target)[5] == THEME_OPERATION && target[2] == wire.sequence &&
            wire.reply[0] == MVE_MAGIC && ((const uint8_t *)wire.reply)[5] == (THEME_OPERATION | 0x80u) &&
            wire.reply[2] == target[2] && wire.reply[6] == target[6] &&
            wire.reply[3] == target[3] && wire.reply[4] == target[4] && wire.reply[5] == target[5];
        wire.request_ready = medved && !replay;
        wire.theme_reply_valid = replay;
    }
    if (fragment && wire.session &&
        (wire.work == WORK_IDLE || wire.work == WORK_SEND) &&
        wire.rgb_op == 0 && !beta_nor_clear_locked()) {
        // Only stage bytes here. The normal MVE2 flush validates and writes
        // the window later in the existing foreground storage worker.
        if (!beta_game_owns_buffers() && !beta_game_storage_busy())
            beta_theme_fast_push(target[1], target[2], (const uint8_t *)target + 16, target[3]);
    }
    if (!medved && beta_nor_clear_locked()) {
        const bool boot = first == 0x5A8942AAu && target[1] == 0xCC6271FFu;
        if (!boot || beta_nor_clear_active()) {
            target[0] = 0;
            return true; // Keep native vendor commands out of the maintenance window.
        }
    }
    return medved;
}

static void reply_begin(uint32_t words[16], unsigned op, uint32_t sequence, uint32_t transaction)
{
    for (unsigned i = 0; i < 16; ++i) {
        words[i] = 0;
    }
    words[0] = MVE_MAGIC;
    words[1] = 2u | ((op | 0x80u) << 8) | (1u << 16);
    words[2] = sequence;
    words[3] = BOOT_TOKEN;
    words[5] = wire.generation;
    words[6] = transaction;
}

static void reply_finish(uint32_t words[16], unsigned status, unsigned length)
{
    uint8_t *bytes = (uint8_t *)words;
    bytes[7] = (uint8_t)length;
    bytes[28] = (uint8_t)status;
    words[15] = crc32(bytes, 60);
}

static void send_feature_reply(void)
{
    const FifoWrite write = STOCK(0x1374u, FifoWrite);
    for (unsigned i = 0; i < 16; ++i) {
        write(i * 4, wire.reply[i]);
    }
    // Native EP0 IN completion must not resume an earlier descriptor stream.
    RAM32(0x2000001Cu) = 0;
    RAM32(0x2000002Cu) = 64;
    EP0_FLAGS |= 1u << 15;
    STOCK(0x12B6u, EndpointArm)(0, 64);
}

static void indicator_payload(uint8_t *p, unsigned flags, uint32_t revision)
{
    p[1] = 1;
    p[2] = (uint8_t)(flags & INDICATORS_MASK);
    put32(p + 4, revision);
}

void beta_fn_observe_indicators(void)
{
    const uint32_t interrupts = lock_interrupts();
    // Sample the actual hardware/renderer state under this same lock: a USB
    // setter may have superseded the foreground before it reached here.
    uint8_t flags = beta_rgb_indicator_flags() & INDICATORS_MASK;
    const uint8_t num = beta_kd_num_flags();
    flags |= (uint8_t)(num << THEME_NUM_SHIFT);
    const uint8_t changed = flags ^ wire.indicator_flags;
    if (changed == 0) { restore_interrupts(interrupts); return; }
    wire.indicator_flags = flags;
    if ((changed & INDICATORS_MASK) != 0) {
        if (++wire.indicator_revision == 0) wire.indicator_revision = 1;
        if (wire.indicators_subscribed) wire.indicators_dirty = true;
    }
    // These callbacks only update metadata and the bounded native job queue.
    // Keep their order atomic with the cache so an older foreground callback
    // cannot follow a newer USB callback and leave the display stale.
    if ((changed & INDICATORS_MASK) != 0) beta_theme_indicators_changed(flags & INDICATORS_MASK);
    if ((changed & THEME_NUM_MASK) != 0) beta_theme_num_changed(num);
    restore_interrupts(interrupts);
}

static bool valid_object(const uint8_t *object)
{
    if (get32(object) != (1u | (FN_SLOTS << 16)) || get32(object + 4) != FN_MAP_ID) {
        return false;
    }
    uint32_t seen = 0;
    for (unsigned slot = 0; slot < FN_SLOTS; ++slot) {
        const unsigned command = object[8 + slot * 2];
        if (object[9 + slot * 2] != 0 || command >= 32 ||
            (FN_COMMAND_MASK & (UINT32_C(1) << command)) == 0) {
            return false;
        }
        if (command != 0) {
            const uint32_t bit = UINT32_C(1) << command;
            if (slot == FN_ESC_SLOT || slot == FN_F1_SLOT || slot == FN_DEL_SLOT ||
                slot == FN_PHYSICAL_SLOT || (seen & bit) != 0) {
                return false;
            }
            seen |= bit;
        }
    }
    return true;
}

bool beta_game_start_allowed(void)
{
    return wire.work == WORK_IDLE && wire.transaction == 0 && wire.rgb_op == 0 &&
        !beta_nor_clear_locked() && !beta_game_storage_busy() && !beta_macro_storage_busy() &&
        !beta_external_provision_pending() && !beta_theme_pending() &&
        !beta_lcd_assets_pending() && beta_rgb_persistence_idle() && RAM8(0x200000C1u) == 0;
}

bool beta_game_save(const void *state)
{
    return beta_game_active() && beta_game_stage_save(state, wire.staged);
}

static __attribute__((noinline)) void game_trace_reply(uint8_t *p)
{
    const uint32_t trace = BETA_GAME_TRACE_WORD;
    uint8_t *const aligned = __builtin_assume_aligned(p, sizeof(uint32_t));
    p[1] = 2;
    p[2] = (uint8_t)beta_game_reset_flags();
    __builtin_memcpy(aligned + 4, &trace, sizeof(trace));
}

static __attribute__((noinline)) void game_stack_reply(uint8_t *p)
{
    const volatile uint32_t *const words = (const volatile uint32_t *)(uintptr_t)GMS_GAME_STACK_ADDRESS;
    const uint32_t status = words[2];
    const bool captured = status == GMS_GAME_STACK_CAPTURED || status == GMS_GAME_STACK_BOTTOM_CHANGED;
    const bool valid = captured || status == GMS_GAME_STACK_ARMED;
    put32(p + 8, valid ? words[0] : 0);
    put32(p + 12, captured ? words[1] : 0);
    put32(p + 16, valid ? status : 0);
}

static __attribute__((noinline)) unsigned nor_id_reply(unsigned size, const uint8_t *body,
                                                      uint8_t *p, unsigned *length)
{
    if (size == 1 && body[0] == 6) {
        game_trace_reply(p);
        const volatile uint32_t *const words = (const void *)(uintptr_t)GMS_GAME_CLOCK_ACTIVE_ADDRESS;
        for (unsigned i = 0; i < 3; ++i) put32(p + 8 + i * 4u, words[i]);
        *length = 20;
        return STATUS_OK;
    }
    if (size == 1 && body[0] >= 1 && body[0] <= 5) {
        const unsigned selector = body[0];
        game_trace_reply(p);
        if (selector <= 2) {
            if (selector == 2) game_stack_reply(p);
            *length = selector == 2 ? 20 : 8;
        } else {
            const bool call = selector == 3;
            const bool registers = selector == 5;
            const volatile uint32_t *const words = (const volatile uint32_t *)(uintptr_t)
                (call ? GMS_GAME_CALL_ADDRESS :
                        registers ? GMS_GAME_FAULT_REG_ADDRESS : GMS_GAME_FAULT_ADDRESS);
            const uint32_t tag = registers ?
                *(const volatile uint32_t *)(uintptr_t)GMS_GAME_FAULT_ADDRESS : words[0];
            const bool valid = call ? tag == GMS_GAME_CALL_TAG :
                tag == GMS_GAME_FAULT_FRAME_TAG || (!registers && tag == GMS_GAME_FAULT_ENTRY_TAG);
            for (unsigned i = 0; i < 6; ++i) put32(p + 8 + i * 4u, valid ? words[i] : 0);
            *length = 32;
        }
        return STATUS_OK;
    }
    if (size != 0) return STATUS_FORMAT;
    const uint32_t jedec = beta_nor_cached_jedec();
    p[1] = 1;
    *length = 8;
    if (jedec == 0) return STATUS_PENDING;
    if (jedec == 0xFFFFFFu) return STATUS_IO;
    put32(p + 2, jedec);
    return STATUS_OK;
}

static unsigned command_reply(const uint8_t *q, uint8_t *p, unsigned *length)
{
    const unsigned op = q[5], size = q[7];
    const uint32_t tx = get32(q + 24);
    const uint8_t *body = q + 28;
    if (beta_game_storage_busy() && op != GAME_OPERATION) return STATUS_BUSY;
    if ((op == CLEAR_OPERATION || op == CALCULATOR_OPERATION) && beta_game_busy())
        return STATUS_BUSY;
    const uint32_t game_alias_ops = op < 32
        ? (UINT32_C(0xFC) | 1u << 9 | 7u << 16 | 1u << 20 | 1u << 27)
        : op < 64 ? (1u << (36 - 32) | 1u << (38 - 32) | 1u << (39 - 32) |
                     1u << (THEME_OPERATION - 32) | 1u << (43 - 32)) : 0;
    if (((game_alias_ops >> (op & 31u)) & 1u) != 0 && beta_game_owns_buffers())
        return STATUS_BUSY;
    if (op == CLEAR_OPERATION) {
        if (tx != 0 || size != 4 || get32(body) > 1) return STATUS_FORMAT;
        if (body[0] != 0 && !beta_nor_clear_locked()) {
            if (wire.work != WORK_IDLE || wire.transaction != 0 || wire.rgb_op != 0 ||
                beta_macro_storage_busy() ||
                beta_nor_owned() || beta_external_provision_pending() || beta_theme_pending() ||
                beta_lcd_assets_pending() || !beta_rgb_persistence_idle() || !beta_nor_clear_start())
                return STATUS_BUSY;
            beta_calculator_end_session();
            beta_rgb_end_session();
            beta_lcd_assets_end_session();
            beta_theme_end_session();
        }
        if (!beta_nor_clear_report(p)) return STATUS_STALE;
        *length = 24;
        return STATUS_OK;
    }
    if (beta_nor_clear_locked() && op != 10) return STATUS_BUSY;
    if (op == GAME_OPERATION) {
        if (tx != 0) return STATUS_FORMAT;
        return beta_game_storage_request(body, size, p, length, wire.staged,
                                         !beta_game_busy() && beta_game_start_allowed());
    }
    if (op == CALCULATOR_OPERATION) {
        if (size == 8 && body[1] == 1 &&
            (wire.work != WORK_IDLE || wire.transaction != 0 || wire.rgb_op != 0))
            return STATUS_BUSY;
        return beta_calculator_request(tx, body, size, p, length);
    }
    if (op == 43) {
        if (tx != 0 || size < 4 || wire.work != WORK_IDLE || wire.transaction != 0 || wire.rgb_op != 0)
            return STATUS_BUSY;
        *length = 32;
        return beta_macro_request(body,size,p);
    }
    if (beta_macro_storage_busy() &&
        ((op >= 2 && op <= 7) || op == 9 || op == 16 || op == 17 || op == 18 ||
         op == 20 || op == 27 || op == 36 || op == 38 || op == 39 || op == THEME_OPERATION))
        return STATUS_BUSY;
    if (op == FN_INTENT_OPERATION) {
        if (size != 4 || tx != 0 || body[0] != 1 || body[1] != 1 || body[2] || body[3])
            return STATUS_FORMAT;
        if (wire.intent_sequence == UINT32_MAX) return STATUS_STALE;
        wire.intent_first = wire.intent_sequence;
        wire.intent_shift = 0; wire.intent_low = 0; wire.intent_high = 5;
        wire.intent_flags = INTENT_SUBSCRIBED;
        p[1] = 1; p[2] = 1; p[3] = 0; put32(p + 4, wire.intent_sequence);
        *length = 8; return STATUS_OK;
    }
    if (op == 25) {
        if (size != 4 || tx != 0 || body[0] != 1 || body[1] < 1 || body[1] > 2 ||
            body[2] != 0 || body[3] != 0) return STATUS_FORMAT;
        beta_theme_event(body[1] == 1 ? 3u : 4u);
        p[1] = 1;
        p[2] = 1;
        p[3] = 0;
        for (unsigned i = 0; i < 4; ++i) p[4 + i] = body[i];
        *length = 8;
        return STATUS_OK;
    }
    if (op == 28) {
        if (size != 4 || tx != 0 || body[0] != 1 || body[1] > 2 || body[2] != 0 || body[3] != 0)
            return STATUS_FORMAT;
        // A USB presence event only updates the existing volatile cache.
        // The normal indicator sample will repaint the LCD after it changes.
        beta_kd_num_observe(body[1]);
        if (body[1] == 1) beta_calculator_end_session();
        beta_fn_observe_indicators();
        p[1] = 1;
        p[2] = 1;
        p[3] = 0;
        put32(p + 4, get32(body));
        *length = 8;
        return STATUS_OK;
    }
    if (op == 37) {
        if (size != 0 || tx != 0) return STATUS_FORMAT;
        // Arm the session even if a foreground mutation prevents this
        // snapshot. Its completion will deliver the state without polling.
        wire.profiles_subscribed = true;
        const unsigned count = beta_rgb_profiles_state(p);
        if (count != 32) { wire.profile_dirty = true; return STATUS_BUSY; }
        wire.profile_dirty = false;
        *length = count;
        return STATUS_OK;
    }
    if (op == INDICATORS_OPERATION) {
        if (size == 0) {
            if (tx != 0) return STATUS_FORMAT;
            wire.indicators_subscribed = true;
            wire.indicators_dirty = false;
            indicator_payload(p, wire.indicator_flags, wire.indicator_revision);
            *length = 8;
            return STATUS_OK;
        }
        if (size != 4 || tx != 0 || body[0] != 1 || body[1] > 2u ||
            body[2] > 1u || body[3] > 1u ||
            (body[1] != 1u && body[2] != 0) || (body[1] != 2u && body[3] != 0))
            return STATUS_FORMAT;
        const unsigned field = body[1];
        uint32_t mask = lock_interrupts();
        if (field != 0 && (wire.work != WORK_IDLE || RAM8(0x200000C1u) != 0 ||
            !beta_fn_system_set(field, body[field + 1u] != 0))) {
            restore_interrupts(mask);
            return STATUS_BUSY;
        }
        restore_interrupts(mask);
        beta_fn_observe_indicators();
        mask = lock_interrupts();
        wire.indicators_subscribed = true;
        p[1] = 2;
        p[2] = wire.indicator_flags & INDICATORS_MASK;
        p[3] = (uint8_t)beta_fn_system_os();
        put32(p + 4, wire.indicator_revision);
        restore_interrupts(mask);
        *length = 8;
        return STATUS_OK;
    }
    if (wire.work != WORK_IDLE) {
        return op == 36 || op == 38 ? 5u : STATUS_BUSY;
    }
    if (op == 39) {
        if (size < 2 || (body[1] == 0 ? tx != 0 : tx == 0)) return STATUS_FORMAT;
        if (wire.rgb_op != 0 || (body[1] != 0 &&
            (wire.transaction != 0 || !beta_rgb_persistence_idle() ||
             beta_external_provision_pending()))) return STATUS_BUSY;
        const unsigned status = beta_lcd_assets_request(tx, body, size, p, length);
        if (body[1] == 1 && status == STATUS_PENDING) beta_calculator_end_session();
        if (*length == 0) *length = 1;
        if (status == STATUS_PENDING) {
            wire.commit_sequence = get32(q + 8);
            wire.transaction = tx;
            wire.work = WORK_ASSET;
        }
        return status;
    }
    if (op == THEME_OPERATION) {
        if (size < 4 || (body[1] == 0 ? tx != 0 : tx == 0)) return STATUS_FORMAT;
        if (body[1] != 0 && (wire.rgb_op != 0 || wire.transaction != 0 ||
            !beta_rgb_persistence_idle() || beta_external_provision_pending())) return STATUS_BUSY;
        if (body[1] == 1 && !beta_lcd_assets_ready()) return STATUS_UNSUPPORTED;
        const unsigned status = beta_theme_request(tx, body, size, p, length);
        if (body[1] == 1 && status == STATUS_PENDING) beta_calculator_end_session();
        if (*length == 0) *length = 1;
        if (status == STATUS_PENDING) {
            wire.commit_sequence = get32(q + 8);
            wire.transaction = tx;
            wire.work = WORK_THEME;
        }
        return status;
    }
    if ((op >= 2 && op <= 7) || op == 9 || op == 27 || op == 36 || op == 38) {
        if (wire.rgb_op == 36 || wire.rgb_op == 38 ||
            ((op == 36 || op == 38) && wire.rgb_op != 0)) return 5u;
        const unsigned status = beta_rgb_request(op, tx, body, size, p, length);
        if (status == STATUS_PENDING) {
            wire.rgb_sequence = get32(q + 8);
            wire.rgb_transaction = tx;
            wire.rgb_op = (uint8_t)op;
            wire.rgb_levels_v2 = op == 36 && size == 12 && body[0] == 2;
        }
        return status;
    }
    switch (op) {
    case 10:
        if (size != 0 || tx != 0) {
            return STATUS_FORMAT;
        }
        p[1] = 1; // Capabilities schema.
        p[2] = 2; // MEDVED RGB profile schema.
        p[3] = 1; // Fn schema.
        p[5] = 1; // Key addressing schema.
        p[6] = 1; // RGB addressing schema.
        p[7] = 3; // Profiles.
        p[8] = 85;
        p[10] = FN_SLOTS;
        put32(p + 12, 0x1FF);
        p[17] = 8; // Maximum profile bytes, LE16 2048.
        p[18] = FN_OBJECT_BYTES;
        put32(p + 24, 0xFFFFD667); // Includes reactive layer Cross/Ring modes (0x20).
        put32(p + 28, 0x4B520001);
        *length = 32;
        return STATUS_OK;
    case NOR_ID_OPERATION:
        return tx == 0 ? nor_id_reply(size, body, p, length) : STATUS_FORMAT;
    case 26:
        if (size != 0 || tx != 0) return STATUS_FORMAT;
        beta_windows_state(p + 1);
        *length = 17;
        return STATUS_OK;
    case 11: {
        if (tx != 0 || (size != 0 && (size != 4 || get32(body) != BETA_KEY_OBJECT_SELECTOR))) {
            return STATUS_FORMAT;
        }
        if (size == 4) {
            p[1] = 3; p[2] = FN_SLOTS; p[3] = 1;
            put32(p + 4, FN_MAP_ID);
            put32(p + 8, BETA_KEY_OBJECT_BYTES);
            put32(p + 12, beta_keymap_revision());
            p[24] = 1; p[26] = 2;
            *length = 32;
            return STATUS_OK;
        }
        const uint32_t revision = beta_fn_revision();
        p[1] = 2; // Fn object.
        p[2] = FN_SLOTS;
        put32(p + 4, FN_MAP_ID);
        put32(p + 8, FN_COMMAND_MASK);
        put32(p + 12, revision);
        p[24] = revision != 0;
        p[26] = 2; // Durable.
        *length = 32;
        return STATUS_OK;
    }
    case 16: {
        const bool keymap = size == 20 && get32(body) == BETA_KEY_OBJECT_SELECTOR;
        const unsigned bytes = keymap ? BETA_KEY_OBJECT_BYTES : FN_OBJECT_BYTES;
        const uint32_t current = keymap ? beta_keymap_revision() : beta_fn_revision();
        if (size != 20 || tx == 0 || (!keymap && get32(body) != 0x102) ||
            get32(body + 4) != FN_MAP_ID || get32(body + 8) != bytes) {
            return STATUS_FORMAT;
        }
        if (get32(body + 16) != current || current == UINT32_MAX) {
            return STATUS_STALE;
        }
        if (wire.transaction != 0) {
            return STATUS_BUSY;
        }
        wire.transaction = tx;
        wire.object_kind = keymap ? 3 : 2;
        wire.expected_crc = get32(body + 12);
        wire.revision = current;
        wire.received = 0;
        *length = 5;
        return STATUS_OK;
    }
    case 17: {
        const unsigned bytes = wire.object_kind == 3 ? BETA_KEY_OBJECT_BYTES : FN_OBJECT_BYTES;
        if (tx == 0 || tx != wire.transaction || size < 5 ||
            get32(body) != wire.received || wire.received > bytes || size - 4 > bytes - wire.received) {
            return STATUS_FORMAT;
        }
        for (unsigned i = 4; i < size; ++i) {
            wire.staged[wire.received++] = body[i];
        }
        *length = 5;
        return STATUS_OK;
    }
    case 18: {
        const bool keymap = wire.object_kind == 3;
        const unsigned bytes = keymap ? BETA_KEY_OBJECT_BYTES : FN_OBJECT_BYTES;
        const uint32_t current = keymap ? beta_keymap_revision() : beta_fn_revision();
        if (size != 0 || tx == 0 || tx != wire.transaction ||
            wire.received != bytes || wire.revision != current ||
            crc32(wire.staged, bytes) != wire.expected_crc ||
            !(keymap ? beta_keymap_valid(wire.staged) : valid_object(wire.staged))) {
            return STATUS_FORMAT;
        }
        if (!beta_fn_routes_idle() || beta_rgb_busy()) {
            return STATUS_BUSY;
        }
        if (keymap && (!beta_keymap_idle() || wire.rgb_op != 0 || !beta_rgb_persistence_idle() ||
            beta_external_provision_pending() || beta_theme_pending() || beta_lcd_assets_pending()))
            return STATUS_BUSY;
        wire.commit_sequence = get32(q + 8);
        wire.work = WORK_SAVE;
        return STATUS_PENDING;
    }
    case 19: {
        const uint32_t offset = get32(body + 4);
        const bool keymap = size == 8 && get32(body) == BETA_KEY_OBJECT_SELECTOR;
        const unsigned bytes = keymap ? BETA_KEY_OBJECT_BYTES : FN_OBJECT_BYTES;
        if (size != 8 || tx != 0 || (!keymap && get32(body) != 0x102) || offset >= bytes) {
            return STATUS_FORMAT;
        }
        unsigned amount = bytes - offset;
        if (amount > 20) {
            amount = 20;
        }
        p[1] = keymap ? 3 : 2;
        put32(p + 4, keymap ? beta_keymap_revision() : beta_fn_revision());
        put32(p + 8, offset);
        if (keymap) beta_keymap_read(offset, p + 12, amount);
        else {
            const uint8_t *object = beta_fn_object();
            for (unsigned i = 0; i < amount; ++i) p[12 + i] = object[offset + i];
        }
        *length = 12 + amount;
        return STATUS_OK;
    }
    case 20:
        if (size != 0 || tx == 0 || tx != wire.transaction) {
            return STATUS_FORMAT;
        }
        wire.transaction = 0;
        wire.received = 0;
        *length = 5;
        return STATUS_OK;
    default:
        return STATUS_UNSUPPORTED;
    }
}

bool beta_feature_get(void)
{
    if (!setup_is(0x030001A1u)) return false;
    if (!wire.request_ready) {
        if (!wire.theme_reply_valid) return false;
        // Retain the exact receipt until the next full SET or session reset.
        // Host scheduling delays must not switch this GET to the native buffer.
        send_feature_reply();
        return true;
    }
    wire.request_ready = false;
    const uint8_t *q = (const uint8_t *)wire.request;
    const unsigned op = q[5], size = q[7];
    const uint32_t seq = wire.request[2], tx = wire.request[6];
    unsigned status = STATUS_FORMAT, length = 1;
    bool valid = q[4] == 2 && q[6] == 1 && size <= 32 && op < 0x80 &&
                 crc32(q, 60) == wire.request[15];
    for (unsigned i = 28 + size; valid && i < 60; ++i) {
        valid = q[i] == 0;
    }
    // These operations use only their volatile state during a legacy vendor
    // upload. Normal session validation still runs before accepting them.
    if (valid && op != 28 && op != 37 && op != INDICATORS_OPERATION && op != FN_INTENT_OPERATION && RAM8(0x200000C1u) != 0) {
        reply_begin(wire.reply, op, seq, tx);
        status = op == 36 || op == 38 ? 5u : STATUS_BUSY;
    } else if (valid && op == 1 && size == 0 && seq == 0 && tx == 0 &&
        wire.request[3] == 0 && wire.request[4] == 0 && wire.request[5] == 0 &&
        wire.work == WORK_IDLE) {
        ++wire.generation;
        if (wire.generation == 0) {
            wire.generation = 1;
        }
        wire.session = true;
        wire.transaction = 0;
        wire.sequence = 0;
        wire.rgb_op = 0;
        wire.profiles_subscribed = false;
        wire.intent_sequence = 0; wire.intent_flags = 0;
        wire.indicators_subscribed = false;
        wire.indicators_dirty = false;
        beta_calculator_end_session();
        beta_rgb_end_session();
        beta_lcd_assets_end_session();
        beta_theme_end_session();
        beta_game_storage_abort();
        reply_begin(wire.reply, op, seq, tx);
        ((uint8_t *)wire.reply)[33] = 85;
        ((uint8_t *)wire.reply)[34] = 0xFF;
        ((uint8_t *)wire.reply)[35] = 1;
        for (unsigned profile = 0; profile < 3; ++profile) {
            put32((uint8_t *)wire.reply + 36 + profile * 4, beta_rgb_revision(profile));
        }
        ((uint8_t *)wire.reply)[56] = (uint8_t)beta_rgb_master_brightness();
        ((uint8_t *)wire.reply)[57] = (uint8_t)beta_rgb_master_speed();
        ((uint8_t *)wire.reply)[58] = 1;
        length = 32;
        status = STATUS_OK;
    } else {
        reply_begin(wire.reply, op, seq, tx);
        if (valid && wire.session && seq > wire.sequence &&
            wire.request[3] == BOOT_TOKEN && wire.request[4] == 0 &&
            wire.request[5] == wire.generation) {
            wire.sequence = seq;
            status = command_reply(q, (uint8_t *)wire.reply + 28, &length);
        }
    }
    reply_finish(wire.reply, status, length);
    wire.theme_reply_valid = (op == THEME_OPERATION || op == CLEAR_OPERATION || op == 43 ||
                             op == GAME_OPERATION) && wire.session;
    send_feature_reply();
    return true;
}

void beta_fn_transport_init(void)
{
    beta_kd_device_ram_init();
    beta_game_storage_init();
    beta_lamp_usb_reset();
    wire.work = WORK_IDLE;
    wire.factory_pending = false;
    wire.factory_writing = false;
    wire.object_kind = 2;
    wire.generation = 0;
    wire.indicator_flags = beta_rgb_indicator_flags() & INDICATORS_MASK;
    wire.indicator_revision = 1;
    beta_fn_transport_reset();
}

void beta_fn_transport_reset(void)
{
    beta_calculator_end_session();
    beta_game_storage_abort();
    beta_kd_num_observe(0);
    wire.request_ready = false;
    wire.feature_owned = false;
    wire.theme_reply_valid = false;
    wire.session = false;
    wire.profiles_subscribed = false;
    wire.intent_flags = 0;
    wire.profile_dirty = false;
    wire.indicators_subscribed = false;
    wire.indicators_dirty = false;
    wire.rgb_op = 0;
    beta_rgb_end_session();
    beta_lcd_assets_end_session();
    beta_theme_end_session();
    if (wire.work != WORK_WRITING && wire.work != WORK_FACTORY_SAVE && wire.work != WORK_ASSET && wire.work != WORK_THEME && wire.work != WORK_KEYMAP_RESET) {
        wire.work = WORK_IDLE;
        wire.transaction = 0;
    }
}

void beta_rgb_complete(unsigned status, unsigned profile, uint32_t revision, uint32_t crc)
{
    const uint32_t before = lock_interrupts();
    const unsigned op = wire.rgb_op;
    const uint32_t generation = wire.generation;
    const uint32_t sequence = wire.rgb_sequence;
    const uint32_t transaction = wire.rgb_transaction;
    const bool profiles_reply = op == 38 || (op == 36 && wire.rgb_levels_v2) ||
                                ((op == 6 || op == 7) && wire.profiles_subscribed);
    if (!wire.session || op == 0 || wire.work != WORK_IDLE) {
        restore_interrupts(before);
        return;
    }
    restore_interrupts(before);
    reply_begin(wire.completion, op, sequence, transaction);
    uint8_t *p = (uint8_t *)wire.completion + 28;
    unsigned length = status == STATUS_OK ? 5 : 1;
    if (status == STATUS_OK && profiles_reply) {
        length = beta_rgb_profiles_state(p);
        if (length != 32) { status = STATUS_IO; length = 1; }
    } else if (status == STATUS_OK && op == 36) {
        beta_rgb_levels_result(p + 1, revision);
        length = 13;
    } else if (status == STATUS_OK && op == 27) {
        beta_windows_state(p + 1);
        length = 17;
    } else if (status == STATUS_OK && op == 4) {
        p[1] = (uint8_t)profile;
        put32(p + 2, revision);
        put32(p + 6, crc);
        p[10] = 1;
        p[11] = 1;
        length = 12;
    } else if (status == STATUS_OK) {
        p[1] = 1;
        p[2] = beta_rgb_enabled();
        for (unsigned slot = 0; slot < 3; ++slot) {
            if (beta_rgb_revision(slot) != 0) {
                p[3] |= (uint8_t)(1u << slot);
            }
        }
        p[4] = (uint8_t)profile;
    }
    reply_finish(wire.completion, status, length);
    const uint32_t before_publish = lock_interrupts();
    if (wire.session && wire.generation == generation &&
        wire.rgb_op == op && wire.rgb_sequence == sequence && wire.work == WORK_IDLE) {
        wire.rgb_op = 0;
        wire.send_ticks = 0;
        wire.work = WORK_SEND;
    }
    restore_interrupts(before_publish);
}

void beta_lcd_assets_complete(unsigned status)
{
    const uint32_t generation = wire.generation;
    const uint32_t sequence = wire.commit_sequence, transaction = wire.transaction;
    reply_begin(wire.completion, 39, sequence, transaction);
    unsigned length = 1;
    if (status == STATUS_OK) {
        const uint8_t info[4] = {1, 0, 0, 0};
        unsigned count;
        if (beta_lcd_assets_request(0, info, sizeof(info), (uint8_t *)wire.completion + 28, &count) == STATUS_OK)
            length = count;
        else status = STATUS_IO;
    }
    reply_finish(wire.completion, status, length);
    const uint32_t interrupts = lock_interrupts();
    if (wire.work == WORK_ASSET) {
        wire.send_ticks = 0;
        wire.transaction = 0;
        wire.work = wire.factory_pending ? WORK_FACTORY_SAVE :
            (wire.session && wire.generation == generation ? WORK_SEND : WORK_IDLE);
        wire.factory_pending = false;
    }
    restore_interrupts(interrupts);
}

void beta_theme_complete(unsigned status)
{
    const uint32_t interrupts = lock_interrupts();
    if (wire.work == WORK_THEME) {
        reply_begin(wire.completion, THEME_OPERATION, wire.commit_sequence, wire.transaction);
        reply_finish(wire.completion, status, 1);
        wire.send_ticks = 0;
        wire.transaction = 0;
        wire.work = wire.factory_pending ? WORK_FACTORY_SAVE : wire.session ? WORK_SEND : WORK_IDLE;
        wire.factory_pending = false;
    }
    restore_interrupts(interrupts);
}

void beta_usb_bus_reset(void)
{
    beta_game_end_session();
    beta_macro_usb_reset();
    beta_lamp_usb_reset();
    beta_windows_reset();
    beta_fn_transport_reset();
    STOCK(0x1414u, StockAction)();
}

bool beta_macro_storage_allowed(void)
{
    return wire.work == WORK_IDLE && wire.transaction == 0 && wire.rgb_op == 0 &&
        !beta_game_owns_buffers() && !beta_game_storage_busy() &&
        !beta_nor_clear_locked() && !beta_external_provision_pending() &&
        !beta_theme_pending() && !beta_lcd_assets_pending() && !beta_rgb_storage_busy();
}

void beta_fn_request_factory_reset(void)
{
    if (beta_nor_clear_locked() || beta_game_busy()) return;
    const uint32_t interrupts = lock_interrupts();
    beta_fn_transport_reset();
    beta_theme_request_reset();
    if (wire.work == WORK_WRITING || wire.work == WORK_ASSET || wire.work == WORK_THEME || wire.work == WORK_KEYMAP_RESET) {
        wire.factory_pending = true;
    } else {
        wire.work = WORK_FACTORY_SAVE;
    }
    restore_interrupts(interrupts);
}

static beta_fn_storage_result submit_host_save(void)
{
    if (wire.object_kind == 3) {
        if (beta_keymap_revision() != wire.revision || !beta_keymap_idle()) return BETA_FN_STORAGE_IO;
        return beta_keymap_submit(wire.staged, wire.revision + 1u);
    }
    if (beta_fn_revision() != wire.revision || !beta_fn_routes_idle()) {
        return BETA_FN_STORAGE_IO;
    }
    if (wire.revision != 0 && !beta_fn_storage_needs_rewrite()) {
        const uint8_t *saved = beta_fn_object();
        unsigned i = 0;
        while (i < FN_OBJECT_BYTES && saved[i] == wire.staged[i]) {
            ++i;
        }
        if (i == FN_OBJECT_BYTES) {
            return BETA_FN_STORAGE_OK;
        }
    }
    return beta_fn_storage_submit(wire.staged, wire.revision + 1);
}

static void finish_fn_save(beta_fn_storage_result result)
{
    const bool ok = result == BETA_FN_STORAGE_OK;
    if (!wire.factory_writing && wire.session) {
        reply_begin(wire.completion, 18, wire.commit_sequence, wire.transaction);
        if (ok) {
            uint8_t *p = (uint8_t *)wire.completion + 28;
            p[1] = wire.object_kind == 3 ? 3 : 2;
            put32(p + 4, wire.object_kind == 3 ? beta_keymap_revision() : beta_fn_revision());
            put32(p + 8, wire.expected_crc);
            p[12] = 2;
        }
        reply_finish(wire.completion, ok ? STATUS_OK : STATUS_IO, ok ? 16 : 1);
    }
    const uint32_t interrupts = lock_interrupts();
    wire.transaction = 0;
    wire.send_ticks = 0;
    wire.work = wire.factory_pending ? WORK_FACTORY_SAVE : wire.factory_writing ? WORK_KEYMAP_RESET :
        (wire.session ? WORK_SEND : WORK_IDLE);
    wire.factory_pending = false;
    wire.factory_writing = false;
    restore_interrupts(interrupts);
}

void beta_rgb_profiles_changed(void)
{
    wire.profile_dirty = true;
}

static void publish_profile_event(void)
{
    // The idle caller checked subscription/dirty; recheck the epoch before
    // sending in case a USB request interrupts packet construction.
    if (wire.rgb_op != 0 || RAM8(0x200000F3u) != 0) return;
    const uint32_t generation = wire.generation;
    // The idle foreground owns the EP6 buffer. Feature IRQs use wire.reply
    // and can queue work, but only the foreground writes completions.
    uint32_t *const event = wire.completion;
    reply_begin(event, 0x61, 0, 0);
    if (beta_rgb_profiles_state((uint8_t *)event + 28) != 32) return;
    const uint32_t snapshot_revision = event[14];
    reply_finish(event, STATUS_OK, 32);
    // The endpoint helper copies into USB SRAM before returning.
    if (wire.session && wire.profiles_subscribed && wire.generation == generation &&
        wire.work == WORK_IDLE && wire.rgb_op == 0 &&
        STOCK(0xB94u, EndpointSend)(6, (const uint8_t *)event, 64) == 0) {
        if (wire.generation == generation &&
            beta_rgb_profiles_event_revision() == snapshot_revision) wire.profile_dirty = false;
    }
}

static void publish_fn_intent(void)
{
    if (wire.rgb_op != 0 || RAM8(0x200000F3u) != 0) return;
    const uint32_t interrupts = lock_interrupts();
    const uint32_t generation = wire.generation, first = wire.intent_first, last = wire.intent_sequence;
    const unsigned flags = wire.intent_flags, low = wire.intent_low, high = wire.intent_high;
    const int shift = wire.intent_shift;
    restore_interrupts(interrupts);
    if ((flags & (INTENT_SUBSCRIBED | INTENT_DIRTY)) != (INTENT_SUBSCRIBED | INTENT_DIRTY)) return;
    uint32_t *const event = wire.completion;
    reply_begin(event, FN_INTENT_EVENT, 0, 0);
    uint8_t *p = (uint8_t *)event + 28;
    p[1] = 1; p[2] = (flags & INTENT_EXHAUSTED) != 0 ? 1 : 0;
    put32(p + 4, first); put32(p + 8, last);
    p[12] = (uint8_t)shift; p[13] = (uint8_t)low; p[14] = (uint8_t)high;
    p[15] = (uint8_t)beta_rgb_master_brightness();
    reply_finish(event, STATUS_OK, 16);
    if (wire.session && wire.generation == generation && wire.work == WORK_IDLE && wire.rgb_op == 0 &&
        (wire.intent_flags & INTENT_SUBSCRIBED) != 0 &&
        STOCK(0xB94u, EndpointSend)(6, (const uint8_t *)event, 64) == 0) {
        const uint32_t locked = lock_interrupts();
        if (wire.generation == generation && wire.intent_sequence == last && wire.intent_first == first)
            wire.intent_flags &= (uint8_t)~INTENT_DIRTY;
        restore_interrupts(locked);
    }
}

static void publish_indicator_event(void)
{
    const uint32_t interrupts = lock_interrupts();
    const uint32_t generation = wire.generation, revision = wire.indicator_revision;
    const unsigned flags = wire.indicator_flags;
    restore_interrupts(interrupts);
    uint32_t *const event = wire.completion;
    reply_begin(event, INDICATORS_EVENT, 0, 0);
    indicator_payload((uint8_t *)event + 28, flags, revision);
    reply_finish(event, STATUS_OK, 8);
    if (wire.session && wire.indicators_subscribed && wire.generation == generation &&
        wire.work == WORK_IDLE && wire.rgb_op == 0 &&
        STOCK(0xB94u, EndpointSend)(6, (const uint8_t *)event, 64) == 0) {
        const uint32_t locked = lock_interrupts();
        if (wire.generation == generation && wire.indicator_revision == revision)
            wire.indicators_dirty = false;
        restore_interrupts(locked);
    }
}

bool beta_fn_transport_tick(void)
{
    if (beta_nor_clear_locked()) {
        beta_nor_clear_step();
        return true;
    }
    const bool usb = RAM8(0x200000F3u) == 0;
    if (beta_game_storage_busy()) {
        beta_game_storage_step(wire.staged);
        return true;
    }
    if (wire.work == WORK_THEME ||
        ((wire.work == WORK_IDLE || wire.work == WORK_FACTORY_SAVE) && beta_theme_pending() &&
         !beta_external_provision_pending() && !beta_rgb_storage_busy())) {
        // The stock EP0 flag can outlive a coalesced status IRQ. Theme storage
        // uses independent SPI, and each step remains interruptible.
        if (beta_nor_owned() || RAM8(0x200000C1u) == 0)
            beta_theme_step();
        return true;
    }
    if (wire.work == WORK_IDLE) {
        if (!beta_external_provision_pending() && !beta_rgb_storage_busy() &&
            (!usb || (EP0_FLAGS & (1u << 15)) == 0) && RAM8(0x200000C1u) == 0 &&
            beta_lcd_assets_recover_startup()) return true;
        if ((wire.intent_flags & (INTENT_SUBSCRIBED | INTENT_DIRTY)) ==
            (INTENT_SUBSCRIBED | INTENT_DIRTY) && wire.session) publish_fn_intent();
        else if (wire.profile_dirty && wire.profiles_subscribed && wire.session) publish_profile_event();
        else if (wire.indicators_dirty && wire.indicators_subscribed && wire.session) publish_indicator_event();
        return false;
    }
    if (wire.work == WORK_FACTORY_SAVE && (beta_rgb_storage_busy() || beta_external_provision_pending())) return false;
    if (!usb && wire.work != WORK_WRITING && wire.work != WORK_FACTORY_SAVE && wire.work != WORK_ASSET && wire.work != WORK_KEYMAP_RESET) {
        return false;
    }
    if (wire.work != WORK_SEND) {
        if (((usb && (EP0_FLAGS & (1u << 15)) != 0) || RAM8(0x200000C1u) != 0) &&
            !beta_nor_owned()) {
            return true;
        }
        if (wire.work == WORK_ASSET) {
            beta_lcd_assets_step();
            return true;
        }
        if (wire.work == WORK_KEYMAP_RESET) {
            if (beta_rgb_storage_busy() || beta_external_provision_pending()) return false;
            const beta_fn_storage_result result = beta_keymap_reset_step(wire.staged);
            if (result != BETA_FN_STORAGE_PENDING) {
                const uint32_t interrupts = lock_interrupts();
                wire.work = wire.factory_pending ? WORK_FACTORY_SAVE : WORK_IDLE;
                wire.factory_pending = false;
                wire.object_kind = 2;
                restore_interrupts(interrupts);
            }
            return true;
        }
        const uint32_t interrupts = lock_interrupts();
        const bool continuing = wire.work == WORK_WRITING;
        const bool factory = wire.work == WORK_FACTORY_SAVE;
        const bool host = usb && wire.work == WORK_SAVE && wire.session;
        if (factory || host) {
            wire.factory_writing = factory;
            wire.work = WORK_WRITING;
        }
        restore_interrupts(interrupts);
        if (continuing || factory || host) {
            const beta_fn_storage_result result = continuing ?
                (wire.object_kind == 3 && !wire.factory_writing ? beta_keymap_step() : beta_fn_storage_step()) :
                (factory ? beta_fn_storage_submit_reset() : submit_host_save());
            if (result != BETA_FN_STORAGE_PENDING) {
                finish_fn_save(result);
            }
        }
        return true;
    }
    if (wire.work == WORK_SEND) {
        const uint32_t generation = wire.generation;
        const bool sent = STOCK(0xB94u, EndpointSend)(6, (const uint8_t *)wire.completion, 64) == 0;
        const uint32_t before_clear = lock_interrupts();
        if (wire.work == WORK_SEND && wire.generation == generation &&
            (sent || ++wire.send_ticks == SEND_TIMEOUT_TICKS)) {
            wire.work = WORK_IDLE;
        }
        restore_interrupts(before_clear);
    }
    return true;
}
