#ifndef BETA_KD_DEVICE_RAM_H
#define BETA_KD_DEVICE_RAM_H

#include <stdint.h>

void beta_kd_device_ram_init(void);
void beta_kd_num_observe(uint8_t state);
uint8_t beta_kd_num_flags(void);

#endif
