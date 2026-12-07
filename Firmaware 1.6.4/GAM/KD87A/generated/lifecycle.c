#include "medved.h"
extern uint32_t beta_rgb_profile_delta(unsigned profile,uint32_t elapsed);
extern void beta_rgb_reaction_reset(md_profile *);
extern void beta_rgb_reaction_tick(md_profile *,uint32_t);
extern void beta_rgb_reaction_key(md_device *,uint8_t);
/* Initialization preserves the former all-zero geometry before board binding. */
static const md_rgb_geometry empty_geometry={0};
_Static_assert(MD_RGB_POINTS == 85u, "KD RGB slot capacity");
md_result md_device_set_geometry(md_device *d, const md_rgb_geometry *g) {
    if (!d || !g) return MD_FORMAT;
    if (d->exhausted || !d->boot) return MD_STALE;
    if (d->geometry->map_id || d->loaded || d->permitted || d->staging.active ||
        d->last_sequence || d->have_reply) return MD_BUSY;
    if (!md_rgb_geometry_valid(g) || g->target != MD_DEVICE_TARGET(d) || g->count != MD_DEVICE_COUNT(d))
        return MD_RANGE;
    d->geometry = g;
    return MD_OK;
}
uint32_t md_device_effects(const md_device *d) {
    return MD_EFFECTS_IMPLEMENTED | (d->geometry->map_id ? MD_EFFECTS_WITH_GEOMETRY |
        (d->geometry->axes_valid ? MD_EFFECTS_WITH_AXES : 0u) : 0u);
}
static void spatial_configure(md_profile *p, const md_rgb_geometry *g, bool radar, bool snake) {
    md_radar_configure(&p->radar, &p->spatial, g, p->keys, radar);
    md_snake_configure(&p->snake, &p->spatial, g, p->keys, snake);
}
/* Layout membership/bounds do not change during animation. Preserve the
   previous render formulas, but prepare their normalized offsets on settings. */
