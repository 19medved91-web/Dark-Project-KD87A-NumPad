#ifndef MEDVED_NUM_KEYS_H
#define MEDVED_NUM_KEYS_H
#include <stdint.h>
#include "num_platform.h"
#define NUM_KEY_COUNT 21u
#define NUM_ROWS 6u
#define NUM_COLUMNS 4u
extern const NumPin num_matrix_rows[NUM_ROWS];
extern const NumPin num_matrix_columns[NUM_COLUMNS];
extern const uint8_t num_matrix_key[NUM_ROWS][NUM_COLUMNS];
/* Encoded default targets: F0..F3 media, then the original17 keyboard usages. */
extern const uint8_t num_keyboard_usage[NUM_KEY_COUNT];
void num_keys_init(uint32_t now);
void num_keys_scan(uint32_t now);
uint32_t num_keys_bitmap(void);
/* Manual signal query: existing sample bit4*r+i uses P2.9+i; upper8 bits zero.
 * The timestamp is the existing matrix observation tick, not a new clock. */
uint32_t num_keys_matrix_raw24(void);
uint32_t num_keys_scan_tick(void);
uint8_t num_keys_hardware_light_blank(void);
uint8_t num_keys_active(void);
uint8_t num_keys_numlock_down(void);
void num_keys_reports(uint8_t keyboard[9], uint8_t consumer[2]);
#endif
