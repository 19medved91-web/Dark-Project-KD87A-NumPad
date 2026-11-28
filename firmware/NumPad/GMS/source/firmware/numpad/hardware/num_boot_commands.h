#ifndef MEDVED_NUM_BOOT_COMMANDS_H
#define MEDVED_NUM_BOOT_COMMANDS_H
#include <stdint.h>

/* BacklightFix.exe stock image1488..14F8 and1406..142A compare only these
 * two DWORDs. Do not substitute GAM/MVDNBOOT or another SONiX magic. */
static uint8_t is_hfd_boot_command(const uint8_t *b){
    static const uint8_t hfd[8]   ={0xAA,0x42,0x89,0x5A,0xFF,0x71,0x62,0xCC};
    for(uint8_t i=0;i<8u;++i)if(b[i]!=hfd[i])return 0u;
    return 1u;
}
#endif
