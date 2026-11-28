#ifndef MEDVED_RGB_CRC32_H
#define MEDVED_RGB_CRC32_H
#include <stdint.h>
/* Same IEEE CRC-32 for the resident RGB code and the one-profile journal. */
uint32_t num_rgb_crc32(const void *data,unsigned count);
#endif
