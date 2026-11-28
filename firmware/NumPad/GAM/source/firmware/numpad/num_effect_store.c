#include "num_rgb_store.h"
#include "num_platform.h"
#include "num_keys.h"
#include "num_usb.h"
#include "num_peer.h"
#include "num_effect.h"
#include "rgb.h"
#include "lamp_num.h"
#include "rgb_crc32.h"

/* Three profiles, each with A/B copies. A copy is one header page and
 * eight object pages. Invalidate the inactive header first; publish it last. */
#define OBJECT_BASE 0xe000u
#define COPY_BYTES 576u
#define OBJECT_END (OBJECT_BASE+6u*COPY_BYTES)
#define POLICY_BASE 0xff40u
#define OBJECT_MAGIC 0x344f524du
#define POLICY_MAGIC 0x3450524du
#define POLICY_VERSION 6u
#define POLICY_WINDOWS 1u
#define POLICY_INVERT 2u
#define STORE_COMMIT 0x344b4f4du
enum { JOB_NONE,JOB_INVALIDATE,JOB_WRITE,JOB_VERIFY,JOB_HEADER,JOB_FINISH };
enum { ERROR_NONE,ERROR_WRITE,ERROR_POLICY,ERROR_APPLY };
typedef struct {
    uint8_t stage[NUM_RGB_OBJECT_BYTES];
    uint32_t revision[3],crc[3],policy_generation,expected_crc,job_revision;
    uint32_t changed_at,last_failure,config_revision,numlock_mask;
    uint16_t received;
    uint8_t bank[3],brightness[3],speed[3],enabled[3];
    uint8_t selected,valid_mask,policy_slot,policy_valid,policy_dirty,retry;
    uint8_t staged,profile,candidate_brightness,candidate_speed,candidate_enabled;
    uint8_t candidate_select,job,job_bank,page,error,policy_flags;
    uint8_t key_target[NUM_KEY_COUNT];
} RgbStore;
/* Shares the old stock-engine region with the new decoded active engine.
 * There is one incoming object lease, never three resident object buffers. */
static RgbStore store __attribute__((section(".effect_ram"),aligned(4)));

static uint32_t get32(const uint8_t *p) {
    return (uint32_t)p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24);
}
static void put32(uint8_t *p,uint32_t v) {for(unsigned i=0u;i<4u;++i)p[i]=(uint8_t)(v>>(8u*i));}
static void clear(uint8_t *p,unsigned n) {while(n--)*p++=0u;}
static uint8_t zero(const uint8_t *p,unsigned first,unsigned end) {
    while(first<end)if(p[first++])return 0u;
    return 1u;
}
static uint8_t equal(const uint8_t *a,const uint8_t *b,unsigned n) {
    while(n--)if(*a++!=*b++)return 0u;
    return 1u;
}
__attribute__((noinline)) uint32_t num_rgb_crc32(const void *data,unsigned n) {
    const uint8_t *p=data;uint32_t c=0xffffffffu;
    while(n--){c^=*p++;for(unsigned k=0u;k<8u;++k)c=(c>>1)^((0u-(c&1u))&0xedb88320u);}
    return ~c;
}
static uint32_t copy_address(unsigned profile,unsigned bank) {
    return OBJECT_BASE+(profile*2u+bank)*COPY_BYTES;
}
/* Not a HID address: only these six compile-time-bounded USER objects may
 * reach the engine. Const Flash input avoids another512B RAM/stack copy. */
