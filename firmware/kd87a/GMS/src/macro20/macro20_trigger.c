#include "macro20_trigger.h"

void mm20_triggers_init(Mm20Triggers *t)
{
    unsigned char *bytes = (unsigned char *)t;
    for (unsigned i = 0; i < sizeof(*t); ++i) bytes[i] = 0;
}
static bool complete(const uint8_t *record, const uint8_t *held, bool fn)
{
    if (record == 0 || (record[0] & 1u) == 0 || ((record[0] & 2u) != 0) != fn) return false;
    for (unsigned i = 0; i < 12; ++i)
        if ((held[i] & record[4 + i]) != record[4 + i]) return false;
    return true;
}
static unsigned weight(const uint8_t *record)
{
    unsigned result = 0;
    for (unsigned i = 4; i < 16; ++i)
        for (unsigned bits = record[i]; bits != 0; bits &= bits - 1u) ++result;
    return result;
}
bool mm20_trigger_key(Mm20Triggers *t, Mm20Store *store, Mm20Player *player,
    unsigned key_count, unsigned fn_position, int position, bool down, bool fn, uint32_t now)
{
    const bool physical = position >= 0 && (unsigned)position < key_count && key_count <= 96;
    const unsigned byte = physical ? (unsigned)position / 8u : 0;
    const uint8_t bit = physical ? (uint8_t)(1u << ((unsigned)position & 7u)) : 0;
    bool consumed = physical && (t->suppressed[byte] & bit) != 0;
    if (physical) {
        if (down) t->held[byte] |= bit;
        else { t->held[byte] &= (uint8_t)~bit; t->suppressed[byte] &= (uint8_t)~bit; }
    }
    const bool ready = mm20_store_ready(store) && !mm20_store_busy(store);
    for (unsigned slot = 0; slot < MM20_SLOTS; ++slot) {
        const uint32_t mask = UINT32_C(1) << slot;
        if ((t->armed & mask) == 0) continue;
        const uint8_t *binding = ready ? mm20_store_binding(store, slot) : 0;
        if (!complete(binding, t->held, fn)) {
            (void)mm20_release(player, t->owners[slot], slot);
            t->armed &= ~mask;
        }
    }
    if (!ready || !down || consumed || !physical) return consumed;
    unsigned selected = MM20_SLOTS, best = 0;
    for (unsigned slot = 0; slot < MM20_SLOTS; ++slot) {
        if ((t->armed & (UINT32_C(1) << slot)) != 0) continue;
        const uint8_t *binding = mm20_store_binding(store, slot);
        if (!complete(binding, t->held, fn)) continue;
        if ((binding[4 + byte] & bit) == 0 && (unsigned)position != fn_position) continue;
        unsigned count = weight(binding);
        if (count > best) { selected = slot; best = count; }
    }
    if (selected == MM20_SLOTS) return consumed;
    uint32_t offset, bytes;
    if (!mm20_store_body(store, selected, &offset, &bytes)) return consumed;
    if (t->owners[selected] == 0) {
        if (t->sequence == UINT32_MAX) return consumed;
        t->owners[selected] = ++t->sequence;
    }
    const uint8_t *binding = mm20_store_binding(store, selected);
    const Mm20Request request = {offset, bytes, t->owners[selected], (uint8_t)selected, binding[1], binding[2]};
    if (!mm20_start(player, &request, now)) return consumed;
    t->armed |= UINT32_C(1) << selected;
    if ((unsigned)position != fn_position) { t->suppressed[byte] |= bit; consumed = true; }
    return consumed;
}
