#ifndef MEDVED_NUM_PEER_H
#define MEDVED_NUM_PEER_H
#include <stdint.h>
#include "../shared/medved_num_state.h"

extern MedvedNumState medved_num_state;
/* Reserved ABI state only. No physical peer transport is implemented. */
uint8_t num_peer_init(uint32_t session, uint32_t now);
void num_peer_keys(uint32_t keys);
void num_peer_numlock(uint8_t on, uint8_t valid);
#endif
