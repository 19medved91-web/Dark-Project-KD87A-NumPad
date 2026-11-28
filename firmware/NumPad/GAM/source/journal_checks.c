#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <stdlib.h>
#include "firmware/numpad/effect_profile.h"
#include "firmware/numpad/num_effect.h"
#include "firmware/numpad/rgb.h"
uint8_t num_rgb_lighting[16];
static uint8_t pages[2][64],ext[24];static uint32_t clock_ms,writes;static int cut=-1;
uint32_t num_platform_millis(void){return clock_ms;}
uint8_t num_platform_rgb_storage_read(uint32_t slot,void *dst,uint32_t n){if(slot>1||n>64)return 0;memcpy(dst,pages[slot],n);return 1;}
uint8_t num_platform_rgb_storage_write(uint32_t slot,const void *src,uint32_t n){
    if(slot>1||n!=60)return 0;writes++;memset(pages[slot],0,64);unsigned count=cut<0?n:(unsigned)cut;memcpy(pages[slot],src,count);return (uint8_t)(count==n);
}
void num_rgb_matrix_begin(void){}
void num_rgb_matrix_end(void){}
uint8_t num_rgb_profile_valid(const uint8_t p[16]){
    if(!p||p[0]!=0x13||p[1]>1||p[2]>5||p[3]>1||p[4]>5||p[5]||p[6]!=0x4e||p[7]!=1)return 0;
    for(unsigned i=11;i<16;i++)if(p[i])return 0;return 1;
}
void num_rgb_set_lighting(const uint8_t p[16]){memcpy(num_rgb_lighting,p,16);memset(ext,0,24);}
uint8_t num_effect_profile_valid(const uint8_t p[40]){return medved_effect_profile_valid(p);}
uint8_t num_effect_restore(const uint8_t p[40]){if(!medved_effect_profile_valid(p))return 0;memcpy(num_rgb_lighting,p,16);memcpy(ext,p+16,24);return 1;}
void num_effect_extension(uint8_t p[24]){if(num_rgb_lighting[1]==2)memcpy(p,ext,24);else memset(p,0,24);}
#include "firmware/numpad/num_effect_store.c"
static unsigned assertions;
#define CHECK(v) do{assertions++;if(!(v)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#v);exit(1);}}while(0)
static void boot(void){memset(&committed,0,sizeof committed);memset(desired,0,sizeof desired);memset(num_rgb_lighting,0,16);memset(ext,0,24);num_rgb_store_init();}
static void put32(uint8_t *p,uint32_t v){for(unsigned i=0;i<4;i++)p[i]=(uint8_t)(v>>(8*i));}
int main(void){
    CHECK(num_rgb_crc32("123456789",9u)==0xcbf43926u);CHECK(num_rgb_crc32("",0u)==0u);
    uint8_t old[16]={0x13,0,5,0,3,0,0x4e,1,255,0,0};
    uint8_t algo[40]={0x13,2,5,0,3,0,0x4e,3,37,84,161,1,2};algo[16]=4;algo[17]=255;algo[18]=1;
    put32(algo+24,STOCK_CODE_CRC);put32(algo+28,STOCK_CODE_BYTES);memcpy(algo+32,"DPKD133\1",8);
    CHECK(medved_effect_profile_valid(algo));
    for(unsigned field=0;field<40;field++){
        if(field==2||field==3||field==4||field==16||field==17||field==18||field==19||(field>=8&&field<=12))continue;
        uint8_t bad[40];memcpy(bad,algo,40);bad[field]^=0x80;CHECK(!medved_effect_profile_valid(bad));
    }
    memset(pages,0xff,sizeof pages);clock_ms=100;writes=0;cut=-1;boot();CHECK(!num_rgb_store_valid());
    num_rgb_set_lighting(old);num_rgb_store_accept(old);clock_ms+=1499;num_rgb_store_service(clock_ms);CHECK(writes==0);
    clock_ms++;num_rgb_store_service(clock_ms);CHECK(writes==1&&num_rgb_store_valid());
    uint8_t baseline[2][64];memcpy(baseline,pages,sizeof pages);
    for(cut=0;cut<=60;cut++){
        memcpy(pages,baseline,sizeof pages);boot();CHECK(num_rgb_lighting[1]==0);
        CHECK(num_effect_restore(algo));num_rgb_store_accept(num_rgb_lighting);CHECK(!num_rgb_store_valid());
        clock_ms+=1500;num_rgb_store_service(clock_ms);boot();CHECK(num_rgb_store_valid());
        CHECK(num_rgb_lighting[1]==(cut==60?2:0));
        if(cut==60){CHECK(memcmp(num_rgb_lighting,algo,16)==0);CHECK(memcmp(ext,algo+16,24)==0);}
    }
    cut=-1;CHECK(num_effect_restore(algo));num_rgb_store_accept(num_rgb_lighting);clock_ms+=1500;num_rgb_store_service(clock_ms);boot();CHECK(num_rgb_lighting[1]==2);
    uint32_t before=writes;num_rgb_store_accept(num_rgb_lighting);clock_ms+=5000;num_rgb_store_service(clock_ms);CHECK(writes==before);
    /* Migration of a genuine V2 record; only one logical profile survives. */
    memset(pages,0,sizeof pages);put32(pages[0],STORE_MAGIC);pages[0][4]=2;pages[0][6]=36;put32(pages[0]+8,7);memcpy(pages[0]+12,old,16);put32(pages[0]+28,num_rgb_crc32(pages[0],28));put32(pages[0]+32,STORE_COMMIT);
    boot();CHECK(num_rgb_store_valid()&&memcmp(num_rgb_lighting,old,16)==0);
    printf("PASS: %u checks; every truncated new record recovers the previous profile; unchanged profile causes no erase.\n",assertions);
    return 0;
}
