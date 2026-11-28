#include "num_key_events.h"
#include "num_platform.h"
#include "num_keys.h"
#include "num_usb.h"
#include "rgb_crc32.h"

#define KEY_MASK 0x001fffffu
#define MAP_ID 0x4e550001u
#define MAGIC 0x31454b4du /* MKE1 */
enum { SNAPSHOT=1u,EDGE=2u,LOSS=4u,RING_SIZE=8u };
enum { CALC_IDLE, CALC_DOT_PENDING, CALC_HOLD, CALC_CAPTURE };
enum { NO_PULSE, PULSE_MAKE, PULSE_BREAK };
enum { CALC_PROBE, CALC_ENABLE, CALC_PASS, CALC_ACCEPT, CALC_ENTER, CALC_EXIT, CALC_RENEW };
enum { CALC_DOT = 1u << 20,
       CALC_DOT_MS = 120u, CALC_HOLD_MS = 3000u, CALC_LEASE_MS = 1500u };
typedef struct { uint32_t sequence,bitmap; uint8_t flags; } KeyEvent;
static struct {
    KeyEvent ring[RING_SIZE];
    uint8_t reply[64];
    uint32_t nonce,sequence;
    uint32_t masks[20],held,suppressed,armed;
    uint8_t head,count,active,locked,reply_owned,stage_count;
    volatile uint8_t reset_pending;
} events;
_Static_assert(sizeof events<=288u,"bounded NUM event ring, volatile masks and reply");

static struct {
    uint32_t dot_sequence, dot_at, renewed, quarantine;
    uint8_t enabled, mode, pulse, dot_released, dot_for_windows;
} calculator;
_Static_assert(sizeof calculator <= 24u, "bounded NUM calculator routing state");

static void pass_decimal(void) {
    calculator.mode = CALC_IDLE;
    if (calculator.dot_released && calculator.dot_for_windows)
        calculator.pulse = PULSE_MAKE;
    num_usb_refresh_reports();
}

static void leave_calculator(uint32_t bitmap) {
    if (calculator.mode == CALC_DOT_PENDING) {
        pass_decimal();
    } else if (calculator.mode == CALC_CAPTURE) {
        /* Keys used by the calculator remain private until their own break. */
        calculator.quarantine |= bitmap;
        num_usb_refresh_reports();
    }
    calculator.mode = CALC_IDLE;
}

static void calculator_stream_closed(uint32_t bitmap) {
    leave_calculator(bitmap);
    calculator.enabled = 0u;
}

static void calculator_check_timeout(uint32_t now, uint32_t bitmap) {
    if (calculator.mode == CALC_DOT_PENDING && now - calculator.dot_at >= CALC_DOT_MS)
        calculator_stream_closed(bitmap);
    if (calculator.mode >= CALC_HOLD && now - calculator.renewed >= CALC_LEASE_MS)
        calculator_stream_closed(bitmap);
}

static uint8_t calculator_command(uint8_t action, uint32_t nonce, uint32_t sequence) {
    if (action == CALC_PROBE) return 0u;
    if (!events.active || nonce != events.nonce) return 8u;
    if (events.locked) return 4u;

    uint32_t bitmap = num_keys_bitmap();
    uint32_t now = num_platform_millis();
    calculator_check_timeout(now, bitmap);
    if (action == CALC_ENABLE) {
        calculator.enabled = 1u;
        return 0u;
    }
    if (action == CALC_EXIT) {
        leave_calculator(bitmap);
        return 0u;
    }
    if (!calculator.enabled) return 8u;

    if (action == CALC_RENEW) {
        if (calculator.mode < CALC_HOLD) return 8u;
        calculator.renewed = now;
        return 0u;
    }
    if (sequence != calculator.dot_sequence) return 8u;
    if (action == CALC_ENTER) {
        if (calculator.mode == CALC_CAPTURE) return 0u;
        if (calculator.mode != CALC_HOLD || !(bitmap & CALC_DOT)) return 8u;
        if (now - calculator.dot_at < CALC_HOLD_MS) return 4u;
        calculator.mode = CALC_CAPTURE;
        calculator.renewed = now;
        calculator.pulse = NO_PULSE;
        events.armed = 0u;
        num_usb_refresh_reports();
        return 0u;
    }
    if (calculator.mode != CALC_DOT_PENDING) return 8u;
    if (action == CALC_PASS) {
        pass_decimal();
    } else {
        calculator.quarantine |= bitmap & CALC_DOT;
        calculator.mode = calculator.dot_released ? CALC_IDLE : CALC_HOLD;
        calculator.renewed = now;
    }
    return 0u;
}

