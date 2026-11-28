#define NUM_HOST_TEST
#define MEDVED_SN32F248B_H
#include <stdint.h>
#include <stdio.h>
#include <string.h>
static uint32_t usb_registers[64],nvic_iser,nvic_icer,nvic_icpr,clock_enable;
#define SN32_USB_BASE 0x4005c000u
#define SN32_USB_IRQ 1u
#define SN32_REG32(a) usb_registers[((a)-SN32_USB_BASE)/4u]
#define SN32_NVIC_ISER nvic_iser
#define SN32_NVIC_ICER nvic_icer
#define SN32_NVIC_ICPR nvic_icpr
#define SN32_SYS1_AHBCLKEN clock_enable
#include "firmware/shared/lamp_array.c"
#include "firmware/numpad/lamp_num.c"
uint32_t num_test_uid[2]={0x01234567u,0x89abcdefu};
#include "firmware/numpad/num_identity.c"
#include "firmware/numpad/num_usb.c"
#include "firmware/numpad/hardware/num_usb_sn32.c"
void num_stock_init(void){}
void num_stock_report_in(uint8_t p[64]){memset(p,0x51,64);}
uint8_t num_stock_report_out(const uint8_t p[64]){return p[0]==4;}
uint8_t num_platform_ff13_control(const uint8_t p[64]){(void)p;return 0;}
void num_keys_reports(uint8_t k[9],uint8_t c[2]){memset(k,0,9);memset(c,0,2);k[0]=1;c[0]=2;}
uint32_t num_keys_bitmap(void){return 0;}
static unsigned checks;
#define CHECK(x) do{++checks;if(!(x)){fprintf(stderr,"FAIL %d %s\n",__LINE__,#x);return 1;}}while(0)
static void request(uint8_t rt,uint8_t rq,uint16_t value,uint16_t idx,uint16_t length){setup=(UsbSetup){rt,rq,value,idx,length};control_reset();U_EP0=EP_ENABLE;handle_setup();}
int main(void){
 num_platform_usb_init();CHECK(clock_enable&(1u<<4));CHECK(!configured&&U_EP3==0&&U_BUF3==0xc0);CHECK(nvic_iser==2&&nvic_icpr==2);
 request(0,9,1,0,0);CHECK(stage==STATUS_IN&&!configured);commit_status();CHECK(configured&&U_EP1==EP_ENABLE&&U_EP2==EP_ENABLE&&U_EP3==EP_ENABLE);CHECK(U_BUF1==0x40&&U_BUF2==0x80&&U_BUF3==0xc0);CHECK(!(U_CFG&7));
 /* Real EP0 handlers with zero requested data avoid artificial FIFO emulation. */
 request(0x81,6,0x2200,2,0);CHECK(stage==STATUS_OUT&&in_data==lamp_report);request(0x81,6,0x2100,2,0);CHECK(stage==STATUS_OUT&&in_data==lamp_hid);
 request(0x80,6,0x0f00,0,0);CHECK(stage==STATUS_OUT&&in_data==num_identity_bos());request(0x80,6,0x0303,0,0);CHECK(stage==STATUS_OUT&&in_data==num_identity_serial());
 CHECK(num_identity_bos_length()==32&&num_identity_bos()[4]==2);
 num_test_uid[0]=num_test_uid[1]=0;num_identity_init();request(0x80,6,0x0303,0,0);CHECK((U_EP0&EP_STALL)==EP_STALL);request(0x80,6,0x0f00,0,0);CHECK(stage==STATUS_OUT&&num_identity_bos_length()==12&&num_identity_bos()[4]==1);request(0x80,6,0x0100,0,0);CHECK(stage==STATUS_OUT&&in_data[16]==0);
 num_test_uid[0]=0x01234567u;num_test_uid[1]=0x89abcdefu;num_identity_init();request(0x80,6,0x0100,0,0);CHECK(stage==STATUS_OUT&&in_data[16]==3);
 request(0x81,6,0x2200,1,0);CHECK(stage==STATUS_OUT&&in_data==keys_report);request(0x81,6,0x2200,0,0);CHECK(stage==STATUS_OUT&&in_data==control_report);
 request(0x81,6,0x2200,3,0);CHECK((U_EP0&EP_STALL)==EP_STALL&&stage==CONTROL_IDLE);
 request(0xa1,1,0x0301,2,0);CHECK(stage==STATUS_OUT&&report_in[0]==1&&report_in[1]==21);request(0xa1,1,0x0300,0,0);CHECK(stage==STATUS_OUT&&report_in[0]==0x51);
 request(0x21,9,0x0304,2,51);CHECK(stage==CONTROL_OUT&&out_length==51&&out_offset==0);request(0x21,9,0x0304,2,65);CHECK((U_EP0&EP_STALL)==EP_STALL);
 request(0x21,9,0x0304,3,51);CHECK((U_EP0&EP_STALL)==EP_STALL);
 request(1,11,0,2,0);CHECK(stage==STATUS_IN);request(1,11,1,2,0);CHECK((U_EP0&EP_STALL)==EP_STALL);
 U_TOGGLE=7;request(2,3,0,0x83,0);CHECK(stage==STATUS_IN&&num_lamp_endpoint_halted&&U_EP3==(EP_ENABLE|EP_STALL));CHECK(!halted[0]&&!halted[1]);
 request(2,1,0,0x83,0);CHECK(stage==STATUS_IN&&!num_lamp_endpoint_halted&&U_EP3==EP_ENABLE&&U_TOGGLE==3);
 request(2,3,0,0x81,0);CHECK(halted[0]&&!halted[1]&&!num_lamp_endpoint_halted);request(2,1,0,0x81,0);CHECK(!halted[0]);
 request(2,3,0,0x82,0);CHECK(halted[1]&&!halted[0]&&!num_lamp_endpoint_halted);request(2,1,0,0x82,0);CHECK(!halted[1]);
 request(2,3,0,0x84,0);CHECK((U_EP0&EP_STALL)==EP_STALL);
 CHECK(!num_platform_usb_send(0x83,(uint8_t[]){0},1));
 lamp_gate(&num_lamp,1);reset_bus();CHECK(!configured&&!num_lamp.allowed&&!num_lamp_endpoint_halted&&U_EP3==0);
 num_usb_request_stock_boot();CHECK(!num_usb_boot_ready());num_usb_control_abort();num_usb_control_status_complete();CHECK(!num_usb_boot_ready());num_usb_request_stock_boot();num_usb_control_status_complete();CHECK(num_usb_boot_ready());
 printf("PASS %u actual EP0/interface/EP3/halt/BOOT checks. MMIO is a local array.\n",checks);return 0;
}
