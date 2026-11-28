#include "macro_kd.h"
#include "macro20_player.h"
#include "macro20_store.h"
#include "macro20_trigger.h"
#include "macro20_reports.h"
#include "sram_layout.h"
#include "nor_task.h"
#include "nor_clear.h"
#include "key_remap.h"
#include "external_layout.h"
#include "fn_matrix_map.h"
#include "kd_runtime_support.h"
#include "game_runtime.h"

#define BYTE(at) (*(volatile uint8_t *)(uintptr_t)(at))
#define WORD(at) (*(volatile uint32_t *)(uintptr_t)(at))
#define BANK_BYTES UINT32_C(0x40000)
#define store (*(Mm20Store *)(uintptr_t)BETA_MACRO_STORE_ADDRESS)
#define metadata (*(Mm20Metadata *)(uintptr_t)BETA_MACRO_METADATA_ADDRESS)
#define triggers (*(Mm20Triggers *)(uintptr_t)BETA_MACRO_TRIGGERS_ADDRESS)
typedef struct {
    Mm20Player player;
    uint32_t now, revision;
    uint16_t frame;
    volatile uint8_t reset;
    uint8_t initialized;
    volatile uint8_t remote[20], remote_pending, remote_length, remote_status;
    volatile uint8_t cancel_remote;
    uint8_t last_keyboard[8], last_nkro[16], copied;
} MacroAdapter;
#define adapter (*(MacroAdapter *)(uintptr_t)BETA_MACRO_PLAYER_ADDRESS)
typedef struct {uint32_t offset,revision;uint8_t bytes[32],count;} MacroReadCache;
#define cache (*(MacroReadCache *)(uintptr_t)BETA_MACRO_CACHE_ADDRESS)
_Static_assert(sizeof(MacroAdapter) <= BETA_MACRO_PLAYER_END-BETA_MACRO_PLAYER_ADDRESS, "Macro player SRAM");
_Static_assert(sizeof(Mm20Store) <= BETA_MACRO_STORE_END-BETA_MACRO_STORE_ADDRESS, "Macro store SRAM");
_Static_assert(sizeof(Mm20Metadata) == BETA_MACRO_METADATA_END-BETA_MACRO_METADATA_ADDRESS, "Macro metadata SRAM");
_Static_assert(sizeof(Mm20Triggers) <= BETA_MACRO_TRIGGERS_END-BETA_MACRO_TRIGGERS_ADDRESS, "Macro triggers SRAM");
_Static_assert(sizeof(MacroReadCache) <= BETA_MACRO_CACHE_END-BETA_MACRO_CACHE_ADDRESS, "Macro read cache SRAM");

