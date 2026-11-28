#include "medved.h"
#include "medved_reactive_patterns.h"
extern uint32_t beta_rgb_profile_delta(unsigned profile,uint32_t elapsed);
/* Initialization preserves the former all-zero geometry before board binding. */
static const md_rgb_geometry empty_geometry={0};
_Static_assert(MD_RGB_POINTS == 21u, "NUM RGB slot capacity");
md_result md_device_set_geometry(md_device *d, const md_rgb_geometry *g) {
    if (!d || !g) return MD_FORMAT;
    if (d->exhausted || !d->boot) return MD_STALE;
    if (d->geometry->map_id || d->loaded || d->permitted || d->staging.active ||
        d->have_reply) return MD_BUSY;
    if (!md_rgb_geometry_valid(g) || g->target != MD_DEVICE_TARGET(d) || g->count != MD_DEVICE_COUNT(d))
        return MD_RANGE;
    d->geometry = g;
    return MD_OK;
}
static void spatial_configure(md_profile *p, const md_rgb_geometry *g, bool radar, bool snake) {
    md_radar_configure(&p->radar, &p->spatial, g, p->keys, radar);
    md_snake_configure(&p->snake, &p->spatial, g, p->keys, snake);
}
/* Layout membership/bounds do not change during animation. Preserve the
   previous render formulas, but prepare their normalized offsets on settings. */
