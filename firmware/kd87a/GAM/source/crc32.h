#ifndef BETA_KD_CRC32_H
#define BETA_KD_CRC32_H

#include <stdint.h>

extern const uint32_t beta_crc32_nibbles[16];

static inline uint32_t beta_crc32_byte(uint32_t crc, uint8_t value)
{
    crc ^= value;
    crc = (crc >> 4) ^ beta_crc32_nibbles[crc & 0x0Fu];
    return (crc >> 4) ^ beta_crc32_nibbles[crc & 0x0Fu];
}

uint32_t beta_crc32_update(uint32_t crc, const uint8_t *data, unsigned length);

#endif