static uint32_t get32(const uint8_t *p)
{ return (uint32_t)p[0]|(uint32_t)p[1]<<8|(uint32_t)p[2]<<16|(uint32_t)p[3]<<24; }
static void put32(uint8_t *p, uint32_t n)
{ for (unsigned i=0;i<4;++i) p[i]=(uint8_t)(n>>(8u*i)); }
static uint32_t irq_lock(void)
{ uint32_t n; __asm volatile("mrs %0, primask\n\tcpsid i":"=r"(n)::"memory"); return n; }
static void irq_unlock(uint32_t n)
{ __asm volatile("msr primask, %0"::"r"(n):"memory"); }
static uint32_t now(void)
{
    const unsigned frame=WORD(0x4005C060u)&0x7FFu;
    adapter.now+=(frame-adapter.frame)&0x7FFu;
    adapter.frame=(uint16_t)frame;
    return adapter.now;
}
static Mm20ReadResult convert(BetaNorResult n)
{ return n==BETA_NOR_OK?MM20_READ_OK:n==BETA_NOR_BUSY?MM20_READ_BUSY:MM20_READ_ERROR; }
static uint32_t address(unsigned bank, uint32_t offset)
{ return BETA_NOR_MACRO_START+bank*BANK_BYTES+offset; }
static bool can_write(void *ctx);
static Mm20ReadResult read_bank(unsigned bank, uint32_t offset, uint8_t *p, unsigned n, void *ctx, uint32_t driver[2])
{
    (void)ctx;(void)driver;
    if (bank>1 || !n || n>32 || offset>BANK_BYTES-n) return MM20_READ_ERROR;
    if (beta_external_provision_pending()) return MM20_READ_BUSY;
    /* Share the existing read-owner recovery, including WIP/WEL quarantine.
       A reader must never force-release a write or LCD lease. */
    return convert(beta_external_read_chunk(address(bank,offset),p,n));
}
static Mm20ReadResult write_bank(unsigned bank,uint32_t offset,const uint8_t *p,void *ctx,uint32_t driver[2])
{
    (void)ctx;
    if (bank>1 || (offset&31u) || offset>BANK_BYTES-32u) return MM20_READ_ERROR;
    if(driver[0]==0 && !can_write(ctx)) return MM20_READ_BUSY;
    driver[0]=1;
    const Mm20ReadResult result=convert(beta_nor_task_program(address(bank,offset),p,32));
    if (result!=MM20_READ_BUSY) driver[0]=0;
    return result;
}
static Mm20ReadResult erase_bank(unsigned bank,uint32_t offset,void *ctx,uint32_t driver[2])
{
    (void)ctx;
    if (bank>1 || (offset&4095u) || offset>BANK_BYTES-4096u) return MM20_READ_ERROR;
    if(driver[0]==0 && !can_write(ctx)) return MM20_READ_BUSY;
    driver[0]=1;
    const Mm20ReadResult result=convert(beta_nor_task_erase(address(bank,offset)));
    if (result!=MM20_READ_BUSY) driver[0]=0;
    return result;
}
static bool can_write(void *ctx)
{
    (void)ctx;
    /* Drain an already issued NOR command even if a physical key arrives.
       Starting the next page still requires idle physical input. */
    return store.driver[0]!=0 || (!mm20_player_active(&adapter.player) && beta_keymap_idle() && beta_macro_storage_allowed());
}
static const uint8_t forbidden[12]={0x40,0x04,0,0,0,0,0,0,0x22,0,0,0};
static const uint8_t fn_forbidden[12]={1,0x18,0,0,0,0,0,0,0,0x80,0,0};
static const Mm20StoreConfig configuration={
    UINT32_C(0x4B440002), BANK_BYTES-64,88,32,4096,true,
    forbidden,fn_forbidden,read_bank,write_bank,erase_bank,can_write
};
void beta_macro_init(void)
{
    kd_bytes_zero(&adapter,sizeof(adapter));
    mm20_init(&adapter.player); mm20_triggers_init(&triggers);
    cache.count=0;
    adapter.frame=(uint16_t)(WORD(0x4005C060u)&0x7FFu);
    adapter.initialized=(uint8_t)mm20_store_init(&store,&configuration,&metadata,0);
}
void beta_macro_usb_reset(void) { if(adapter.initialized) adapter.reset=1; }
void beta_macro_factory_reset(void)
{
    if (!adapter.initialized) return;
    mm20_request_cancel(&adapter.player);
    adapter.cancel_remote=1;
    mm20_store_request_clear(&store);
}
bool beta_macro_storage_busy(void)
{ return adapter.initialized && (mm20_store_busy(&store) || mm20_store_clear_busy(&store)); }
static Mm20ReadResult read_event(uint32_t offset,uint8_t *data,unsigned count,void *ctx)
{
    (void)ctx;
    if(!mm20_store_ready(&store) || mm20_store_busy(&store)) return MM20_READ_BUSY;
    const uint32_t total=mm20_store_total(&store),revision=mm20_store_revision(&store);
    if(count!=8 || offset>total || count>total-offset) return MM20_READ_ERROR;
    if(cache.count==0 || cache.revision!=revision || offset<cache.offset ||
       offset-cache.offset>cache.count || count>cache.count-(offset-cache.offset)) {
        cache.count=0;
        const unsigned bytes=total-offset<32u?(unsigned)(total-offset):32u;
        const Mm20ReadResult result=mm20_store_read_active(&store,offset,cache.bytes,bytes);
        if(result!=MM20_READ_OK) return result;
        cache.offset=offset;cache.revision=revision;cache.count=(uint8_t)bytes;
    }
    for(unsigned i=0;i<count;++i)data[i]=cache.bytes[offset-cache.offset+i];
    return MM20_READ_OK;
}
bool beta_macro_key(unsigned position,bool down,bool fn)
{
    if (!adapter.initialized || adapter.reset || beta_nor_clear_locked()) return false;
    const unsigned slot=position<sizeof(fn_matrix_map)?fn_matrix_map[position]:88;
    return mm20_trigger_key(&triggers,&store,&adapter.player,88,FN_PHYSICAL_SLOT,(int)slot,down,fn,now());
}
void beta_macro_fn_changed(bool fn)
{
    if (adapter.initialized && !adapter.reset)
        (void)mm20_trigger_key(&triggers,&store,&adapter.player,88,FN_PHYSICAL_SLOT,-1,false,fn,now());
}
static void info(uint8_t out[32])
{
    const uint8_t q[4]={1,0,0,0};
    mm20_store_request(&store,q,4,out);
    uint32_t flags=get32(out+24);
    if (mm20_player_active(&adapter.player)) flags|=4u;
    if (!beta_keymap_idle()) flags|=8u;
    put32(out+24,flags);
}
unsigned beta_macro_request(const uint8_t *q,unsigned count,uint8_t out[32])
{
    if (!adapter.initialized) { for(unsigned i=0;i<32;++i)out[i]=0;out[0]=5;return 5; }
    if (count==4 && q[0]==1 && q[2]==0 && q[3]==0 && (q[1]==6 || q[1]==8)) {
        if(q[1]==6) { mm20_request_cancel(&adapter.player);adapter.cancel_remote=1;info(out);return out[0]; }
        if(adapter.cancel_remote==0) adapter.cancel_remote=1;
        info(out);return out[0]=adapter.cancel_remote==2?0:4;
    }
    if (count==20 && q[0]==1 && q[1]==7) {
        info(out);
        if(q[2]>=20 || q[3]>4 || q[4]==0 || q[5]>1 || q[6] || q[7] ||
            (get32(q+8)&UINT32_C(0x80000000))==0 || get32(q+16)==0) return out[0]=1;
        if(adapter.cancel_remote==1) return out[0]=4;
        bool same=adapter.remote_length==20;
        for(unsigned i=0;i<20 && same;++i) same=adapter.remote[i]==q[i];
        if(same) return out[0]=adapter.remote_pending?4:adapter.remote_status;
        if(adapter.remote_pending) return out[0]=4;
        adapter.cancel_remote=0;
        for(unsigned i=0;i<20;++i) adapter.remote[i]=q[i];
        adapter.remote_length=20;adapter.remote_status=4;
        __asm volatile("dmb":::"memory");adapter.remote_pending=1;
        return out[0]=4;
    }
    const unsigned n=mm20_store_request(&store,q,count,out);
    if(n!=32) return out[0]=1;
    if(count>=2 && q[1]!=4) { uint32_t flags=get32(out+24);
        if(mm20_player_active(&adapter.player)) flags|=4;
        if(!beta_keymap_idle()) flags|=8;
        put32(out+24,flags); }
    return out[0];
}
void beta_macro_tick(void)
{
    if (!adapter.initialized) return;
    if(beta_nor_clear_locked()) {
        /* Explicit whole-memory maintenance retires virtual holds through
           normal USB copies; it must not read NOR once the wipe owns it. */
        mm20_request_cancel(&adapter.player);
        adapter.remote_pending=adapter.remote_length=0;
        (void)mm20_step(&adapter.player,adapter.now,0,0);
        goto publish;
    }
    if(!adapter.reset && adapter.cancel_remote!=1 && !adapter.remote_pending &&
       !mm20_player_active(&adapter.player) && !mm20_store_needs_step(&store)) return;
    if (adapter.reset) {
        const uint32_t mask=irq_lock();
        adapter.reset=0; adapter.remote_pending=adapter.remote_length=adapter.cancel_remote=adapter.copied=0;
        mm20_reset_usb(&adapter.player);mm20_triggers_init(&triggers);
        cache.count=0;
        irq_unlock(mask);
        const uint8_t abort[4]={1,5,0,0};uint8_t reply[32];
        const uint32_t request_mask=irq_lock();
        (void)mm20_store_request(&store,abort,4,reply);
        irq_unlock(request_mask);
    }
    const uint32_t clock=now();
    if(adapter.cancel_remote==1) {
        const uint32_t mask=irq_lock();
        adapter.remote_pending=adapter.remote_length=0;
        irq_unlock(mask);
        mm20_cancel_owner_mask(&adapter.player,UINT32_C(0x80000000),UINT32_C(0x80000000));
        __asm volatile("dmb":::"memory");adapter.cancel_remote=2;
    }
    if(adapter.remote_pending) {
        uint8_t q[20];for(unsigned i=0;i<20;++i)q[i]=adapter.remote[i];
        unsigned result=0;uint32_t offset,bytes;
        if(!mm20_store_ready(&store) || mm20_store_busy(&store)) result=4;
        else if(get32(q+12)!=mm20_store_revision(&store)) result=8;
        else if(!mm20_store_body(&store,q[2],&offset,&bytes)) result=1;
        else if(q[5]) {
            const Mm20Request request={offset,bytes,get32(q+8),q[2],q[3],q[4]};
            if(!mm20_start(&adapter.player,&request,clock)) result=4;
        } else (void)mm20_release(&adapter.player,get32(q+8),q[2]);
        if(result!=4) {adapter.remote_status=(uint8_t)result;__asm volatile("dmb":::"memory");adapter.remote_pending=0;}
    }
    (void)mm20_step(&adapter.player,clock,read_event,0);
    mm20_store_step(&store);
    if(mm20_store_error(&store)!=0 && store.driver[0]==0) beta_nor_task_recover_idle();
    if(mm20_store_ready(&store) && !mm20_store_busy(&store) && adapter.revision!=mm20_store_revision(&store) && beta_keymap_idle()) {
        adapter.revision=mm20_store_revision(&store);mm20_triggers_init(&triggers);
    }
publish:;
    const unsigned pending=adapter.player.output.pending_kinds;
    if(pending&MM20_KEYBOARD) BYTE(0x20000062u)=1;
    if(pending&MM20_NKRO) BYTE(0x20000066u)=1;
    if(pending&MM20_CONSUMER) BYTE(0x20000064u)=1;
    if(pending&MM20_SYSTEM) BYTE(0x20000065u)=1;
    if(pending&MM20_MOUSE) BYTE(0x20000063u)=1;
}
typedef unsigned(*Send)(unsigned,const uint8_t*,unsigned);

