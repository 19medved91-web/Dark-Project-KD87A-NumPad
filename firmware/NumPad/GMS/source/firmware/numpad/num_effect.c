#include "num_effect.h"
#include "num_keys.h"
#include "num_platform.h"
#include "medved.h"
#include "num_medved_geometry.h"

typedef struct {
    md_device device;
    uint32_t keys, rendered_at;
    uint8_t master_brightness, master_speed, fraction;
    bool ready, force, stable, enabled;
} NumEffectState;

/* The deleted stock capsule's private workspace remains the sole engine owner.
 * Incoming object512 is owned separately by the storage/protocol worker. */
__attribute__((section(".effect_ram"),aligned(8)))
static NumEffectState state;
_Static_assert(MD_RGB_POINTS==21u&&MD_PROFILES==1u&&MD_OBJECT_MAX==512u,
               "NUM engine must use the compact generated composition");
_Static_assert(sizeof(NumEffectState)<=2080u,"NUM engine exceeds its shared effect workspace");
_Static_assert(sizeof(md_color)==3u,"NUM output must remain RGB8 triplets");

uint32_t beta_rgb_profile_delta(unsigned profile,uint32_t elapsed)
{
    if(profile!=0u)return 0u;
    /* Exact KD72 master clock: speed/8, with its fractional milliseconds. */
    unsigned remainder=(elapsed&7u)*state.master_speed+state.fraction;
    state.fraction=(uint8_t)(remainder&7u);
    return (elapsed>>3)*state.master_speed+(remainder>>3);
}

void num_effect_init(void)
{
    state=(NumEffectState){0};
    state.master_brightness=5u;state.master_speed=4u;state.enabled=false;
    state.keys=num_keys_bitmap();state.rendered_at=num_platform_millis();
    state.ready=md_device_init(&state.device,MD_NUM,21u,1u,state.rendered_at)==MD_OK&&
        md_device_set_geometry(&state.device,&num_medved_geometry)==MD_OK;
    /* Geometry is ready, but only a validated stored/uploaded object may
     * become a scene. Empty or invalid storage must remain switched off. */
    state.stable=true;state.force=false;
}

bool num_effect_validate(const uint8_t object[512])
{return md_object_check(object,512u,21u)==MD_OK;}

static bool static_profile(void)
{
    const md_key_config *keys=state.device.profiles[0].keys;
    for(unsigned i=0;i<21u;++i){
        const md_key_config *key=&keys[i];
        if((key->options&1u)!=0u&&((key->effect!=0u&&key->brightness!=0u)||
            ((key->options&8u)!=0u&&key->overlay_brightness!=0u)))return false;
    }
    return true;
}

bool num_effect_apply(const uint8_t object[512],bool restart)
{
    /* A rejected flash object must leave the active scene and clock intact. */
    if(!num_effect_validate(object))return false;
    if(restart)num_effect_init();
    if(!state.ready||md_device_check_validated_settings(&state.device,0u,object,
        state.device.profiles[0].revision)!=MD_OK)return false;
    md_device_tick(&state.device,num_platform_millis());
    md_device_commit_settings(&state.device,0u,object,true,true);
    state.keys=num_keys_bitmap();state.stable=static_profile();state.force=true;
    return true;
}


void num_effect_levels(uint8_t brightness,uint8_t speed,bool enabled)
{
    if(brightness>5u||speed<1u||speed>6u)return;
    if(brightness==state.master_brightness&&speed==state.master_speed&&enabled==state.enabled)return;
    if(state.ready)md_device_tick(&state.device,num_platform_millis());
    state.master_brightness=brightness;state.master_speed=speed;state.enabled=enabled;
    state.force=true;
    /* Master brightness/power have one owner: the existing final PWM adapter.
     * This engine produces the exact per-key/overlay colours, without scaling. */
}


void num_effect_suspend(uint32_t now)
{
    if(!state.ready)return;
    state.device.last_tick=now;state.rendered_at=now;state.keys=num_keys_bitmap();
}

bool num_effect_step(uint32_t now,uint8_t frame[21][3])
{
    if(!state.ready||!frame||(state.device.loaded&1u)==0u)return false;
    if(!state.enabled||state.master_brightness==0u){num_effect_suspend(now);return false;}
    if(state.stable&&!state.force)return false;
    const uint32_t keys=num_keys_bitmap(),pressed=keys&~state.keys;
    if(pressed){
        /* Settle prior ages before recording this newly debounced press. The
         * observer stays cheap between frames and never loses down/up pairs. */
        md_device_tick(&state.device,now);
        for(unsigned i=0;i<21u;++i)if((pressed&(1u<<i))!=0u)
            md_device_key(&state.device,(uint8_t)i,true);
    }
    state.keys=keys;
    if(!state.force&&now-state.rendered_at<16u)return false;
    state.rendered_at=now;md_device_tick(&state.device,now);
    md_frame rendered;md_device_render(&state.device,&rendered);state.force=false;
    bool changed=false;
    for(unsigned i=0;i<21u;++i){
        const md_color color=rendered.colors[i];
        if(frame[i][0]!=color.r||frame[i][1]!=color.g||frame[i][2]!=color.b)changed=true;
        frame[i][0]=color.r;frame[i][1]=color.g;frame[i][2]=color.b;
    }
    return changed;
}
