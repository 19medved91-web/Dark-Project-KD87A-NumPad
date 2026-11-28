#define NUM_HOST_TEST
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include "firmware/shared/lamp_array.c"
#include "firmware/numpad/lamp_num.c"
uint32_t num_test_uid[2]={0x01234567u,0x89abcdefu};
#include "firmware/numpad/num_identity.c"
#include "firmware/numpad/rgb.c"
#include "firmware/numpad/num_keys.c"
#include "firmware/numpad/num_usb.c"
static unsigned checks,presents,writes;
static uint8_t presented[21][3];
uint32_t num_platform_millis(void){return 1000u;}
void num_platform_rgb_present(const uint8_t p[21][3]){memcpy(presented,p,63);++presents;}
void num_rgb_store_accept(const uint8_t p[16]){(void)p;++writes;}
uint8_t num_rgb_store_valid(void){return 1;}
uint8_t num_effect_receive_code(const uint8_t p[64]){(void)p;return 1;}
uint8_t num_effect_restore(const uint8_t p[40]){(void)p;num_rgb_algorithm_begin();return 1;}
uint8_t num_effect_code_received(void){return 1;}
void num_effect_extension(uint8_t p[24]){memset(p,0,24);}
uint8_t num_effect_step(uint32_t now,uint8_t p[21][3]){(void)now;(void)p;return 0;}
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
uint8_t num_platform_usb_send(uint8_t ep,const uint8_t *p,uint16_t n){(void)ep;(void)p;(void)n;return 1;}
#define CHECK(x) do{++checks;if(!(x)){fprintf(stderr,"FAIL %d %s\n",__LINE__,#x);return 1;}}while(0)
static void command(uint8_t p[64],uint8_t op,uint8_t arg){memset(p,0,64);p[0]=4;p[1]=0x7c;p[2]=op;p[3]=1;memcpy(p+4,"MRG3",4);p[8]=arg;}
int main(void){
 uint8_t p[64],q[64];uint16_t n;const uint8_t *d;
 num_rgb_init();num_usb_state_reset();
 CHECK(!num_lamp.allowed&&!num_lamp.active&&num_lamp.autonomous);
 command(p,0x20,0);CHECK(num_rgb_control(p,q));CHECK(q[8]==0&&q[9]==0&&q[10]==0&&q[11]==0x51&&q[12]==1&&q[13]==21);CHECK(!writes);
 command(p,0x20,3);CHECK(num_rgb_control(p,q));CHECK(q[8]==1&&!q[9]);
 d=num_usb_descriptor(1,0,0,&n);CHECK(n==18&&d[2]==1&&d[3]==2&&d[8]==0x45&&d[9]==0x0c&&d[10]==7&&d[11]==0x80&&d[16]==3);
 d=num_usb_descriptor(2,0,0,&n);CHECK(n==84&&d[2]==84&&d[4]==3);CHECK(d[59]==9&&d[60]==4&&d[61]==2&&d[63]==1&&d[66]==0&&d[77]==7&&d[79]==0x83);
 CHECK(!memcmp(d+9,(uint8_t[]){9,4,0,0,1,3,0,0,0},9));
 d=num_usb_descriptor(0x22,0,2,&n);CHECK(n==292&&d[0]==5&&d[1]==0x59);CHECK(!num_usb_descriptor(0x22,0,3,&n));
 d=num_usb_descriptor(15,0,0,&n);CHECK(n==32&&d[2]==32&&d[4]==2&&d[5]==7&&d[7]==2&&d[12]==20&&d[14]==4);CHECK(d[8]==0&&d[9]==0&&d[10]==0&&d[11]==0);CHECK((d[23]>>4)==8&&(d[24]>>6)==2&&!memcmp(d+25,"MDNUM21",7));
 CHECK(!memcmp(d+16,(uint8_t[]){1,0x23,0x45,0x67,0xcd,0xef,0xb8,0x8a,0xa5},9));
 uint8_t baseline_cid[16];memcpy(baseline_cid,d+16,16);
 for(unsigned bit=0;bit<64u;++bit){
  num_test_uid[0]=0x01234567u;num_test_uid[1]=0x89abcdefu;num_test_uid[bit/32u]^=1u<<(bit&31u);num_identity_init();d=num_identity_bos();
  uint8_t decoded[8]={d[19],d[18],d[17],d[16],d[21],d[20],(uint8_t)(((d[23]&15u)<<4)|(d[22]>>4)),(uint8_t)(((d[22]&15u)<<4)|((d[24]>>2)&15u))};
  uint8_t expected[8];for(unsigned i=0;i<8u;++i)expected[i]=(uint8_t)(num_test_uid[i/4u]>>(8u*(i&3u)));
  CHECK(!memcmp(decoded,expected,8));CHECK(memcmp(d+16,baseline_cid,16));CHECK((d[23]>>4)==8&&(d[24]>>6)==2&&!memcmp(d+25,"MDNUM21",7));
 }
 for(unsigned invalid=0;invalid<2u;++invalid){num_test_uid[0]=num_test_uid[1]=invalid?0xffffffffu:0u;num_identity_init();CHECK(!num_identity_valid());d=num_usb_descriptor(15,0,0,&n);CHECK(n==12&&d[2]==12&&d[4]==1&&d[5]==7&&d[7]==2);d=num_usb_descriptor(1,0,0,&n);CHECK(n==18&&d[16]==0);CHECK(!num_usb_descriptor(3,3,0,&n)&&n==0);}
 num_test_uid[0]=0x01234567u;num_test_uid[1]=0x89abcdefu;num_identity_init();
 d=num_usb_descriptor(3,3,0,&n);CHECK(n==34&&d[0]==34&&d[1]==3);CHECK(d[2]=='6'&&d[4]=='7'&&d[30]=='8'&&d[32]=='9');
 for(unsigned id=1;id<=6;id++){unsigned sizes[]={23,3,29,51,10,2};CHECK(num_usb_get_report(2,3,id,q,64)==sizes[id-1]&&q[0]==id);CHECK(!num_usb_get_report(2,3,id,q,1));}
 CHECK(!num_usb_get_report(0,3,1,q,64));CHECK(!num_usb_get_report(2,1,1,q,64));
 p[0]=6;p[1]=0;CHECK(num_usb_set_report(2,3,6,p,2));
 num_rgb_set_global(12,34,56);num_rgb_step(10);CHECK(presents&&presented[0][0]==12);
 command(p,0x20,1);CHECK(num_rgb_control(p,q));num_rgb_step(20);CHECK(!num_lamp.active&&presented[0][0]==12); /* no initial black */
 memset(p,0,64);p[0]=5;p[2]=0;p[4]=20;p[6]=200;p[7]=100;p[8]=50;p[9]=128;
 CHECK(num_usb_set_report(2,3,5,p,10));num_rgb_step(30);CHECK(!num_lamp.active);
 p[1]=1;CHECK(num_usb_set_report(2,3,5,p,10));num_rgb_step(40);CHECK(num_lamp.active&&presented[20][0]==200&&num_lamp.frame_intensity[20]==128);
 CHECK(num_rgb_output_component(200)==200);CHECK(num_rgb_scan_component((const uint8_t (*)[3])num_lamp.frame,0,0,0,0)==lamp_scale(200,128));
 uint8_t base[3]={200,100,50};CHECK(num_rgb_scan_component((const uint8_t (*)[3])num_lamp.frame,1,0,0,1)==lamp_scale(medved_contrast_component(base,0),128));
 /* Local OFF and level 0 do not apply a second brightness reduction. */
 num_rgb_lighting[2]=0;num_rgb_lighting[3]=1;CHECK(num_rgb_output_component(200)==200);
 command(p,0x20,2);CHECK(num_rgb_control(p,q));CHECK(q[8]==0&&q[9]==0&&q[10]==0);num_rgb_step(50);CHECK(!num_lamp.active&&presented[0][0]==12);CHECK(!writes);
 /* Existing complete Windows frame is usable for a static scene on enable. */
 command(p,0x20,1);CHECK(num_rgb_control(p,q));num_rgb_step(60);CHECK(num_lamp.active&&presented[0][0]==200);
 /* Foreground native RGB commands revoke Windows ownership immediately. */
 num_rgb_set_global(60,80,100);CHECK(!num_lamp.allowed&&!num_lamp.active);num_rgb_step(70);CHECK(presented[0][0]==60);
 for(unsigned i=0;i<6;++i){num_rgb_lighting[2]=(uint8_t)i;num_rgb_lighting[3]=0;CHECK(num_rgb_output_component(255)==production_levels[i]);}num_rgb_lighting[3]=1;CHECK(num_rgb_output_component(255)==0);
 /* Invalid range and multi ID cannot change a staged frame. */
 memset(p,0,64);p[0]=4;p[1]=2;p[2]=1;p[3]=0;p[5]=21;p[19]=99;uint8_t before=num_lamp.staged[0][0];CHECK(!num_usb_set_report(2,3,4,p,51));CHECK(num_lamp.staged[0][0]==before);
 p[0]=5;p[1]=1;p[2]=20;p[4]=19;CHECK(!num_usb_set_report(2,3,5,p,10));CHECK(!num_usb_set_report(0,3,5,p,10));
 command(p,0x20,1);CHECK(num_rgb_control(p,q));command(p,2,0);p[9]=16;p[10]=4;CHECK(num_rgb_control(p,q));CHECK(!num_lamp.allowed);
 command(p,0x20,1);CHECK(num_rgb_control(p,q));command(p,8,1);p[9]=4;CHECK(num_rgb_control(p,q));CHECK(!num_lamp.allowed&&writes==1);
 num_usb_state_reset();CHECK(!num_lamp.allowed&&!num_lamp.received&&!num_lamp.active);
 printf("PASS %u native LampArray/USB/gate/brightness checks. No hardware access.\n",checks);return 0;
}
