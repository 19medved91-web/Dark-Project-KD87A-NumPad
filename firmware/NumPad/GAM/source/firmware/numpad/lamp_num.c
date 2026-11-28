#include "lamp_num.h"
volatile LampState num_lamp __attribute__((section(".lamp_ram")));
uint8_t num_lamp_endpoint_halted __attribute__((section(".lamp_ram")));
/* Nominal 19.05 mm pitch; LED centres follow the NUM's own 21-key map.
 * Wider 0 and taller +/Enter use their key-centre positions. */
const LampPosition num_lamp_positions[21]={
    {9525,9525,0},{28575,9525,0},{47625,9525,0},{66675,9525,0},
    {9525,28575,0x53},{28575,28575,0x54},{47625,28575,0x55},{66675,28575,0x56},
    {9525,47625,0x5f},{28575,47625,0x60},{47625,47625,0x61},{66675,57150,0x57},
    {9525,66675,0x5c},{28575,66675,0x5d},{47625,66675,0x5e},
    {9525,85725,0x59},{28575,85725,0x5a},{47625,85725,0x5b},{66675,95250,0x58},
    {19050,104775,0x62},{47625,104775,0x63}
};