static uint32_t get32(const uint8_t *p) {
    return (uint32_t)p[0]|(uint32_t)p[1]<<8|(uint32_t)p[2]<<16|(uint32_t)p[3]<<24;
}
static void put32(uint8_t *p,uint32_t value) {
    for(unsigned i=0;i<4u;++i)p[i]=(uint8_t)(value>>(8u*i));
}
static void frame(uint8_t p[64],uint8_t kind,uint8_t flags,uint32_t nonce,
                   uint32_t sequence,uint32_t bitmap) {
    for(unsigned i=0;i<64u;++i)p[i]=0u;
    put32(p,MAGIC);p[4]=1u;p[5]=kind;p[6]=2u;p[7]=flags;
    put32(p+8,num_platform_boot_session());put32(p+12,nonce);
    put32(p+16,sequence);put32(p+20,bitmap&KEY_MASK);put32(p+24,MAP_ID);
    put32(p+60,num_rgb_crc32(p,60u));
}
static void apply_reset(void) {
    if(!events.reset_pending)return;
    const uint32_t bitmap = num_keys_bitmap();
    if (calculator.mode == CALC_CAPTURE) calculator.quarantine |= bitmap;
    else if (calculator.mode == CALC_DOT_PENDING) calculator.quarantine |= bitmap & CALC_DOT;
    calculator.quarantine &= bitmap;
    calculator.mode = CALC_IDLE;
    calculator.enabled = 0u;
    calculator.pulse = NO_PULSE;
    events.active=events.locked=events.head=events.count=events.reply_owned=0u;
    events.stage_count=0u;events.held=events.suppressed=events.armed=0u;
    events.nonce=events.sequence=0u;events.reset_pending=0u;
}
/* Reset may be requested by a bus owner; mutate the ring only in the existing
 * foreground USB service. Current SN32 port also dispatches SET/GET there. */
