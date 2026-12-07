#include "macro20_reports.h"
void mm20_merge_keyboard(const Mm20Snapshot *m, const uint8_t physical[8],
    const uint8_t overflow[16], uint8_t keyboard[8], uint8_t nkro[16])
{
    for (unsigned i = 0; i < 8; ++i) keyboard[i] = physical[i];
    for (unsigned i = 0; i < 16; ++i) nkro[i] = overflow[i];
    nkro[0] = 1;
    keyboard[0] |= m->modifiers;
    for (unsigned key = 4; key < 0x78; ++key) {
        if ((m->keys[key / 8u] & (1u << (key & 7u))) == 0) continue;
        bool present = (overflow[1 + key / 8u] & (1u << (key & 7u))) != 0;
        for (unsigned i = 2; i < 8; ++i) if (keyboard[i] == key) present = true;
        if (present) continue;
        unsigned free = 8;
        if (keyboard[2] != 1)
            for (unsigned i = 2; i < 8; ++i) if (keyboard[i] == 0) { free = i; break; }
        if (free < 8) keyboard[free] = (uint8_t)key;
        else nkro[1 + key / 8u] |= (uint8_t)(1u << (key & 7u));
    }
}
uint16_t mm20_consumer_usage(const Mm20Snapshot *m)
{
    static const uint16_t usages[32] = {
        0xb5,0xb6,0xb7,0xcd,0xe0,0xe2,0xe3,0xe4,0xe5,0xe9,0xea,0x152,0x153,0x154,0x155,0x18a,
        0x221,0x223,0x224,0x225,0x226,0x227,0x22a,0x192,0x194,0x183,0x202,0x203,0x2a0,0x218,0x6f,0x70
    };
    return m->consumer_code >= 0xb0 && m->consumer_code <= 0xcf ? usages[m->consumer_code - 0xb0u] : 0;
}
int8_t mm20_wheel_sum(int8_t physical, int8_t macro)
{
    int sum = (int)physical + macro;
    return (int8_t)(sum < -127 ? -127 : sum > 127 ? 127 : sum);
}
