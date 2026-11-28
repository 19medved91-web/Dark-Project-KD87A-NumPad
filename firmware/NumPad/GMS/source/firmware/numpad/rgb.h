#ifndef MEDVED_NUM_RGB_H
#define MEDVED_NUM_RGB_H
#include <stdint.h>
#include "num_platform.h"

#define NUM_RGB_KEYS 21u

extern uint8_t num_rgb_framebuffer[NUM_RGB_KEYS][3];
extern const NumPin num_rgb_sources[6][3];
extern const uint8_t num_rgb_cell_key[6][4];

void num_rgb_init(void);
void num_rgb_algorithm_begin(void);
/* Foreground accepted switch edge:0OFF,1ONnormal,2ONinverse. */
void num_rgb_hardware_switch(uint8_t position);
uint8_t num_rgb_output_gain(void);
static inline uint8_t num_rgb_apply_gain(uint8_t value, uint8_t gain) {
    uint16_t product = (uint16_t)value * gain;
    return (uint8_t)((product + 1u + (product >> 8)) >> 8);
}
static inline uint8_t num_rgb_output_component(uint8_t value) {
    return num_rgb_apply_gain(value, num_rgb_output_gain());
}
uint8_t num_rgb_control(const uint8_t report[64],uint8_t reply[64]);
void num_rgb_step(uint32_t now_ms);
uint8_t num_rgb_level32(uint8_t value);
uint8_t num_rgb_scan_component(const uint8_t frame[21][3], uint8_t row,
                                uint8_t col, uint8_t channel, uint8_t numlock_on);
/* Hardware arbitration only; the existing matrix/HID implementation is kept. */
void num_rgb_matrix_begin(void);
void num_rgb_matrix_end(void);
void num_rgb_shutdown(void);

#endif
