#ifndef BETA_KD_CRC32_H
#define BETA_KD_CRC32_H

#include <stdint.h>

extern const uint32_t game_bank_crc[2][256];

static inline uint32_t beta_crc32_byte(uint32_t crc, uint8_t value)
{
    return (crc >> 8) ^ game_bank_crc[0][(crc ^ value) & 255u];
}

uint32_t beta_crc32_update(uint32_t crc, const uint8_t *data, unsigned length);

#endif
