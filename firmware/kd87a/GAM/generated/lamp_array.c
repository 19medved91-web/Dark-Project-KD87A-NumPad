#include "medved_lamp_array.h"
static const md_lamp_attribute *properties(const md_lamp_config *c,unsigned i){return c->shared?c->shared:c->lamps+i;}
static bool config_valid(const md_lamp_config *c){
    if(!c||(!c->shared&&!c->lamps)||(c->shared&&!c->locations)||!c->count||c->count>MD_RGB_POINTS||!c->width_um||!c->height_um||!c->depth_um||
       c->width_um>INT32_MAX||c->height_um>INT32_MAX||c->depth_um>INT32_MAX||
       !c->min_interval_us||c->min_interval_us>INT32_MAX||c->kind!=1)return false;
    for(unsigned i=0;i<c->count;i++){
        const md_lamp_attribute *a=properties(c,i);
        uint32_t x=c->shared?c->locations[i].x:a->x,y=c->shared?c->locations[i].y:a->y;
        if(x>c->width_um||y>c->height_um||a->z>c->depth_um||!a->latency_us||a->latency_us>INT32_MAX||
           !a->purposes||!a->levels.intensity)return false;
    }
    return true;
}
static bool valid(const md_lamp_array *s){
    return s&&s->owner==s&&s->epoch&&s->requested<s->config->count;
}
static void colors(md_lamp_color *to,const md_lamp_color *from,unsigned n){for(unsigned i=0;i<n;i++)to[i]=from[i];}
static bool color_valid(const md_lamp_attribute *a,md_lamp_color c){
    return c.intensity<=a->levels.intensity&&(!a->programmable||(c.r<=a->levels.r&&c.g<=a->levels.g&&c.b<=a->levels.b));
}
static md_lamp_color color_for(const md_lamp_attribute *a,md_lamp_color c){
    if(!a->programmable){c.r=a->levels.r;c.g=a->levels.g;c.b=a->levels.b;}return c;
}
static void initialize(md_lamp_array *s,const md_lamp_config *c,uint64_t epoch){
    uint8_t *p=(uint8_t *)s;for(size_t i=0;i<sizeof(*s);i++)p[i]=0;
    s->owner=s;s->config=c;s->epoch=epoch;s->autonomous=true;
}
md_result md_lamp_init(md_lamp_array *s,const md_lamp_config *c,uint64_t epoch){
    if(!s||!epoch||!config_valid(c))return MD_FORMAT;
    initialize(s,c,epoch);return MD_OK;
}
md_result md_lamp_reset(md_lamp_array *s,uint64_t epoch){
    if(!valid(s))return MD_NOT_CONFIGURED;if(epoch<=s->epoch)return MD_STALE;
    const md_lamp_config *c=s->config;initialize(s,c,epoch);return MD_OK;
}
size_t md_lamp_report_size(uint8_t id){
    switch(id){case MD_LAMP_ARRAY:return 23;case MD_LAMP_REQUEST:return 3;case MD_LAMP_RESPONSE:return 30;
    case MD_LAMP_MULTI:return 51;case MD_LAMP_RANGE:return 10;case MD_LAMP_CONTROL:return 2;default:return 0;}
}
md_result md_lamp_get(const md_lamp_array *s,uint8_t id,uint8_t *out,size_t capacity,md_lamp_read *read){
    if(!valid(s))return MD_NOT_CONFIGURED;
    if(!out||!read)return MD_FORMAT;
    if(id!=MD_LAMP_ARRAY&&id!=MD_LAMP_RESPONSE&&id!=MD_LAMP_CONTROL)return MD_UNSUPPORTED;
    size_t n=md_lamp_report_size(id);
    if(capacity<n)return MD_RANGE;
    if(id==MD_LAMP_RESPONSE&&s->query_serial==UINT32_MAX)return MD_RANGE;
    const md_lamp_config *c=s->config;
    for(size_t i=0;i<n;i++)out[i]=0;out[0]=id;
    if(id==MD_LAMP_ARRAY){
        md_put16(out+1,c->count);md_put32(out+3,c->width_um);md_put32(out+7,c->height_um);md_put32(out+11,c->depth_um);
        md_put32(out+15,c->kind);md_put32(out+19,c->min_interval_us);
    }else if(id==MD_LAMP_RESPONSE){
        const md_lamp_attribute *a=properties(c,s->requested);
        uint32_t x=c->shared?c->locations[s->requested].x:a->x,y=c->shared?c->locations[s->requested].y:a->y;
        uint16_t binding=c->shared?c->locations[s->requested].input_binding:a->input_binding;
        md_put16(out+1,s->requested);md_put32(out+3,x);md_put32(out+7,y);md_put32(out+11,a->z);
        md_put32(out+15,a->latency_us);md_put32(out+19,a->purposes);
        out[23]=a->levels.r;out[24]=a->levels.g;out[25]=a->levels.b;out[26]=a->levels.intensity;
        out[27]=a->programmable;md_put16(out+28,binding);
    }else out[1]=s->autonomous;
    *read=(md_lamp_read){s,s->epoch,s->query_serial,s->requested,id};return MD_OK;
}
md_result md_lamp_read_finish(md_lamp_array *s,const md_lamp_read *r){
    if(!valid(s))return MD_NOT_CONFIGURED;
    if(!r)return MD_FORMAT;
    if(r->owner!=s||r->epoch!=s->epoch||r->serial!=s->query_serial||r->lamp!=s->requested)return MD_STALE;
    if(r->report!=MD_LAMP_RESPONSE)return MD_UNSUPPORTED;
    if(s->query_serial==UINT32_MAX)return MD_RANGE;
    s->requested=(uint16_t)((s->requested+1u)%s->config->count);s->query_serial++;return MD_OK;
}
md_result md_lamp_control_check(const md_lamp_array *s,uint8_t mode,const md_lamp_color *base,size_t count){
    if(!valid(s))return MD_NOT_CONFIGURED;
    if(mode>1)return MD_RANGE;
    if(s->autonomous==(mode!=0))return MD_OK;
    if(!mode){
        if(!base||count!=s->config->count)return MD_FORMAT;
        if(s->frame_serial==UINT32_MAX)return MD_RANGE;
        for(unsigned i=0;i<count;i++)if(!color_valid(properties(s->config,i),base[i]))return MD_RANGE;
    }return MD_OK;
}
static md_result control(md_lamp_array *s,uint8_t mode,const md_lamp_color *base,size_t count){
    md_result r=md_lamp_control_check(s,mode,base,count);if(r!=MD_OK)return r;
    if(s->autonomous==(mode!=0))return MD_OK;
    if(!mode){
        for(unsigned i=0;i<count;i++)s->current[i]=color_for(properties(s->config,i),base[i]);
        s->frame_serial++;
    }
    s->autonomous=mode!=0;s->pending=false;return MD_OK;
}
md_result md_lamp_set(md_lamp_array *s,const uint8_t *q,size_t n,const md_lamp_color *base,size_t count){
    if(!valid(s))return MD_NOT_CONFIGURED;
    if(!q||!n||n>64)return MD_FORMAT;
    if(n!=md_lamp_report_size(q[0]))return MD_FORMAT;
    if(q[0]==MD_LAMP_REQUEST){
        if(s->query_serial==UINT32_MAX)return MD_RANGE;
        unsigned id=md_get16(q+1);if(id>=s->config->count)return MD_RANGE;s->requested=(uint16_t)id;s->query_serial++;return MD_OK;
    }
    if(q[0]==MD_LAMP_CONTROL)return control(s,q[1],base,count);
    if(q[0]!=MD_LAMP_MULTI&&q[0]!=MD_LAMP_RANGE)return MD_UNSUPPORTED;
    unsigned flags=q[q[0]==MD_LAMP_MULTI?2:1],used=q[0]==MD_LAMP_MULTI?q[1]:1;
    if(flags>1||used>MD_LAMP_SLOTS)return MD_RANGE;
    unsigned first=0,last=0;
    if(q[0]==MD_LAMP_RANGE){first=md_get16(q+2);last=md_get16(q+4);if(first>last||last>=s->config->count)return MD_RANGE;}
    /* Validate the ENTIRE report, including all lamps in a range, before
       changing either the pending or visible bank. Unused multi slots ignored. */
    for(unsigned k=0;k<used;k++){
        unsigned id=q[0]==MD_LAMP_MULTI?md_get16(q+3+2*k):first;
        if(id>=s->config->count)return MD_RANGE;
        for(unsigned j=0;j<k;j++)if(q[0]==MD_LAMP_MULTI&&id==md_get16(q+3+2*j))return MD_RANGE;
        const uint8_t *v=q+(q[0]==MD_LAMP_MULTI?19+4*k:6);md_lamp_color color={v[0],v[1],v[2],v[3]};
        unsigned end=q[0]==MD_LAMP_MULTI?id:last;
        if(s->config->shared){if(!color_valid(s->config->shared,color))return MD_RANGE;}
        else for(unsigned i=id;i<=end;i++)if(!color_valid(properties(s->config,i),color))return MD_RANGE;
    }
    if(s->autonomous)return MD_OK; /* HUT permits ignored updates in autonomous mode. */
    if(flags&&s->frame_serial==UINT32_MAX)return MD_RANGE;
    if(!s->pending)colors(s->staged,s->current,s->config->count);
    for(unsigned k=0;k<used;k++){
        unsigned id=q[0]==MD_LAMP_MULTI?md_get16(q+3+2*k):first,end=q[0]==MD_LAMP_MULTI?id:last;
        const uint8_t *v=q+(q[0]==MD_LAMP_MULTI?19+4*k:6);md_lamp_color color={v[0],v[1],v[2],v[3]};
        for(unsigned i=id;i<=end;i++)s->staged[i]=color_for(properties(s->config,i),color);
    }
    s->pending=true;
    if(flags){colors(s->current,s->staged,s->config->count);s->pending=false;s->frame_serial++;}return MD_OK;
}
md_result md_lamp_frame(const md_lamp_array *s,md_lamp_color *out,size_t count,uint32_t *serial){
    if(!valid(s)||s->autonomous)return MD_NOT_CONFIGURED;
    if(!out||!serial)return MD_FORMAT;
    if(count!=s->config->count)return MD_RANGE;
    colors(out,s->current,(unsigned)count);*serial=s->frame_serial;return MD_OK;
}
bool md_lamp_frame_valid(const md_lamp_array *s,uint64_t epoch,uint32_t serial){
    return valid(s)&&!s->autonomous&&s->epoch==epoch&&s->frame_serial==serial;
}
