#ifndef MEDVED_NUM_RUNTIME_H
#define MEDVED_NUM_RUNTIME_H
#include <stdint.h>
uint8_t num_runtime_init(uint32_t session, uint32_t now);
void num_runtime_step(uint32_t now);
__attribute__((noreturn)) void medved_numpad_run(void);
#endif
