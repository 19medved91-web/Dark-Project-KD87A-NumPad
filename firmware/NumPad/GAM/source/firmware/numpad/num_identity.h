#pragma once
#include <stdint.h>
void num_identity_init(void);
const uint8_t *num_identity_serial(void);
const uint8_t *num_identity_bos(void);
const uint8_t *num_identity_device(void);
uint8_t num_identity_valid(void);
uint8_t num_identity_bos_length(void);