static __attribute__((noinline)) void render_layout(md_profile *p,const md_rgb_geometry *g,unsigned count){
 uint16_t minx[2]={4095,4095},miny[2]={4095,4095},maxx[2]={0},maxy[2]={0};
 for(unsigned n=0;n<9;n++)p->members[n]=0;
 for(unsigned i=0;i<count;i++){
  const md_key_config *k=&p->keys[i];if(!(k->options&1u))continue;
  p->members[k->effect]++;
  if(k->effect==1u||k->effect==4u){
   unsigned f=k->effect==4u;md_rgb_point q=g->points[i];
   if(q.x<minx[f])minx[f]=q.x;if(q.y<miny[f])miny[f]=q.y;
   if(q.x>maxx[f])maxx[f]=q.x;if(q.y>maxy[f])maxy[f]=q.y;
  }
 }
 for(unsigned i=0;i<count;i++){
  const md_key_config *k=&p->keys[i];p->spatial_phase[i]=0;
  if((k->options&1u)&&(k->effect==1u||k->effect==4u)){
   unsigned f=k->effect==4u;md_rgb_point q=g->points[i];
   p->spatial_phase[i]=(k->direction&1u)?md_rgb_spatial_phase(q.y,miny[f],maxy[f],k->direction<2u):
     md_rgb_spatial_phase(q.x,minx[f],maxx[f],k->direction<2u);
  }
 }
}
static __attribute__((noinline)) uint8_t star_speed(const md_profile *p, unsigned count) {
    unsigned sum = 0, n = 0;
    for (unsigned i = 0; i < count; i++)
        if (p->keys[i].effect == 6 && (p->keys[i].options & 1u)) {
            sum += p->keys[i].speed; n++;
        }
    return n ? (uint8_t)((sum + n / 2u) / n) : 1;
}
md_result md_device_init(md_device *d, md_target target, uint8_t count, uint64_t boot,
                         uint32_t now) {
    if (!d)
        return MD_FORMAT;
    *d = (md_device){0};
    d->geometry = &empty_geometry;
    if(target!=MD_NUM||count!=21u)return MD_RANGE;
    d->target = (uint8_t)target;
    d->count = count;
    d->boot = boot;
    d->generation = 1;
    d->last_tick = now;
    if (!boot) {
        d->exhausted = true;
        return MD_STALE;
    }
    return MD_OK;
}
bool md_device_lit(const md_device *d) {
    return !d->exhausted && d->permitted && d->wanted && !d->suspended &&
           (d->loaded & (1u<<d->selected));
}
md_result md_device_check_validated_settings(const md_device *d,uint8_t profile,const uint8_t *object,uint32_t revision){
    if(!d)return MD_FORMAT;if(profile>=MD_PROFILES)return MD_RANGE;
    if(d->exhausted||!d->boot||d->suspended)return MD_STALE;
    for(unsigned i=0;i<MD_DEVICE_COUNT(d);i++){
        unsigned effect=object[8+i*MD_CONFIG_BYTES];
        if((effect==1||effect==2||effect==4||effect==6||effect==8)&&!d->geometry->map_id)return MD_UNSUPPORTED;
        if(effect==8&&!d->geometry->axes_valid)return MD_UNSUPPORTED;
    }
    if(revision!=d->profiles[profile].revision)return MD_CONFLICT;
    if(revision==UINT32_MAX||d->render_generation==UINT32_MAX)return MD_STALE;
    return MD_OK;
}
md_result md_device_apply_check(const md_device *d,uint8_t profile,const uint8_t *object,size_t length,uint32_t revision){
    if(!d)return MD_FORMAT;if(profile>=MD_PROFILES)return MD_RANGE;
    if(d->exhausted||!d->boot||d->suspended)return MD_STALE;
    md_result result=md_object_check(object,length,MD_DEVICE_COUNT(d));
    if(result!=MD_OK)return result;
    return md_device_check_validated_settings(d,profile,object,revision);
}
md_result md_device_apply_settings(md_device *d,uint8_t profile,const uint8_t *object,
    size_t length,uint32_t expected_revision,bool select,bool enabled){
    md_result result=md_device_apply_check(d,profile,object,length,expected_revision);if(result!=MD_OK)return result;
    md_device_commit_settings(d,profile,object,select,enabled);
    return MD_OK;
}
void md_device_commit_settings(md_device *d,uint8_t profile,const uint8_t *object,bool select,bool enabled){
    uint8_t stars[MD_STAR_MASK_BYTES]={0};
    for(unsigned i=0;i<MD_DEVICE_COUNT(d);i++)if(object[8+i*MD_CONFIG_BYTES]==6&&(object[8+i*MD_CONFIG_BYTES+4]&1u))stars[i/8u]|=(uint8_t)(1u<<(i%8u));
    bool profile_event=select&&(!d->permitted||d->selected!=profile);
    md_profile *p=&d->profiles[profile];
    bool rebuild_ripple = !p->revision || p->seed != md_get32(object + 4);
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
        const uint8_t *key = object + 8u + i * MD_CONFIG_BYTES;
        bool ripple_member = key[0] == 7 && (key[4] & 1u);
        bool was = (p->ripple.eligible[i / 8u] & (1u << (i % 8u))) != 0;
        if (ripple_member != was) rebuild_ripple = true;
    }
    if (rebuild_ripple) md_ripple_start(&p->ripple, MD_DEVICE_COUNT(d), md_get32(object + 4), object[2]);
    unsigned ripple_rank = 0;
    bool rebuild_radar = !p->revision, rebuild_snake = !p->revision;
    unsigned reset_reactions = 0;
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
        md_key_config next;
        md_config_decode(object + 8 + i * MD_CONFIG_BYTES, &next);
        uint8_t owner = (next.options & 1u) && (next.effect == 2 || next.effect == 8) ? next.effect : 0;
        uint8_t old = p->spatial.owner[i];
        if (old != owner) {
            if (old == 2 || owner == 2) rebuild_radar = true;
            if (old == 8 || owner == 8) rebuild_snake = true;
        }
        (void)md_spatial_assign(&p->spatial, (uint8_t)i, owner);
        md_ripple_configure_slot(&p->ripple, (uint8_t)i, rebuild_ripple ? NULL : &p->keys[i],
                                 &next, (uint8_t)ripple_rank);
        if (next.effect == 7 && (next.options & 1u)) ripple_rank++;
        bool fresh = p->revision == 0;
        if (fresh || p->keys[i].effect != next.effect) {
            p->phase[i] = 0;
            if (fresh || p->keys[i].effect == 3 || next.effect == 3)
                reset_reactions |= MD_REACTION_BASE;
        }
        unsigned period = md_rgb_period(next.effect,next.speed);
        if (!fresh && p->keys[i].effect == next.effect) {
            unsigned before = md_rgb_period(p->keys[i].effect,p->keys[i].speed);
            p->phase[i] = p->phase[i]*period/before;
        }
        p->phase[i] %= period;
        if (fresh || (p->keys[i].options & 121u) != (next.options & 121u) ||
            p->keys[i].overlay_brightness != next.overlay_brightness ||
            p->keys[i].overlay.r != next.overlay.r || p->keys[i].overlay.g != next.overlay.g ||
            p->keys[i].overlay.b != next.overlay.b)
            reset_reactions |= MD_REACTION_OVERLAY;
        p->keys[i] = next;
    }
    if (reset_reactions != 0) beta_rgb_reaction_reset(d, reset_reactions);
    render_layout(p,d->geometry,MD_DEVICE_COUNT(d));
    bool rebuild_stars = !p->revision || p->seed != md_get32(object + 4);
    for (unsigned i = 0; i < MD_STAR_MASK_BYTES; i++)
        if (stars[i] != p->stars.eligible[i]) rebuild_stars = true;
    p->revision++;
    p->seed = md_get32(object + 4);
    p->speed = object[2];
    p->brightness = object[3];
    spatial_configure(p, d->geometry, rebuild_radar, rebuild_snake);
    md_ripple_speed(&p->ripple, p->speed);
    if (rebuild_stars && d->geometry->map_id)
        md_stars_start(&p->stars, d->geometry, stars, p->seed, star_speed(p, MD_DEVICE_COUNT(d)));
    else if (d->geometry->map_id)
        md_stars_speed(&p->stars, star_speed(p, MD_DEVICE_COUNT(d)));
    d->loaded |= (uint8_t)(1u << profile);
    d->render_generation++;
    if (select) {
        d->selected=profile;
        if(profile_event)d->profile_serial=d->render_generation;
        d->permitted = true;
        d->wanted = enabled;
    }
}
void md_device_tick(md_device *d, uint32_t now) {
    const uint32_t elapsed = now - d->last_tick;
    d->last_tick = now;
    if(!elapsed)return;
    for (unsigned profile = 0; profile<MD_PROFILES; profile++) {
        if (!(d->loaded & (1u << profile)))
            continue;
        md_profile *p = &d->profiles[profile];
        const uint32_t delta = beta_rgb_profile_delta(profile,elapsed);
        if (!delta) continue;
        beta_rgb_reaction_tick(d, delta);
        if (!p->paused) {
            md_radar_tick(&p->radar, &p->spatial, d->geometry, p->keys, delta);
            md_snake_tick(&p->snake, &p->spatial, p->keys, delta);
        }
        if (!p->paused) md_ripple_tick(&p->ripple, p->keys, delta);
        if (!p->paused && d->geometry->map_id) md_stars_tick(&p->stars, d->geometry, delta);
        for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
            // Only these basic animations consume the per-key phase.
            const uint8_t effect = p->keys[i].effect;
            if (!p->paused && (effect == 1 || effect == 4 || effect == 5)) {
                const uint16_t period = md_rgb_period(effect,p->keys[i].speed);
                p->phase[i] = md_rgb_phase_step(p->phase[i],delta,period);
            }
        }
    }
}
void md_device_key(md_device *d, uint8_t slot, bool down) {
    if (slot >= MD_DEVICE_COUNT(d) || !down || !d->permitted || !(d->loaded & (1u<<d->selected)))
        return;
    md_profile *p = &d->profiles[d->selected];
    const md_key_config *key = &p->keys[slot];
    if (!(key->options & 1u)) return;
    beta_rgb_reaction_key(d, slot);
}