void beta_macro_game_hid(bool entering)
{
    /* The same five native report sources passed to the wrappers below.
       Byte zero is a report ID on EP2 and a modifier byte on EP1. */
    const uint32_t mask = irq_lock();
    BYTE(0x20000046u) = 0; /* Native occupied slots in the boot keyboard report. */
    BYTE(0x2000004Fu) = 0; /* Native Alt state is updated after the game key hook. */
    kd_bytes_zero((void *)(uintptr_t)0x200000A9u, 8);
    kd_bytes_zero((void *)(uintptr_t)0x20001465u, 15);
    kd_bytes_zero((void *)(uintptr_t)0x2000007Fu, 2);
    BYTE(0x2000007Bu) = 0;
    kd_bytes_zero((void *)(uintptr_t)0x2000009Du, 4);
    if (entering) {
        mm20_reset_usb(&adapter.player);
        mm20_triggers_init(&triggers);
        adapter.remote_pending = adapter.remote_length = adapter.copied = 0;
    }
    for (unsigned offset = 0x62; offset <= 0x66; ++offset) BYTE(0x20000000u + offset) = 1;
    irq_unlock(mask);
}

static bool same_bytes(const uint8_t *a,const uint8_t *b,unsigned n)
{for(unsigned i=0;i<n;++i)if(a[i]!=b[i])return false;return true;}
static unsigned send_composed(unsigned ep,const uint8_t *data,unsigned count,unsigned kind)
{
    const Send send=(Send)(uintptr_t)0xB95u;
    if ((beta_game_hid_pending() & kind) != 0) {
        uint8_t neutral[16] = {0};
        if (kind != MM20_KEYBOARD) neutral[0] = data[0];
        const unsigned result = send(ep, neutral, count);
        if (result == 0) {
            beta_game_hid_sent(kind);
            /* A new ordinary report may already be pending after exit. Let
               the native worker retry it after the release is accepted. */
            if (!beta_game_active() && !same_bytes(data, neutral, count)) return 1;
        }
        return result;
    }
    if (beta_game_active()) return 0;
    if(!adapter.initialized || adapter.reset || !mm20_player_active(&adapter.player)) {
        const unsigned result=send(ep,data,count);
        if(result==0 && adapter.initialized && !adapter.reset) {
            if(kind==MM20_KEYBOARD) {for(unsigned i=0;i<8;++i)adapter.last_keyboard[i]=data[i];adapter.copied|=1;}
            if(kind==MM20_NKRO) {for(unsigned i=0;i<16;++i)adapter.last_nkro[i]=data[i];adapter.copied|=2;}
        }
        return result;
    }
    Mm20Snapshot m;mm20_snapshot(&adapter.player,&m);
    uint8_t packet[16]={0};
    if(kind==MM20_KEYBOARD || kind==MM20_NKRO) {
        uint8_t boot[8],nkro[16];
        mm20_merge_keyboard(&m,(const uint8_t *)(uintptr_t)0x200000A9u,(const uint8_t *)(uintptr_t)0x20001464u,boot,nkro);
        /* A physical make can displace a virtual usage from boot to NKRO
           without setting the native NKRO dirty byte. Compare both desired
           reports against their own last accepted copies; never bounce dirty
           flags merely because the other endpoint was visited. */
        if(kind==MM20_KEYBOARD && ((adapter.copied&2u)==0 || !same_bytes(nkro,adapter.last_nkro,16))) BYTE(0x20000066u)=1;
        if(kind==MM20_NKRO && ((adapter.copied&1u)==0 || !same_bytes(boot,adapter.last_keyboard,8))) BYTE(0x20000062u)=1;
        const uint8_t *p=kind==MM20_KEYBOARD?boot:nkro;
        for(unsigned i=0;i<count;++i) packet[i]=p[i];
    } else {
        for(unsigned i=0;i<count;++i)packet[i]=data[i];
        /* A pending macro make must actually be copied before accepting its
           receipt. Later physical consumer edges keep the native last-make
           behavior; a virtual release restores the untouched physical value. */
        if(kind==MM20_CONSUMER && ((packet[1]==0 && packet[2]==0) ||
             ((m.pending_kinds&MM20_CONSUMER)!=0 && m.consumer_code!=0))) {
            const uint16_t usage=mm20_consumer_usage(&m);packet[1]=(uint8_t)usage;packet[2]=(uint8_t)(usage>>8);
        } else if(kind==MM20_SYSTEM) packet[1]|=m.system;
        else if(kind==MM20_MOUSE) {packet[1]|=m.mouse;packet[4]=(uint8_t)mm20_wheel_sum((int8_t)packet[4],m.wheel);}
    }
    const unsigned result=send(ep,packet,count);
    if(result==0 && !adapter.reset) {
        if(kind==MM20_KEYBOARD) {for(unsigned i=0;i<8;++i)adapter.last_keyboard[i]=packet[i];adapter.copied|=1;}
        if(kind==MM20_NKRO) {for(unsigned i=0;i<16;++i)adapter.last_nkro[i]=packet[i];adapter.copied|=2;}
        mm20_accepted(&adapter.player,kind,m.generation);
    }
    return result;
}
#define WRAPPER(name,kind) unsigned name(unsigned ep,const uint8_t *data,unsigned count) {return send_composed(ep,data,count,kind);}
WRAPPER(beta_macro_keyboard,MM20_KEYBOARD)
WRAPPER(beta_macro_nkro,MM20_NKRO)
WRAPPER(beta_macro_consumer,MM20_CONSUMER)
WRAPPER(beta_macro_system,MM20_SYSTEM)
WRAPPER(beta_macro_mouse,MM20_MOUSE)