void num_key_events_reset(void) {events.reset_pending=1u;}
static void push(uint32_t bitmap,uint8_t flags) {
    if(events.sequence>=UINT32_MAX-1u) {
        events.head=events.count=0u;flags=LOSS;events.locked=2u;
        events.sequence=UINT32_MAX;
    } else ++events.sequence;
    unsigned tail=(events.head+events.count)&(RING_SIZE-1u);
    events.ring[tail]=(KeyEvent){events.sequence,bitmap&KEY_MASK,flags};
    ++events.count;
}
void num_key_events_transport_flushed(void) {
    apply_reset();
    if(!events.active||events.locked==2u)return;
    const uint32_t bitmap=num_keys_bitmap()&KEY_MASK;
    calculator_stream_closed(bitmap);
    /* The exact in-flight edge is no longer known. Reuse the existing loss
     * protocol instead of guessing a make/break or clearing held suppression. */
    events.head=events.count=0u;events.armed=0u;events.locked=1u;
    push(bitmap,LOSS);
    if(!bitmap&&events.locked!=2u){push(0u,SNAPSHOT);if(events.locked!=2u)events.locked=0u;}
}
void num_key_events_changed(uint32_t bitmap) {
    apply_reset();
    bitmap&=KEY_MASK;
    uint32_t previous=events.held;events.held=bitmap;
    calculator.quarantine &= bitmap;
    if (!(bitmap & CALC_DOT)) {
        if (calculator.mode == CALC_DOT_PENDING) calculator.dot_released = 1u;
        if (calculator.mode == CALC_HOLD) calculator.mode = CALC_IDLE;
    }
    /* A completing key remains suppressed until its own physical break,
     * including after graceful unsubscribe or a new volatile configuration. */
    events.suppressed&=bitmap;
    if(!events.active||events.locked==2u)return;
    if(events.locked) {
        if(!bitmap){events.armed=0u;push(0u,SNAPSHOT);if(events.locked!=2u)events.locked=0u;}
        return;
    }
    if(events.count==RING_SIZE) {
        /* Never turn a lost make/break into a guessed edge. Notify loss once,
         * cancel host triggers, and wait for a real all-released baseline. */
        calculator_stream_closed(bitmap);
        events.head=events.count=0u;events.armed=0u;events.locked=1u;push(bitmap,LOSS);
        if(!bitmap&&events.locked!=2u){push(0u,SNAPSHOT);if(events.locked!=2u)events.locked=0u;}
        return;
    }
    if (calculator.mode == CALC_CAPTURE) {
        /* Calculator makes and breaks, including the four top-row keys,
         * all use the same ordered raw event stream. */
        push(bitmap, EDGE);
        if (events.locked == 2u) calculator_stream_closed(bitmap);
        return;
    }
    /* Match the host's release-first phase, then ascending physical makes.
     * No key wait/window is inserted, and the first chord prefix may pass. */
    for(unsigned id=0;id<20u;++id)
        if(events.masks[id]&&(bitmap&events.masks[id])!=events.masks[id])
            events.armed&=~(1u<<id);
    uint32_t working=previous&bitmap&~calculator.quarantine;
    uint32_t fresh=bitmap&~previous&~calculator.quarantine;
    for(unsigned key=0;key<21u;++key) {
        uint32_t bit=1u<<key;if(!(fresh&bit))continue;
        working|=bit;unsigned selected=20u,best=0u;
        for(unsigned id=0;id<20u;++id) {
            uint32_t mask=events.masks[id];
            if(!mask||(events.armed&(1u<<id))||!(mask&bit)||(working&mask)!=mask)continue;
            unsigned weight=0u;for(uint32_t v=mask;v;v&=v-1u)++weight;
            if(weight>best){selected=id;best=weight;}
        }
        if(selected<20u){events.armed|=1u<<selected;events.suppressed|=bit;}
    }
    push(bitmap,EDGE);
    if (events.locked == 2u) {
        calculator_stream_closed(bitmap);
    } else if (calculator.enabled && (fresh & CALC_DOT)) {
        /* A second make supersedes an unresolved candidate. Replay the
         * released tap first and keep this press on its ordinary route. */
        if (calculator.mode == CALC_DOT_PENDING) {
            pass_decimal();
        } else {
            calculator.mode = CALC_DOT_PENDING;
            calculator.dot_sequence = events.sequence;
            /* Use the scan timestamp shared with the following USB visit.
             * A SysTick during the scan must not make a new dot look expired. */
            calculator.dot_at = num_keys_scan_tick();
            calculator.dot_for_windows = (events.suppressed & CALC_DOT) == 0u;
            calculator.dot_released = 0u;
        }
    }
}
uint32_t num_key_events_ordinary_keys(uint32_t bitmap) {
    if (calculator.mode == CALC_CAPTURE) return 0u;
    bitmap &= ~calculator.quarantine;
    if (!events.reset_pending) bitmap &= ~events.suppressed;
    if (calculator.mode == CALC_DOT_PENDING || calculator.pulse == PULSE_BREAK)
        bitmap &= ~CALC_DOT;
    if (calculator.pulse == PULSE_MAKE) bitmap |= CALC_DOT;
    return bitmap;
}

void num_key_events_reports_published(void) {
    if (calculator.pulse == NO_PULSE) return;
    calculator.pulse = calculator.pulse == PULSE_MAKE ? PULSE_BREAK : NO_PULSE;
    num_usb_refresh_reports();
}

