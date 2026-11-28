#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "firmware/numpad/num_keys.c"
#include "firmware/numpad/num_usb.c"
static unsigned checks,sent,fail_once;
static uint8_t captured[9];
void num_platform_pin_input_pullup(NumPin p){(void)p;}
void num_platform_pin_output_high(NumPin p){(void)p;}
void num_platform_pin_output_low(NumPin p){(void)p;}
uint8_t num_platform_pin_read(NumPin p){(void)p;return 1;}
void num_platform_matrix_settle(void){}
void num_rgb_matrix_begin(void){}
void num_rgb_matrix_end(void){}
void num_peer_keys(uint32_t k){(void)k;}
void num_stock_init(void){}
uint8_t num_stock_report_out(const uint8_t p[64]){(void)p;return 0;}
void num_stock_report_in(uint8_t p[64]){memset(p,0,64);}
uint8_t num_platform_ff13_control(const uint8_t p[64]){(void)p;return 0;}
uint8_t num_platform_usb_configured(void){return 1;}
uint8_t num_platform_usb_send(uint8_t ep,const uint8_t *p,uint16_t n){
    if(ep!=0x81)return 0;
    if(n==9&&p[0]==1){if(fail_once){fail_once=0;return 0;}memcpy(captured,p,9);++sent;}
    return 1;
}
#define CHECK(v) do{++checks;if(!(v)){fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#v);return 1;}}while(0)
int main(void){
    const uint8_t index[10]={19,15,16,17,12,13,14,8,9,10};
    const uint8_t usage[10]={0x62,0x59,0x5a,0x5b,0x5c,0x5d,0x5e,0x5f,0x60,0x61};
    uint32_t now=0;num_usb_state_reset();stable_keys=0;num_usb_service(now++);
    uint8_t led[2]={1,1};CHECK(num_usb_set_report(1,2,1,led,2));CHECK(num_usb_numlock_valid()&&num_usb_numlock_on());
    const char *sequences[]={"0123456789","0169","0176","000111000","1","64","255"};
    for(unsigned seq=0;seq<sizeof sequences/sizeof sequences[0];++seq){
        for(const char *q=sequences[seq];*q;++q){
            unsigned digit=(unsigned)(*q-'0'),before=sent;
            stable_keys=1u<<index[digit];num_usb_service(now++);
            CHECK(sent==before+1);CHECK(captured[0]==1&&captured[1]==0&&captured[2]==0&&captured[3]==usage[digit]);
            for(unsigned k=4;k<9;++k)CHECK(captured[k]==0);
            before=sent;stable_keys=0;num_usb_service(now++);CHECK(sent==before+1);
            for(unsigned k=1;k<9;++k)CHECK(captured[k]==0);
        }
    }
    // OS LED state never turns keypad usages into top-row digits or navigation keys.
    led[1]=0;CHECK(num_usb_set_report(1,2,1,led,2));CHECK(!num_usb_numlock_on());
    for(unsigned digit=0;digit<10;++digit){uint8_t k[9],c[2];stable_keys=1u<<index[digit];num_keys_reports(k,c);CHECK(k[3]==usage[digit]&&k[1]==0);}
    // A temporarily busy endpoint must not drop a release.
    stable_keys=1u<<index[0];num_usb_service(now++);unsigned before=sent;
    stable_keys=0;fail_once=1;num_usb_service(now++);CHECK(sent==before);
    num_usb_service(now++);CHECK(sent==before+1&&captured[3]==0);
    puts("PASS: standard keypad HID usages 0..9, leading zeroes, repeated digits, key releases, OS NumLock and busy-endpoint release retry.");
    printf("Checks: %u. No live HID access; no firmware/Windows changes.\n",checks);
    return 0;
}
