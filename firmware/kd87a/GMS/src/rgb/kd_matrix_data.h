#ifndef KD_MATRIX_DATA_H
#define KD_MATRIX_DATA_H
#include "medved_input.h"
typedef struct { uint8_t port,bit; } md_gpio_pin;
/* Key addresses only. Never use this identifier for RGB/LED addresses. */
#define MD_KD_KEY_MAP_V2 UINT32_C(0x4b440002)
typedef struct {uint8_t scan,usage;} md_kd_key;
extern const md_kd_key md_kd_keys[MD_KEYS];
extern const md_gpio_pin md_kd_columns[17],md_kd_rows[6];
md_result md_kd_prepare_input(md_matrix *matrix,md_input *input,uint8_t settle_ms);
md_result md_kd_register_key_map(md_input *input,const md_device *device);
md_result md_kd_decode_columns(const uint8_t columns[17],uint8_t pressed[MD_MATRIX_BYTES]);
#endif
