#include "rgb.h"
#include "lamp_num.h"
#include "../contrast.h"
#include "num_rgb_store.h"
#include "num_effect.h"
#include "num_peer.h"
#include "num_keys.h"

/* Accepted logical/electrical maps. Neither engine objects nor HID payloads
 * supply GPIO coordinates. The physical writer remains unchanged. */
uint8_t num_rgb_framebuffer[NUM_RGB_KEYS][3];
const NumPin num_rgb_sources[6][3] = {
    {{0u,10u},{0u,9u},{0u,8u}}, {{0u,13u},{0u,12u},{0u,11u}},
    {{1u,0u},{0u,15u},{0u,14u}}, {{1u,3u},{1u,2u},{1u,1u}},
    {{1u,7u},{1u,5u},{1u,4u}}, {{3u,3u},{1u,14u},{1u,10u}}
};
const uint8_t num_rgb_cell_key[6][4] = {
    {0u,1u,2u,3u},{4u,5u,6u,7u},{8u,9u,10u,11u},
    {12u,13u,14u,255u},{15u,16u,17u,18u},{255u,19u,20u,255u}
};
enum { FRAME_DIRTY=1u,PRESENTED_NUMLOCK=2u,PRESENTED_WINDOWS=4u };
static uint8_t dirty;
static const uint8_t master_levels[6]={0u,51u,102u,153u,204u,255u};

