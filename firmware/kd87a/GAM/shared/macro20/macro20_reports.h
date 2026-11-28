#ifndef MEDVED_MACRO20_REPORTS_H
#define MEDVED_MACRO20_REPORTS_H
#include "macro20_player.h"
/* All arguments are copies; never clear or mutate a physical owner's state. */
void mm20_merge_keyboard(const Mm20Snapshot *macro, const uint8_t physical[8],
    const uint8_t overflow[16], uint8_t keyboard[8], uint8_t nkro[16]);
uint16_t mm20_consumer_usage(const Mm20Snapshot *macro);
int8_t mm20_wheel_sum(int8_t physical, int8_t macro);
#endif