static const uint8_t *object_view(unsigned profile,unsigned bank) {
    if(profile>=3u||bank>1u)return 0;
    uint32_t address=copy_address(profile,bank)+64u;
    if(address<OBJECT_BASE+64u||address+NUM_RGB_OBJECT_BYTES>OBJECT_END)return 0;
    return (const uint8_t *)(uintptr_t)address;
}
static uint8_t levels_valid(unsigned b,unsigned s,unsigned e) {
    return (uint8_t)(b<=5u&&s>=1u&&s<=6u&&e<=1u);
}
static uint8_t header_valid(const uint8_t h[64],unsigned profile) {
    return (uint8_t)(get32(h)==OBJECT_MAGIC&&h[4]==NUM_RGB_SCHEMA&&h[5]==profile&&
        h[6]==0u&&h[7]==2u&&get32(h+8)!=0u&&levels_valid(h[16],h[17],h[18])&&
        zero(h,19u,56u)&&get32(h+56)==num_rgb_crc32(h,56u)&&get32(h+60)==STORE_COMMIT);
}
static void object_header(uint8_t h[64]) {
    clear(h,64u);put32(h,OBJECT_MAGIC);h[4]=NUM_RGB_SCHEMA;h[5]=store.profile;h[7]=2u;
    put32(h+8,store.job_revision);put32(h+12,store.expected_crc);
    h[16]=store.candidate_brightness;h[17]=store.candidate_speed;h[18]=store.candidate_enabled;
    put32(h+56,num_rgb_crc32(h,56u));put32(h+60,STORE_COMMIT);
}
static uint8_t target_valid(uint8_t target) {
    return (uint8_t)((target>=4u&&target<=0x65u)||(target>=0xe0u&&target<=0xe7u)||
                     (target>=0xf0u&&target<=0xf3u));
}
static uint8_t policy_valid(const uint8_t h[64]) {
    if(get32(h)!=POLICY_MAGIC||(h[4]!=4u&&h[4]!=5u&&h[4]!=POLICY_VERSION)||h[5]!=64u||h[6]||h[7]||
       !get32(h+8)||h[33]>=3u||
       get32(h+56)!=num_rgb_crc32(h,56u)||get32(h+60)!=STORE_COMMIT)return 0u;
    if(h[4]==4u) { if(!zero(h,34u,56u))return 0u; }
    else if(h[4]==5u) { if(h[34]>POLICY_WINDOWS||!zero(h,35u,56u))return 0u; }
    else {
        if(h[34]>(POLICY_WINDOWS|POLICY_INVERT))return 0u;
        for(unsigned i=0u;i<NUM_KEY_COUNT;++i)if(!target_valid(h[35u+i]))return 0u;
    }
    for(unsigned i=0u;i<3u;++i)if(!levels_valid(h[24u+i],h[27u+i],h[30u+i]))return 0u;
    return 1u;
}
static void refresh_numlock_mask(void) {
    uint32_t mask=0u;
    for(unsigned i=0u;i<NUM_KEY_COUNT;++i)if(store.key_target[i]==0x53u)mask|=1u<<i;
    store.numlock_mask=mask;
}
static uint8_t apply_profile(unsigned profile) {
    if(profile>=3u||!(store.valid_mask&(1u<<profile)))return 0u;
    const uint8_t *object=object_view(profile,store.bank[profile]);
    /* The flash view stays immutable while applying this profile. Validate
     * it before resetting the active profile's animation or key history. */
    if(!object||!num_effect_validate(object))return 0u;
    if(profile!=store.selected)num_effect_init();
    if(!num_effect_apply_validated(object,num_platform_millis()))return 0u;
    num_effect_levels(store.brightness[profile],store.speed[profile],store.enabled[profile]!=0u);
    num_rgb_algorithm_begin();return 1u;
}
static void policy_changed(void) {
    store.policy_dirty=1u;store.changed_at=num_platform_millis();store.retry=0u;
}
uint8_t num_rgb_store_windows_preferred(void) {return (uint8_t)(store.policy_flags&POLICY_WINDOWS);}
uint8_t num_rgb_store_policy_pending(void) {return store.policy_dirty;}
uint8_t num_rgb_store_numlock_inverted(void) {return (uint8_t)((store.policy_flags&POLICY_INVERT)!=0u);}
uint8_t num_rgb_store_key_target(uint8_t index) {return index<NUM_KEY_COUNT?store.key_target[index]:0u;}
uint32_t num_rgb_store_numlock_mask(void) {return store.numlock_mask;}
void num_rgb_store_windows_preference(uint8_t preferred) {
    if(preferred>1u)return;
    if(num_rgb_store_windows_preferred()!=preferred) {
        store.policy_flags=(uint8_t)((store.policy_flags&~POLICY_WINDOWS)|preferred);policy_changed();
    }
    lamp_gate(&num_lamp,preferred);
}
void num_rgb_store_init(void) {
    clear((uint8_t *)&store,sizeof store);
    store.config_revision=1u;
    for(unsigned i=0u;i<NUM_KEY_COUNT;++i)store.key_target[i]=num_keyboard_usage[i];
    for(unsigned profile=0u;profile<3u;++profile) {
        store.brightness[profile]=5u;store.speed[profile]=4u;store.enabled[profile]=0u;
        for(unsigned bank=0u;bank<2u;++bank) {
            uint8_t h[64];
            if(!num_platform_rgb_storage_read(copy_address(profile,bank),h,64u)||!header_valid(h,profile))continue;
            const uint8_t *object=object_view(profile,bank);
            if(!object||num_rgb_crc32(object,NUM_RGB_OBJECT_BYTES)!=get32(h+12)||!num_effect_validate(object))continue;
            if((store.valid_mask&(1u<<profile))&&(int32_t)(get32(h+8)-store.revision[profile])<=0)continue;
            store.revision[profile]=get32(h+8);store.crc[profile]=get32(h+12);store.bank[profile]=(uint8_t)bank;
            store.brightness[profile]=h[16];store.speed[profile]=h[17];store.enabled[profile]=h[18];
            store.valid_mask|=(uint8_t)(1u<<profile);
        }
    }
    /* Staging is unowned during boot; its first page can hold the winning
     * policy while both journal copies are inspected. No extra64B static. */
    for(unsigned slot=0u;slot<2u;++slot) {
        uint8_t h[64];
        if(!num_platform_rgb_storage_read(POLICY_BASE+slot*64u,h,64u)||!policy_valid(h))continue;
        if(store.policy_valid&&(int32_t)(get32(h+8)-store.policy_generation)<=0)continue;
        store.policy_valid=1u;store.policy_slot=(uint8_t)slot;store.policy_generation=get32(h+8);
        for(unsigned i=0u;i<64u;++i)store.stage[i]=h[i];
    }
    if(store.policy_valid) {
        store.selected=store.stage[33];
        store.policy_flags=store.stage[4]>=5u?store.stage[34]:0u;
        if(store.stage[4]==POLICY_VERSION)
            for(unsigned i=0u;i<NUM_KEY_COUNT;++i)store.key_target[i]=store.stage[35u+i];
        for(unsigned i=0u;i<3u;++i)if((store.valid_mask&(1u<<i))&&
            get32(store.stage+12u+i*4u)==store.revision[i]) {
            store.brightness[i]=store.stage[24u+i];store.speed[i]=store.stage[27u+i];store.enabled[i]=store.stage[30u+i];
        }
    }
    refresh_numlock_mask();
    if(!(store.valid_mask&(1u<<store.selected)))
        for(unsigned i=0u;i<3u;++i)if(store.valid_mask&(1u<<i)){store.selected=(uint8_t)i;break;}
    if(!apply_profile(store.selected)) {
        store.enabled[store.selected]=0u;
        num_effect_levels(store.brightness[store.selected],store.speed[store.selected],false);
    }
    /* Cold MEDVED preparation must not consume the persisted Windows choice.
     * A fresh Windows frame/autonomous command is still required to activate. */
    lamp_gate(&num_lamp,num_rgb_store_windows_preferred());
}
uint8_t num_rgb_store_brightness(void) {return store.brightness[store.selected];}
uint8_t num_rgb_store_enabled(void) {
    return (uint8_t)((store.valid_mask&(1u<<store.selected))!=0u&&store.enabled[store.selected]!=0u);
}
static void info(uint8_t p[64]) {
    put32(p+16,medved_num_state.session);
    for(unsigned i=0u;i<3u;++i) {
        put32(p+20u+i*4u,store.revision[i]);put32(p+32u+i*4u,store.crc[i]);
        p[44u+i]=store.brightness[i];p[47u+i]=store.speed[i];p[50u+i]=store.enabled[i];
    }
    p[53]=store.selected;p[54]=store.valid_mask;
    p[55]=(uint8_t)(store.job!=JOB_NONE||store.policy_dirty);p[56]=store.error;
    p[57]=(uint8_t)(store.job!=JOB_NONE);
    p[58]=num_rgb_store_windows_preferred();p[59]=2u;
    p[60]=num_lamp.allowed;p[61]=(uint8_t)(num_lamp.allowed&&num_lamp.active);
}
enum { INPUT_OK,INPUT_FORMAT,INPUT_STALE,INPUT_BUSY,INPUT_IO,INPUT_EXHAUSTED };
static void input_state(uint8_t reply[64],uint8_t status) {
    reply[8]=status;reply[9]=1u;reply[10]=num_rgb_store_numlock_inverted();reply[11]=store.policy_dirty;
    put32(reply+16,medved_num_state.session);put32(reply+20,store.config_revision);
    for(unsigned i=0u;i<NUM_KEY_COUNT;++i)reply[24u+i]=store.key_target[i];
    reply[45]=store.error;
}
static uint8_t input_control(const uint8_t p[64]) {
    unsigned fields=p[8];
    if(fields>3u||!get32(p+12)||p[10]||p[11]||!zero(p,45u,64u)||
       ((fields&1u)?p[9]>1u:p[9]!=0u))return INPUT_FORMAT;
    if(fields&2u) {
        for(unsigned i=0u;i<NUM_KEY_COUNT;++i)if(!target_valid(p[24u+i]))return INPUT_FORMAT;
    } else if(!zero(p,24u,45u))return INPUT_FORMAT;
    if(!fields)return zero(p,16u,24u)?INPUT_OK:INPUT_FORMAT;
    if(get32(p+16)!=medved_num_state.session||get32(p+20)!=store.config_revision)return INPUT_STALE;
    if(store.error)return INPUT_IO;
    if(store.job||store.staged)return INPUT_BUSY;
    uint8_t map_changed=0u;
    if(fields&2u)for(unsigned i=0u;i<NUM_KEY_COUNT;++i)
        if(store.key_target[i]!=p[24u+i])map_changed=1u;
    uint8_t inverted=(fields&1u)?p[9]:num_rgb_store_numlock_inverted();
    uint8_t invert_changed=(uint8_t)(inverted!=num_rgb_store_numlock_inverted());
    if(map_changed&&num_keys_active())return INPUT_BUSY;
    if(!map_changed&&!invert_changed)return INPUT_OK;
    if(store.config_revision==UINT32_MAX)return INPUT_EXHAUSTED;
    /* All validation precedes this main-context mutation. IRQs consume only
     * prepared RGB plans, never this map. No partially applied report exists. */
    if(map_changed) {
        for(unsigned i=0u;i<NUM_KEY_COUNT;++i)store.key_target[i]=p[24u+i];
        refresh_numlock_mask();num_usb_invalidate_reports();
    }
    if(invert_changed)store.policy_flags=(uint8_t)((store.policy_flags&~POLICY_INVERT)|
                                                 (inverted?POLICY_INVERT:0u));
    ++store.config_revision;policy_changed();return INPUT_OK;
}
uint8_t num_rgb_store_control(const uint8_t p[64],uint8_t reply[64]) {
    unsigned op=p[2],profile=p[8];
    if(op==0x21u){input_state(reply,input_control(p));return 1u;}
    if(op<0x10u||op>0x17u)return 0u;
    reply[9]=NUM_RGB_SCHEMA;
    if(!get32(p+12))return 1u;
    if(op==0x10u) {
        if(!zero(p,8u,12u)||!zero(p,16u,64u))return 1u;
        reply[8]=1u;info(reply);return 1u;
    }
    if(op==0x17u) {
        if(store.job||!zero(p,8u,12u)||!zero(p,16u,64u))return 1u;
        store.staged=0u;store.received=0u;store.candidate_select=0u;
        if(store.error!=ERROR_POLICY||!store.policy_dirty)store.error=ERROR_NONE;
        reply[8]=1u;return 1u;
    }
    if(profile>=3u)return 1u;
    if(op==0x11u) {
        if(store.job||p[9]||p[10]||p[11]!=2u||get32(p+16)!=store.revision[profile]||
           !levels_valid(p[24],p[25],p[26])||p[27]>1u||!zero(p,28u,64u))return 1u;
        store.staged=1u;store.profile=(uint8_t)profile;store.received=0u;store.expected_crc=get32(p+20);
        store.candidate_brightness=p[24];store.candidate_speed=p[25];store.candidate_enabled=p[26];store.candidate_select=p[27];
        store.error=ERROR_NONE;reply[8]=1u;return 1u;
    }
    if(op==0x12u) {
        unsigned n=p[9],offset=(unsigned)p[10]|((unsigned)p[11]<<8);
        if(store.job||!store.staged||store.profile!=profile||!n||n>48u||offset!=store.received||
           offset>NUM_RGB_OBJECT_BYTES-n||!zero(p,16u+n,64u))return 1u;
        for(unsigned i=0u;i<n;++i)store.stage[offset+i]=p[16u+i];
        store.received=(uint16_t)(offset+n);reply[8]=1u;return 1u;
    }
    if(op==0x13u) {
        if(!zero(p,9u,12u)||!zero(p,16u,64u))return 1u;
        if(store.job){if(profile==store.profile)reply[8]=2u;return 1u;}
        if(!store.staged||profile!=store.profile||store.received!=NUM_RGB_OBJECT_BYTES||
           num_rgb_crc32(store.stage,NUM_RGB_OBJECT_BYTES)!=store.expected_crc||!num_effect_validate(store.stage))return 1u;
        store.job_revision=store.revision[profile]+1u;if(!store.job_revision)store.job_revision=1u;
        store.job_bank=(store.valid_mask&(1u<<profile))?(uint8_t)(store.bank[profile]^1u):0u;
        store.job=JOB_INVALIDATE;store.page=0u;reply[8]=2u;return 1u;
    }
    if(op==0x14u) {
        unsigned n=p[9],offset=(unsigned)p[10]|((unsigned)p[11]<<8);
        if(!(store.valid_mask&(1u<<profile))||(store.job&&store.profile==profile)||!n||n>48u||
           offset>NUM_RGB_OBJECT_BYTES-n||!zero(p,16u,64u))return 1u;
        if(!num_platform_rgb_storage_read(copy_address(profile,store.bank[profile])+64u+offset,reply+16,n))return 1u;
        reply[8]=1u;reply[10]=p[10];reply[11]=p[11];return 1u;
    }
    if(op==0x15u) {
        if(!zero(p,9u,12u)||!zero(p,20u,64u)||!(store.valid_mask&(1u<<profile))||
           get32(p+16)!=store.revision[profile]||store.staged||store.job)return 1u;
        if(store.selected!=profile) {
            if(!apply_profile(profile)){store.error=ERROR_APPLY;return 1u;}
            store.selected=(uint8_t)profile;store.candidate_select=0u;policy_changed();
        }
        /* Re-selecting the same MEDVED profile claims ownership without
         * restarting its animation. A changed owner uses the policy journal. */
        num_rgb_store_windows_preference(0u);num_rgb_algorithm_begin();
        reply[8]=1u;return 1u;
    }
    if(op==0x16u) {
        unsigned mask=p[9];
        if(!mask||mask>7u||p[10]||p[11]||!zero(p,19u,64u)||
           ((mask&1u)?p[16]>5u:p[16]!=0u)||((mask&2u)?(p[17]<1u||p[17]>6u):p[17]!=0u)||
           ((mask&4u)?p[18]>1u:p[18]!=0u)||((store.staged||store.job)&&store.profile==profile))return 1u;
        uint8_t changed=0u;
        if((mask&1u)&&store.brightness[profile]!=p[16]){store.brightness[profile]=p[16];changed=1u;}
        if((mask&2u)&&store.speed[profile]!=p[17]){store.speed[profile]=p[17];changed=1u;}
        if((mask&4u)&&store.enabled[profile]!=p[18]){store.enabled[profile]=p[18];changed=1u;}
        if(profile==store.selected) {
            num_effect_levels(store.brightness[profile],store.speed[profile],store.enabled[profile]!=0u);
            num_rgb_store_windows_preference(0u);num_rgb_algorithm_begin();
        }
        if(changed)policy_changed();
        reply[8]=1u;return 1u;
    }
    return 1u;
}
static uint8_t write_page(uint32_t address,const uint8_t page[64]) {
    num_rgb_matrix_begin();uint8_t ok=num_platform_rgb_storage_write(address,page,64u);num_rgb_matrix_end();return ok;
}
static void fail_job(void) {store.error=ERROR_WRITE;store.job=JOB_NONE;store.staged=0u;}
void num_rgb_store_service(uint32_t now) {
    if(num_keys_active())return;
    if(store.job) {
        uint8_t page[64];uint32_t address=copy_address(store.profile,store.job_bank);
        if(store.job==JOB_INVALIDATE) {
            clear(page,64u);if(!write_page(address,page)){fail_job();return;}
            store.job=JOB_WRITE;return;
        }
        if(store.job==JOB_WRITE) {
            if(!write_page(address+64u+store.page*64u,store.stage+store.page*64u)){fail_job();return;}
            if(++store.page==8u){store.page=0u;store.job=JOB_VERIFY;}return;
        }
        if(store.job==JOB_VERIFY) {
            if(!num_platform_rgb_storage_read(address+64u+store.page*64u,page,64u)||
               !equal(page,store.stage+store.page*64u,64u)){fail_job();return;}
            if(++store.page==8u) {
                const uint8_t *object=object_view(store.profile,store.job_bank);
                if(!object||num_rgb_crc32(object,NUM_RGB_OBJECT_BYTES)!=store.expected_crc){fail_job();return;}
                store.job=JOB_HEADER;
            }
            return;
        }
        if(store.job==JOB_HEADER) {
            object_header(page);if(!write_page(address,page)){fail_job();return;}
            store.job=JOB_FINISH;return;
        }
        object_header(page);
        uint8_t verified[64];
        if(!num_platform_rgb_storage_read(address,verified,64u)||!equal(page,verified,64u)||!header_valid(verified,store.profile)){fail_job();return;}
        unsigned profile=store.profile;
        store.revision[profile]=store.job_revision;store.crc[profile]=store.expected_crc;store.bank[profile]=store.job_bank;
        store.valid_mask|=(uint8_t)(1u<<profile);store.brightness[profile]=store.candidate_brightness;
        store.speed[profile]=store.candidate_speed;store.enabled[profile]=store.candidate_enabled;
        if(store.candidate_select||store.selected==profile) {
            if(apply_profile(profile)) {
                store.selected=(uint8_t)profile;num_rgb_store_windows_preference(0u);
            } else store.error=ERROR_APPLY;
        }
        store.job=JOB_NONE;store.staged=0u;policy_changed();return;
    }
    if(!store.policy_dirty||now-store.changed_at<1500u||(store.retry&&now-store.last_failure<1000u))return;
    uint8_t page[64],verified[64];clear(page,64u);put32(page,POLICY_MAGIC);page[4]=POLICY_VERSION;page[5]=64u;
    uint32_t generation=store.policy_generation+1u;if(!generation)generation=1u;put32(page+8,generation);
    for(unsigned i=0u;i<3u;++i) {
        put32(page+12u+i*4u,store.revision[i]);page[24u+i]=store.brightness[i];page[27u+i]=store.speed[i];page[30u+i]=store.enabled[i];
    }
    page[33]=store.selected;page[34]=store.policy_flags;
    for(unsigned i=0u;i<NUM_KEY_COUNT;++i)page[35u+i]=store.key_target[i];
    put32(page+56,num_rgb_crc32(page,56u));put32(page+60,STORE_COMMIT);
    uint8_t slot=store.policy_valid?(uint8_t)(store.policy_slot^1u):0u;
    if(write_page(POLICY_BASE+slot*64u,page)&&num_platform_rgb_storage_read(POLICY_BASE+slot*64u,verified,64u)&&
       equal(page,verified,64u)&&policy_valid(verified)) {
        store.policy_generation=generation;store.policy_slot=slot;store.policy_valid=1u;store.policy_dirty=store.retry=0u;
        if(store.error==ERROR_POLICY)store.error=ERROR_NONE;
    } else {store.error=ERROR_POLICY;store.retry=1u;store.last_failure=now;}
}

uint8_t num_rgb_store_hardware_inversion(uint8_t inverted) {
    if(inverted>1u||inverted==num_rgb_store_numlock_inverted()||
       store.config_revision==UINT32_MAX)return 0u;
    /* Share the effective value and CAS revision with software control, but
     * do not dirty policy, schedule Flash, change RGB profiles or ownership. */
    store.policy_flags=(uint8_t)((store.policy_flags&~POLICY_INVERT)|
                                 (inverted?POLICY_INVERT:0u));
    ++store.config_revision;return 1u;
}
