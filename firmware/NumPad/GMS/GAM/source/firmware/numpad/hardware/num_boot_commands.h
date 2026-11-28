#ifndef MEDVED_NUM_BOOT_COMMANDS_H
#define MEDVED_NUM_BOOT_COMMANDS_H
#include <stdint.h>

/* Exact command predicates from the user-confirmed 0.25 source/main.c.
 * HFD/SONiX match the first eight bytes; MVDNBOOT requires zero padding. */
static uint8_t is_medved_boot_command(const uint8_t *b){
    static const uint8_t cmd[8]={'M','V','D','N','B','O','O','T'};
    for(uint8_t i=0;i<8u;++i)if(b[i]!=cmd[i])return 0;
    for(uint8_t i=8u;i<64u;++i)if(b[i]!=0u)return 0;
    return 1;
}

static uint8_t is_hfd_boot_command(const uint8_t *b){
    static const uint8_t hfd[8]   ={0xAA,0x42,0x89,0x5A,0xFF,0x71,0x62,0xCC};
    static const uint8_t sonix[8] ={0xAA,0x55,0xA5,0x5A,0xFF,0x00,0x33,0xCC};
    uint8_t mh=1u,ms=1u;
    for(uint8_t i=0;i<8u;++i){if(b[i]!=hfd[i])mh=0u;if(b[i]!=sonix[i])ms=0u;}
    return (uint8_t)(mh|ms);
}
#endif