void num_key_events_service(uint32_t now) {
    apply_reset();
    if (calculator.mode != CALC_IDLE)
        calculator_check_timeout(now, num_keys_bitmap());
    if(!events.active||!events.count||!num_platform_usb_ready(0x82u))return;
    const KeyEvent *e=&events.ring[events.head];
    uint8_t packet[64];frame(packet,0x40u,e->flags,events.nonce,e->sequence,e->bitmap);
    if(num_platform_usb_send(0x82u,packet,64u)) {
        events.head=(uint8_t)((events.head+1u)&(RING_SIZE-1u));--events.count;
    }
}
void num_key_events_reply_release(void) {events.reply_owned=0u;}
uint8_t num_key_events_reply(uint8_t p[64]) {
    if(events.reset_pending||!events.reply_owned)return 0u;
    for(unsigned i=0;i<64u;++i)p[i]=events.reply[i];
    return 1u;
}
uint8_t num_key_events_control(const uint8_t p[64]) {
    if(get32(p)!=MAGIC)return 0u;
    apply_reset();
    uint8_t op=p[5],status=0u;
    uint32_t session=num_platform_boot_session(),nonce=get32(p+12);
    if(p[4]!=1u||op>4u||p[6]!=2u||p[7]||!nonce||
       get32(p+60)!=num_rgb_crc32(p,60u))status=1u;
    unsigned first=0u,count=0u;
    if(op==3u) {
        first=p[16];count=p[17];
        if(first>=20u||!count||count>8u||count>20u-first||p[18]||p[19])status=1u;
        for(unsigned i=0;!status&&i<count;++i)if(get32(p+20u+4u*i)&~KEY_MASK)status=1u;
        for(unsigned i=20u+4u*count;!status&&i<60u;++i)if(p[i])status=1u;
    } else if (op == 4u) {
        const uint8_t action = p[16];
        const uint32_t sequence = get32(p + 20);
        const uint8_t needs_sequence = (uint8_t)(action >= CALC_PASS && action <= CALC_ENTER);
        if (action > CALC_RENEW || p[17] || p[18] || p[19] ||
            (sequence != 0u) != needs_sequence) status = 1u;
        for (unsigned i=24u; !status && i<60u; ++i) if (p[i]) status=1u;
    } else for(unsigned i=16u;!status&&i<60u;++i)if(p[i])status=1u;
    if(!status&&get32(p+8)!=session&&!(op==0u&&!get32(p+8)))status=8u;
    if(!status&&op==2u&&events.nonce&&nonce!=events.nonce)status=8u;
    if(!status&&op==3u) {
        if(first==0u&&nonce!=events.nonce) {
            /* Explicit configuration begin takes over a closed/crashed host's
             * old subscription. It never releases a suppressed held key. */
            calculator_stream_closed(num_keys_bitmap());
            events.active=events.locked=events.head=events.count=events.stage_count=0u;
            events.nonce=nonce;events.sequence=events.armed=0u;
            for(unsigned id=0;id<20u;++id)events.masks[id]=0u;
        }
        if(events.active)status=4u;
        else if(nonce!=events.nonce||first>events.stage_count)status=8u;
        else if(first<events.stage_count) {
            if(first+count>events.stage_count)status=8u;
            for(unsigned i=0;!status&&i<count;++i)
                if(events.masks[first+i]!=get32(p+20u+4u*i))status=8u;
        } else {
            for(unsigned i=0;i<count;++i)events.masks[first+i]=get32(p+20u+4u*i);
            events.stage_count=(uint8_t)(first+count);
        }
    }
    if(!status&&op==1u) {
        if(nonce!=events.nonce||events.stage_count!=20u)status=8u;
        for(unsigned a=0;!status&&a<20u;++a)if(events.masks[a])
            for(unsigned b=0;b<a;++b)if(events.masks[b]&&
                ((events.masks[a]&events.masks[b])==events.masks[a]||
                 (events.masks[a]&events.masks[b])==events.masks[b])){status=1u;break;}
    }
    if(!status&&op==1u&&(!events.active||events.nonce!=nonce)) {
        events.head=events.count=events.locked=0u;
        events.nonce=nonce;events.sequence=events.armed=0u;events.active=1u;
        events.held=num_keys_bitmap();
        push(num_keys_bitmap(),SNAPSHOT);
    } else if(!status&&op==2u) {
        calculator_stream_closed(num_keys_bitmap());
        events.active=events.locked=events.head=events.count=0u;
        events.stage_count=0u;events.armed=0u;
        for(unsigned id=0;id<20u;++id)events.masks[id]=0u;
    }
    if (!status && op == 4u)
        status = calculator_command(p[16], nonce, get32(p + 20));
    frame(events.reply,(uint8_t)(0x80u|op),status,nonce,
          op==3u?events.stage_count:events.sequence,num_keys_bitmap());
    events.reply_owned=1u;return 1u;
}
