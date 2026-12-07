#ifndef MEDVED_MACRO20_TRIGGER_H
#define MEDVED_MACRO20_TRIGGER_H
#include "macro20_store.h"
/* Foreground accepted physical edges only; synthesized output never returns
 * here. Ordinary prefixes are never delayed. Only the completing key is
 * suppressed until its own release. Owners last for one committed library. */
typedef struct {
    uint32_t owners[MM20_SLOTS], sequence, armed;
    uint8_t suppressed[12], held[12];
} Mm20Triggers;
void mm20_triggers_init(Mm20Triggers *triggers);
bool mm20_trigger_key(Mm20Triggers *triggers, Mm20Store *store, Mm20Player *player,
    unsigned key_count, unsigned fn_position, int position, bool down, bool fn,
    uint32_t now);
#endif
