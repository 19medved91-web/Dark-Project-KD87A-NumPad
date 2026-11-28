#include "num_identity.h"
#include "num_usb.h"
/* SONiX SN32F248B v2.4 EN, section 2.6 pp.33-34: unique 8-byte IC serial.
 * These documented NUM addresses differ from the KD MCU's UID registers. */
static struct { uint8_t serial[34],bos[32],device[18],valid; } identity __attribute__((section(".lamp_ram")));
void num_identity_init(void) {
#ifdef NUM_HOST_TEST
    extern uint32_t num_test_uid[2];
    const uint32_t *uid=num_test_uid;
#else
    const volatile uint32_t *uid=(const volatile uint32_t *)(uintptr_t)0x1FFF2228u;
#endif
    const char hex[]="0123456789ABCDEF";
    const uint8_t prefix[16]={5u,15u,32u,0u,2u,7u,16u,2u,0u,0u,0u,0u,20u,16u,4u,0u};
    uint32_t low=uid[0],high=uid[1];uint8_t bytes[8];
    identity.valid=(uint8_t)((low||high)&&!(low==0xffffffffu&&high==0xffffffffu));
    for(unsigned i=0;i<sizeof identity.bos;++i)identity.bos[i]=0u;
    for(unsigned i=0;i<sizeof identity.serial;++i)identity.serial[i]=0u;
    for(unsigned i=0;i<18u;++i)identity.device[i]=num_usb_device_descriptor[i];
    if(!identity.valid)identity.device[16]=0u;
    identity.serial[0]=34u;identity.serial[1]=3u;
    for(unsigned i=0;i<16u;++i)identity.bos[i]=prefix[i];
    if(!identity.valid) { identity.bos[2]=12u;identity.bos[4]=1u;return; }
    for(unsigned w=0u;w<2u;++w) {
        uint32_t value=w?high:low;
        for(unsigned b=0u;b<4u;++b) {
            uint8_t v=(uint8_t)(value>>(8u*b));unsigned k=w*4u+b;
            bytes[k]=v;
            identity.serial[2u+4u*k]=(uint8_t)hex[v>>4];identity.serial[3u+4u*k]=0u;
            identity.serial[4u+4u*k]=(uint8_t)hex[v&15u];identity.serial[5u+4u*k]=0u;
        }
    }
    /* Same injective UUIDv8 encoding as KD, with a distinct model domain.
     * First three GUID fields use Windows/USB little-endian byte order.
     * All 64 UID bits remain recoverable; fixed bits set version/variant. */
    identity.bos[16]=bytes[3];identity.bos[17]=bytes[2];
    identity.bos[18]=bytes[1];identity.bos[19]=bytes[0];
    identity.bos[20]=bytes[5];identity.bos[21]=bytes[4];
    identity.bos[22]=(uint8_t)((bytes[6]<<4)|(bytes[7]>>4));
    identity.bos[23]=(uint8_t)(0x80u|(bytes[6]>>4));
    identity.bos[24]=(uint8_t)(0x81u|((bytes[7]&15u)<<2));
    const char domain[]="MDGMS21";
    for(unsigned i=0;i<7u;++i)identity.bos[25u+i]=(uint8_t)domain[i];
}
const uint8_t *num_identity_serial(void) { return identity.valid?identity.serial:0; }
const uint8_t *num_identity_bos(void) { return identity.bos; }
const uint8_t *num_identity_device(void) { return identity.device; }
uint8_t num_identity_valid(void) { return identity.valid; }
uint8_t num_identity_bos_length(void) { return identity.bos[2]; }
