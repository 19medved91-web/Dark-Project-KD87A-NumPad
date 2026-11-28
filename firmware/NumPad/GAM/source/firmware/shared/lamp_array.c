/* HID LampArray wire format follows Microsoft's MIT reference, retained in
 * reference/. Fixed buffers, bounded work, no allocation, flash or timers. */
#include "lamp_array.h"
static uint16_t get16(const uint8_t *p) { return (uint16_t)(p[0]|((uint16_t)p[1]<<8)); }
static void put16(uint8_t *p,uint16_t v) { p[0]=(uint8_t)v;p[1]=(uint8_t)(v>>8); }
static void put32(uint8_t *p,uint32_t v) {
    for(unsigned i=0;i<4u;++i)p[i]=(uint8_t)(v>>(8u*i));
}
void lamp_init(volatile LampState *s) {
    volatile uint8_t *p=(volatile uint8_t *)s;
    for(unsigned i=0;i<sizeof *s;++i)p[i]=0u;
    s->autonomous=1u;
}
void lamp_gate(volatile LampState *s,uint8_t allowed) {
    s->allowed=(uint8_t)!!allowed;
    /* Permission alone never renders: a previously completed Windows frame
     * may be used by a static scene; partial frames cannot activate it. */
    if(!s->allowed)s->active=0u;
}
void lamp_latch(volatile LampState *s) {
    /* Caller serializes with USB reception. Latch once per existing RGB frame. */
    s->active=(uint8_t)(s->allowed&&!s->autonomous&&s->received);
    if(!s->active)return;
    if(!s->pending)return;
    for(unsigned i=0;i<LAMP_COUNT;++i) {
        for(unsigned c=0;c<3u;++c)s->frame[i][c]=s->committed[i][c];
        s->frame_intensity[i]=s->committed_intensity[i];
    }
    s->latched_revision=s->revision;
    s->pending=0u;
}
void lamp_status(volatile LampState *s,volatile uint8_t *p) {
    p[9]=s->allowed;p[10]=(uint8_t)(s->allowed&&s->active);p[11]=0x51u;
    p[12]=1u;p[13]=LAMP_COUNT;
}
uint16_t lamp_get(volatile LampState *s,const LampPosition *pos,
                  uint8_t id,uint8_t *p,uint16_t capacity) {
    static const uint8_t sizes[6]={23u,3u,29u,51u,10u,2u};
    if(!p||id<LAMP_FIRST_ID||id>LAMP_LAST_ID)return 0u;
    unsigned n=sizes[id-LAMP_FIRST_ID];
    if(capacity<n)return 0u;
    for(unsigned i=0;i<n;++i)p[i]=0u;
    p[0]=id;
    if(id==1u) {
        uint32_t width=0u,height=0u;
        for(unsigned i=0;i<LAMP_COUNT;++i) {
            if(pos[i].x>width)width=pos[i].x;
            if(pos[i].y>height)height=pos[i].y;
        }
        put16(p+1,LAMP_COUNT);put32(p+3,width+9525u);
        put32(p+7,height+9525u);put32(p+11,1000u);
        put32(p+15,1u);put32(p+19,20000u);
    } else if(id==2u)put16(p+1,s->requested);
    else if(id==3u) {
        unsigned i=s->requested;
        if(i>=LAMP_COUNT)i=0u;
        put16(p+1,(uint16_t)i);put32(p+3,pos[i].x);put32(p+7,pos[i].y);
        put32(p+15,20000u);put32(p+19,1u);
        p[23]=p[24]=p[25]=255u;
        /* Intensity is applied once in software, before the existing PWM. */
        p[26]=255u;p[27]=1u;p[28]=pos[i].key;
        s->requested=(uint8_t)(i+1u<LAMP_COUNT?i+1u:0u);
    } else if(id==6u)p[1]=s->autonomous;
    return (uint16_t)n;
}
static void colour(volatile LampState *s,unsigned i,const uint8_t *p) {
    if(i>=LAMP_COUNT)return;
    for(unsigned c=0;c<3u;++c)s->staged[i][c]=p[c];
    s->staged_intensity[i]=p[3];
}
static void commit(volatile LampState *s) {
    for(unsigned i=0;i<LAMP_COUNT;++i) {
        for(unsigned c=0;c<3u;++c)s->committed[i][c]=s->staged[i][c];
        s->committed_intensity[i]=s->staged_intensity[i];
    }
    ++s->revision;
    s->received=s->pending=1u;
}
uint8_t lamp_set(volatile LampState *s,uint8_t id,const uint8_t *p,uint16_t size) {
    if(!p||size<2u||size>64u||p[0]!=id)return 0u;
    if(id==2u&&size>=3u) {
        unsigned i=get16(p+1);s->requested=(uint8_t)(i<LAMP_COUNT?i:0u);
    } else if(id==4u&&size>=51u) {
        if(p[1]>8u||p[2]>1u)return 0u;
        for(unsigned i=0;i<p[1];++i)if(get16(p+3u+2u*i)>=LAMP_COUNT)return 0u;
        for(unsigned i=0;i<p[1];++i)colour(s,get16(p+3u+2u*i),p+19u+4u*i);
        if(p[2]&1u)commit(s);
    } else if(id==5u&&size>=10u) {
        unsigned a=get16(p+2),b=get16(p+4);
        if(p[1]>1u||a>b||b>=LAMP_COUNT)return 0u;
        for(unsigned i=a;i<=b;++i)colour(s,i,p+6);
        if(p[1]&1u)commit(s);
    } else if(id==6u&&p[1]<=1u) {
        s->autonomous=p[1];
        if(p[1])s->received=0u;
    }
    else return 0u;
    return 1u;
}
