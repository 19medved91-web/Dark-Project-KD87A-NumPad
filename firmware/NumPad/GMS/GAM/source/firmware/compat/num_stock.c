#include "num_stock.h"
#include "../numpad/rgb.h"

/* The FF13 collection and its64-byte GET reply remain stable. Old unheaded
 * RGB/profile transactions no longer own a receive state or any frame data. */
static uint8_t reply[64];
static void clear_bytes(uint8_t *p,unsigned n) {while(n--)*p++=0u;}
static void copy_bytes(uint8_t *p,const uint8_t *q,unsigned n) {while(n--)*p++=*q++;}
void num_stock_init(void) {clear_bytes(reply,sizeof reply);}

/* Existing bounded USER-image readback. No ROM, BOOT or write operation. */
static uint8_t read_user(const uint8_t p[64]) {
    if(p[0]!=4u||p[1]!=0x7du||p[3]!=1u||p[2]>1u||
       p[4]!='M'||p[5]!='V'||p[6]!='R'||p[7]!='2')return 0u;
    copy_bytes(reply,p,16u);clear_bytes(reply+16,48u);
    reply[4]='M';reply[5]='V';reply[6]='D';reply[7]='2';reply[13]=0u;
    if(!p[2]) {
        reply[8]=0u;reply[9]=0u;reply[10]=1u;reply[11]=0u;
        reply[12]=48u;reply[16]=reply[20]=1u;reply[30]=1u;
    } else {
        uint32_t address=(uint32_t)p[8]|((uint32_t)p[9]<<8)|((uint32_t)p[10]<<16)|((uint32_t)p[11]<<24);
        uint32_t count=(uint32_t)p[12]|((uint32_t)p[13]<<8);
        if(!count||count>48u||address>65536u-count)reply[13]=1u;
        else {
            const volatile uint8_t *source=(const volatile uint8_t *)(uintptr_t)address;
            for(uint32_t i=0u;i<count;++i)reply[16u+i]=source[i];
        }
    }
    return 1u;
}
uint8_t num_stock_report_out(const uint8_t report[64]) {
    if(!report)return 0u;
    if(read_user(report)||num_rgb_control(report,reply))return 1u;
    clear_bytes(reply,sizeof reply);return 0u;
}
void num_stock_report_in(uint8_t report[64]) {if(report)copy_bytes(report,reply,64u);}
uint8_t num_stock_get_profile(uint8_t report[64]) {
    if(report)clear_bytes(report,64u);return 0u;
}