static void render_layout(md_profile *p,const md_rgb_geometry *g,unsigned count){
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
static uint8_t star_speed(const md_profile *p, unsigned count) {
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
    if(target!=MD_KD||count!=85u)return MD_RANGE;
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
void md_device_clear_rgb(md_device *d){
    d->permitted=false;d->wanted=false;d->loaded=0;d->selected=0;d->profile_serial=0;
    for(unsigned p=0;p<MD_PROFILES;p++)d->profiles[p]=(md_profile){0};
}
void md_device_event(md_device *d, md_event event) {
    if (event == MD_USB_SUSPEND) {
        if(d->rgb_commands&&d->rgb_commands->access)(void)d->rgb_commands->access(d->rgb_commands->context,MD_SHUTDOWN);
        d->suspended = true;
        if (d->render_generation == UINT32_MAX)
            d->exhausted = true;
        else
            d->render_generation++;
        return;
    }
    if (event == MD_USB_RESUME) {
        d->suspended = false;
        return;
    }
    if (event != MD_USB_RESET && event != MD_USB_DECONFIGURED && event != MD_PHYSICAL_DETACH &&
        event != MD_HOST_SHUTDOWN)
        return;
    if(!d->rgb_commands)md_device_clear_rgb(d);
    if(d->rgb_commands&&d->rgb_commands->access)(void)d->rgb_commands->access(d->rgb_commands->context,MD_SHUTDOWN);
    d->suspended = false;
    d->staging = (md_staging){0};
    d->have_reply = false;
    d->last_sequence = 0;
    if (d->generation == UINT32_MAX)
        d->exhausted = true;
    else
        d->generation++;
    /* An attached durable owner retains accepted profiles across USB/session changes. */
}
bool md_device_lit(const md_device *d) {
    return !d->exhausted && d->permitted && d->wanted && !d->suspended &&
           (d->loaded & (1u<<d->selected));
}
static md_result redraw(md_device *d) {
    if (d->render_generation == UINT32_MAX) {
        md_device_event(d, MD_HOST_SHUTDOWN);
        d->exhausted = true;
        return MD_STALE;
    }
    d->render_generation++;
    return MD_OK;
}
md_result md_device_light(md_device *d, bool enabled) {
    if (!d->permitted || d->exhausted)
        return MD_NOT_CONFIGURED;
    md_result result = redraw(d);
    if (result == MD_OK)
        d->wanted = enabled;
    return result;
}
md_result md_device_select(md_device *d, uint8_t profile) {
    if (!d) return MD_FORMAT;
    if (profile>=MD_PROFILES)
        return MD_RANGE;
    if (d->suspended) return MD_STALE;
    if (!d->permitted || d->exhausted || !(d->loaded & (1u << profile)))
        return MD_NOT_CONFIGURED;
    md_result result=redraw(d);
    if(result==MD_OK){d->selected=profile;d->profile_serial=d->render_generation;}
    return result;
}
md_result md_device_pause(md_device *d) {
    if (!d->permitted || d->exhausted || !(d->loaded & (1u<<d->selected)))
        return MD_NOT_CONFIGURED;
    md_result result = redraw(d);
    if (result == MD_OK)
        d->profiles[d->selected].paused = !d->profiles[d->selected].paused;
    return result;
}
static uint8_t speed_step(uint8_t value, int8_t step) {
    if (step > 0)
        return value < 6 ? (uint8_t)(value + 1) : value;
    return value > 1 ? (uint8_t)(value - 1) : value;
}
static uint8_t brightness_step(uint8_t value, int8_t step) {
    if (step > 0) return value < MD_RGB_BRIGHTNESS_MAX ? (uint8_t)(value + 1) : value;
    return value ? (uint8_t)(value - 1) : 0;
}
md_result md_device_brightness(md_device *d, int8_t step) {
    if (step != 1 && step != -1)
        return MD_RANGE;
    if (!d->permitted || d->exhausted || !(d->loaded & (1u<<d->selected)))
        return MD_NOT_CONFIGURED;
    md_profile *p = &d->profiles[d->selected];
    uint8_t next = brightness_step(p->brightness, step);
    bool changed = p->brightness != next;
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++)
        if (p->keys[i].brightness != next || p->keys[i].overlay_brightness != next)
            changed = true;
    if (!changed)
        return MD_OK;
    if (p->revision == UINT32_MAX)
        return MD_STALE;
    md_result result = redraw(d);
    if (result != MD_OK)
        return result;
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
        p->keys[i].brightness = next;
        p->keys[i].overlay_brightness = next;
    }
    p->brightness = next;
    spatial_configure(p, d->geometry, false, false);
    p->revision++;
    return MD_OK;
}
md_result md_device_apply_check(const md_device *d,uint8_t profile,const uint8_t *object,size_t length,uint32_t revision){
    if(!d)return MD_FORMAT;if(profile>=MD_PROFILES)return MD_RANGE;
    if(d->exhausted||!d->boot||d->suspended)return MD_STALE;
    md_result r=md_object_check(object,length,MD_DEVICE_COUNT(d));if(r!=MD_OK)return r;
    for(unsigned i=0;i<MD_DEVICE_COUNT(d);i++){
        unsigned effect=object[8+i*MD_CONFIG_BYTES];
        if((effect==1||effect==2||effect==4||effect==6||effect==8)&&!d->geometry->map_id)return MD_UNSUPPORTED;
        if(effect==8&&!d->geometry->axes_valid)return MD_UNSUPPORTED;
    }
    if(revision!=d->profiles[profile].revision)return MD_CONFLICT;
    if(revision==UINT32_MAX||d->render_generation==UINT32_MAX)return MD_STALE;
    return MD_OK;
}
md_result md_device_apply_settings(md_device *d,uint8_t profile,const uint8_t *object,
    size_t length,uint32_t expected_revision,bool select,bool enabled){
    md_result result=md_device_apply_check(d,profile,object,length,expected_revision);if(result!=MD_OK)return result;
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
    bool reset_reactions = !p->revision;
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
            reset_reactions |= p->keys[i].effect == 3 || next.effect == 3;
        }
        unsigned period = md_rgb_period(next.effect,next.speed);
        if (!fresh && p->keys[i].effect == next.effect) {
            unsigned before = md_rgb_period(p->keys[i].effect,p->keys[i].speed);
            p->phase[i] = p->phase[i]*period/before;
        }
        p->phase[i] %= period;
        const md_key_config *previous = &p->keys[i];
        if (((previous->options | next.options) & 8u) &&
            ((previous->options & 121u) != (next.options & 121u) ||
             previous->overlay_brightness != next.overlay_brightness ||
             previous->overlay.r != next.overlay.r || previous->overlay.g != next.overlay.g ||
             previous->overlay.b != next.overlay.b))
            reset_reactions = true;
        if (next.effect == 3 && ((previous->options ^ next.options) & 5u))
            reset_reactions = true;
        p->keys[i] = next;
    }
    if (reset_reactions) beta_rgb_reaction_reset(p);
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
    return MD_OK;
}
md_result md_device_speed(md_device *d, int8_t step) {
    if (!d)
        return MD_FORMAT;
    if (step != 1 && step != -1)
        return MD_RANGE;
    if (!d->permitted || d->exhausted || d->suspended || !(d->loaded & (1u<<d->selected)))
        return MD_NOT_CONFIGURED;
    md_profile *p = &d->profiles[d->selected];
    bool changed = p->speed != speed_step(p->speed, step);
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++)
        if (p->keys[i].speed != speed_step(p->keys[i].speed, step))
            changed = true;
    if (!changed)
        return MD_OK;
    if (p->revision == UINT32_MAX || d->render_generation == UINT32_MAX)
        return MD_STALE;
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
        uint8_t speed = speed_step(p->keys[i].speed, step);
        uint32_t before=md_rgb_period(p->keys[i].effect,p->keys[i].speed),
                 after=md_rgb_period(p->keys[i].effect,speed);
        /* Preserve cycle position with one bounded integer rounding, never restart the base. */
        p->phase[i] = p->phase[i] * after / before; /* Both periods <=8000: product fits u32. */
        p->keys[i].speed = speed;
    }
    p->speed = speed_step(p->speed, step);
    spatial_configure(p, d->geometry, false, false);
    md_ripple_speed(&p->ripple, p->speed);
    if (d->geometry->map_id) md_stars_speed(&p->stars, star_speed(p, MD_DEVICE_COUNT(d)));
    p->revision++;
    d->render_generation++;
    return MD_OK;
}
md_result md_device_direction(md_device *d) {
    if (!d)
        return MD_FORMAT;
    if (!d->permitted || d->exhausted || d->suspended || !(d->loaded & (1u<<d->selected)))
        return MD_NOT_CONFIGURED;
    md_profile *p = &d->profiles[d->selected];
    if (p->revision == UINT32_MAX || d->render_generation == UINT32_MAX)
        return MD_STALE;
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++)
        p->keys[i].direction = p->keys[i].effect == 2
            ? (p->keys[i].direction == 2 ? 0 : 2)
            : (uint8_t)((p->keys[i].direction + 1u) % 4u);
    render_layout(p,d->geometry,MD_DEVICE_COUNT(d));
    spatial_configure(p, d->geometry, false, false);
    p->revision++;
    d->render_generation++;
    return MD_OK;
}
md_result md_device_effect_status(const md_device *d, md_effect_status *status) {
    if (!d || !status)
        return MD_FORMAT;
    if (MD_DEVICE_COUNT(d) > MD_RGB_POINTS)
        return MD_RANGE;
    *status = (md_effect_status){
        .boot = d->boot, .generation = d->generation, .target = MD_DEVICE_TARGET(d), .profile = d->selected};
    status->configured = d->permitted && !d->exhausted && (d->loaded & (1u<<d->selected));
    if (!status->configured)
        return MD_OK;
    const md_profile *p = &d->profiles[d->selected];
    status->revision = p->revision;
    status->enabled = d->wanted;
    status->lit = md_device_lit(d);
    status->paused = p->paused;
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++)
        if (p->keys[i].options & 1u)
            status->effects |= 1u << p->keys[i].effect;
    return MD_OK;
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
        beta_rgb_reaction_tick(p, delta);
        if (!p->paused) {
            md_radar_tick(&p->radar, &p->spatial, d->geometry, p->keys, delta);
            md_snake_tick(&p->snake, &p->spatial, p->keys, delta);
        }
        if (!p->paused) md_ripple_tick(&p->ripple, p->keys, delta);
        if (!p->paused && d->geometry->map_id) md_stars_tick(&p->stars, d->geometry, delta);
        for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++) {
            // Only these basic animations consume the per-key phase.
            // Other engines and reaction ages retain their existing ticks.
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
bool md_frame_take(const md_device *d, const md_frame *f, md_color out[MD_RGB_POINTS]) {
    bool valid = md_device_lit(d) && f->boot == d->boot && f->generation == d->generation &&
                 f->render_generation == d->render_generation && f->target == MD_DEVICE_TARGET(d) &&
                 f->profile == d->selected && f->count == MD_DEVICE_COUNT(d) &&
                 f->revision == d->profiles[d->selected].revision;
    for (unsigned i = 0; i < MD_RGB_POINTS; i++)
        out[i] = valid ? f->colors[i] : (md_color){0, 0, 0};
    return valid;
}
