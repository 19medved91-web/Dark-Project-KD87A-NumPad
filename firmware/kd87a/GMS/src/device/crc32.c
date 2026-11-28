#include "crc32.h"

uint32_t beta_crc32_update(uint32_t crc, const uint8_t *data, unsigned length)
{
    while (length-- != 0) {
        crc = beta_crc32_byte(crc, *data++);
    }
    return crc;
}