void num_rgb_init(void) {
    for(unsigned key=0u;key<NUM_RGB_KEYS;++key)
        for(unsigned channel=0u;channel<3u;++channel)num_rgb_framebuffer[key][channel]=0u;
    dirty=FRAME_DIRTY;
    num_effect_init();
}
void num_rgb_algorithm_begin(void) {
    lamp_gate(&num_lamp,0u);dirty=FRAME_DIRTY;
}
void num_rgb_hardware_switch(uint8_t position) {
    /* A physical ON edge sets inversion once. OFF only blanks output; the
     * existing software control can still change inversion while it is OFF. */
    if(position)num_rgb_store_hardware_inversion((uint8_t)(position==2u));
    dirty|=FRAME_DIRTY;
}
uint8_t num_rgb_scan_component(const uint8_t frame[21][3],uint8_t row,
                                uint8_t col,uint8_t channel,uint8_t numlock_on) {
    if(!frame||row>=6u||col>=4u||channel>=3u)return 0u;
    uint8_t key=num_rgb_cell_key[row][col];
    if(key==255u)return 0u;
    /* Inversion changes only this physical indicator contrast. Host NumLock,
     * Windows LED reports, the input map and the physical key bitmap stay raw. */
    uint8_t indicate=(uint8_t)(key==4u&&((numlock_on!=0u)!=(num_rgb_store_numlock_inverted()!=0u)));
    uint8_t value=indicate?medved_contrast_component(frame[key],channel):frame[key][channel];
    return num_lamp.active?lamp_scale(value,num_lamp.frame_intensity[key]):value;
}
uint8_t num_rgb_level32(uint8_t value) {
    uint16_t v=(uint16_t)value*31u+127u;
    return (uint8_t)((v+1u+(v>>8))>>8);
}
uint8_t num_rgb_output_gain(void) {
    if(num_keys_hardware_light_blank())return 0u;
    if(num_lamp.active)return 255u;
    if(!num_rgb_store_enabled())return 0u;
    return master_levels[num_rgb_store_brightness()];
}
void num_rgb_step(uint32_t now) {
    uint8_t was_active=num_lamp.active;
    uint8_t windows_frame_pending=num_lamp.pending;
    lamp_latch(&num_lamp);
    uint8_t indicator=num_platform_rgb_indicator();
    if(num_lamp.active) {
        /* Freeze MEDVED time and key history in this existing ownership
         * branch. No catch-up or replay of Windows-time key presses. */
        num_effect_suspend(now);
        /* A latched Windows frame remains immutable until its next commit.
         * Rebuild PWM only for that commit, ownership/physical-switch dirty,
         * or an indicator edge. The hardware timer keeps scanning meanwhile. */
        if((dirty&FRAME_DIRTY)||windows_frame_pending||!was_active||
           (((dirty&PRESENTED_NUMLOCK)!=0u)!=indicator)) {
            num_platform_rgb_present((const uint8_t (*)[3])num_lamp.frame);
            dirty=(uint8_t)(PRESENTED_WINDOWS|
                                          (indicator?PRESENTED_NUMLOCK:0u));
        }
        return;
    }
    if(was_active||(dirty&PRESENTED_WINDOWS))dirty=FRAME_DIRTY;
    /* step observes keys cheaply every existing main-loop pass. Its engine
     * owns the16ms render due gate and skips unchanged static output. */
    if(num_effect_step(now,num_rgb_framebuffer))dirty=FRAME_DIRTY;
    if((dirty&FRAME_DIRTY)||(((dirty&PRESENTED_NUMLOCK)!=0u)!=indicator)) {
        num_platform_rgb_present(num_rgb_framebuffer);
        dirty=indicator?PRESENTED_NUMLOCK:0u;
    }
}
uint8_t num_rgb_control(const uint8_t request[64],uint8_t reply[64]) {
    if(!request||!reply||request[0]!=4u||request[1]!=0x7cu||request[3]!=1u||
       request[4]!='M'||request[5]!='R'||request[6]!='G'||request[7]!='3')return 0u;
    for(unsigned i=0u;i<64u;++i)reply[i]=0u;
    for(unsigned i=0u;i<8u;++i)reply[i]=request[i];
    for(unsigned i=12u;i<16u;++i)reply[i]=request[i];
    if(request[2]==0x21u) {
        uint8_t previous=num_rgb_store_numlock_inverted();
        num_rgb_store_control(request,reply);
        if(previous!=num_rgb_store_numlock_inverted())dirty|=FRAME_DIRTY;
        return 1u;
    }
    if(num_rgb_store_control(request,reply))return 1u;
    if(request[2]==9u) {
        if(request[8]==3u) {
            uint8_t ok=1u;
            for(unsigned i=9u;i<64u;++i)if(request[i])ok=0u;
            reply[8]=ok;reply[9]=4u;reply[10]=ok?48u:0u;reply[11]=NUM_RGB_KEYS;
            if(ok)num_platform_rgb_timer_snapshot(reply+12);
            return 1u;
        }
        if(request[8]==2u) {
            uint8_t ok=1u;
            for(unsigned i=9u;i<64u;++i)if(request[i])ok=0u;
            reply[8]=ok;reply[9]=3u;reply[10]=ok?52u:0u;reply[11]=NUM_RGB_KEYS;
            if(ok) {
                uint32_t raw=num_keys_matrix_raw24(),tick=num_keys_scan_tick();
                for(unsigned i=0u;i<4u;++i) {
                    reply[12u+i]=(uint8_t)(raw>>(8u*i));
                    reply[56u+i]=(uint8_t)(tick>>(8u*i));
                }
                num_platform_signal_snapshot(reply+16);
            }
            return 1u;
        }
        uint8_t mode=request[8],ok=(uint8_t)(mode<=1u);
        for(unsigned i=9u;i<64u;++i)if(request[i])ok=0u;
        reply[8]=ok;reply[9]=mode==1u?2u:1u;reply[10]=ok?48u:0u;reply[11]=NUM_RGB_KEYS;
        if(ok) {
            num_platform_rgb_diagnostic(reply+16);
            if(mode==1u) {
                uint32_t data=num_platform_gpio3_data();
                for(unsigned i=0u;i<4u;++i)reply[12u+i]=(uint8_t)(data>>(8u*i));
            }
        }
        return 1u;
    }
    if(request[2]==0x20u) {
        uint32_t sequence=(uint32_t)request[12]|((uint32_t)request[13]<<8)|
                          ((uint32_t)request[14]<<16)|((uint32_t)request[15]<<24);
        uint8_t ok=(uint8_t)(request[8]<=2u&&sequence!=0u);
        for(unsigned i=9u;i<12u;++i)if(request[i])ok=0u;
        for(unsigned i=16u;i<64u;++i)if(request[i])ok=0u;
        if(ok&&request[8])num_rgb_store_windows_preference((uint8_t)(request[8]==1u));
        for(unsigned i=8u;i<64u;++i)reply[i]=0u;
        reply[8]=(uint8_t)!ok;lamp_status(&num_lamp,reply);
        reply[12]=2u;reply[14]=num_rgb_store_windows_preferred();
        reply[15]=num_rgb_store_policy_pending();
        uint32_t epoch=medved_num_state.session;
        for(unsigned i=0u;i<4u;++i) {
            reply[16u+i]=(uint8_t)(epoch>>(8u*i));
            reply[20u+i]=request[12u+i];
        }
        return 1u;
    }
    /* Legacy RGB ops0..8, stock code upload and raw stream are retired.
     * Return a correlated rejection without changing pixels or ownership. */
    reply[9]=NUM_RGB_SCHEMA;return 1u;
}
