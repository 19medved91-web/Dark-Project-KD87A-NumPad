#include "medved.h"
/* Shared by protocol and storage; keep one body under LTO. */
#if defined(__GNUC__)
__attribute__((noinline))
#endif
bool md_bytes_equal(const uint8_t *a,const uint8_t *b,size_t count) {
    for(size_t i=0;i<count;i++) if(a[i]!=b[i]) return false;
    return true;
}
uint16_t md_get16(const uint8_t *p) {
    return (uint16_t)((uint16_t)p[0] | ((uint16_t)p[1] << 8));
}
uint32_t md_get32(const uint8_t *p) {
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}
uint64_t md_get64(const uint8_t *p) {
    return md_get32(p) | ((uint64_t)md_get32(p + 4) << 32);
}
void md_put16(uint8_t *p, uint16_t n) {
    p[0] = (uint8_t)n;
    p[1] = (uint8_t)(n >> 8);
}
void md_put32(uint8_t *p, uint32_t n) {
    for (unsigned i = 0; i < 4; i++)
        p[i] = (uint8_t)(n >> (i * 8));
}
void md_put64(uint8_t *p, uint64_t n) {
    md_put32(p, (uint32_t)n);
    md_put32(p + 4, (uint32_t)(n >> 32));
}
uint32_t md_crc32_extend(uint32_t state, const uint8_t *bytes, size_t count) {
    for (size_t i = 0; i < count; i++) {
        state ^= bytes[i];
        for (unsigned bit = 0; bit < 8; bit++)
            state = (state >> 1) ^ ((0u - (state & 1u)) & 0xedb88320u);
    }
    return state;
}
uint32_t md_crc32(const uint8_t *bytes, size_t count) {
    return ~md_crc32_extend(UINT32_MAX, bytes, count);
}
md_result md_config_check(const md_key_config *k) {
    if (k->effect >= 9)
        return MD_RANGE;
    if (!((MD_EFFECTS_IMPLEMENTED | MD_EFFECTS_WITH_GEOMETRY | MD_EFFECTS_WITH_AXES) &
          (1u << k->effect)))
        return MD_UNSUPPORTED;
    if (k->effect == 2 && k->direction != 0 && k->direction != 2)
        return MD_RANGE;
    if (k->brightness > MD_RGB_BRIGHTNESS_MAX || k->speed < 1 || k->speed > 6 ||
        k->direction > 3 || k->options > 95 || k->overlay_brightness > MD_RGB_BRIGHTNESS_MAX)
        return MD_RANGE;
    return MD_OK;
}
void md_config_pack(const md_key_config *k, uint8_t b[MD_CONFIG_BYTES]) {
    b[0] = k->effect;
    b[1] = k->brightness;
    b[2] = k->speed;
    b[3] = k->direction;
    b[4] = k->options;
    b[5] = k->overlay_brightness;
    for (unsigned i = 0; i < 3; i++) {
        b[6 + 3 * i] = k->palette[i].r;
        b[7 + 3 * i] = k->palette[i].g;
        b[8 + 3 * i] = k->palette[i].b;
    }
    b[15] = k->reaction.r;
    b[16] = k->reaction.g;
    b[17] = k->reaction.b;
    b[18] = k->overlay.r;
    b[19] = k->overlay.g;
    b[20] = k->overlay.b;
    b[21] = 0;
    b[22] = 0;
    b[23] = 0;
}
void md_config_decode(const uint8_t b[MD_CONFIG_BYTES],md_key_config *k) {
    md_key_config candidate = {.effect = b[0],
                               .brightness = b[1],
                               .speed = b[2],
                               .direction = b[3],
                               .options = b[4],
                               .overlay_brightness = b[5]};
    for (unsigned i = 0; i < 3; i++)
        candidate.palette[i] = (md_color){b[6 + 3 * i], b[7 + 3 * i], b[8 + 3 * i]};
    candidate.reaction = (md_color){b[15], b[16], b[17]};
    candidate.overlay = (md_color){b[18], b[19], b[20]};
    *k=candidate;
}
md_result md_config_validate_bytes(const uint8_t b[MD_CONFIG_BYTES]) {
    if(b[21]||b[22]||b[23])return MD_FORMAT;
    const md_key_config controls={.effect=b[0],.brightness=b[1],.speed=b[2],
        .direction=b[3],.options=b[4],.overlay_brightness=b[5]};
    return md_config_check(&controls);
}
md_result md_config_unpack(const uint8_t b[MD_CONFIG_BYTES],md_key_config *k) {
    md_result result=md_config_validate_bytes(b);
    if(result==MD_OK)md_config_decode(b,k);
    return result;
}
md_result md_object_check(const uint8_t *b, size_t n, uint8_t count) {
    if (!b || !count || count > MD_RGB_POINTS || n != 8u + (size_t)count * MD_CONFIG_BYTES)
        return MD_FORMAT;
    if (b[0] != MD_RGB_SCHEMA || b[1] != count)
        return MD_FORMAT;
    if (b[2] < 1 || b[2] > 6 || b[3] > MD_RGB_BRIGHTNESS_MAX)
        return MD_RANGE;
    unsigned overlay_mode = UINT32_MAX;
    for (unsigned i = 0; i < count; i++) {
        const uint8_t *key = b + 8 + i * MD_CONFIG_BYTES;
        md_result result = md_config_validate_bytes(key);
        if (result != MD_OK)
            return result;
        // One interactive shape per profile. Disabled key/layer cells retain
        // their draft settings without constraining the active layer.
        if ((key[4] & 9u) == 9u) {
            const unsigned mode = key[4] & 96u;
            if (overlay_mode != UINT32_MAX && overlay_mode != mode) return MD_RANGE;
            overlay_mode = mode;
        }
    }
    return MD_OK;
}
size_t md_profile_export(const md_device *d, uint8_t profile, uint8_t *out, size_t capacity) {
    size_t size = 8u + (size_t)MD_DEVICE_COUNT(d) * MD_CONFIG_BYTES;
    if (profile>=MD_PROFILES || !(d->loaded & (1u << profile)) || !out || capacity < size)
        return 0;
    const md_profile *p = &d->profiles[profile];
    out[0] = MD_RGB_SCHEMA;
    out[1] = MD_DEVICE_COUNT(d);
    out[2] = p->speed;
    out[3] = p->brightness;
    md_put32(out + 4, p->seed);
    for (unsigned i = 0; i < MD_DEVICE_COUNT(d); i++)
        md_config_pack(&p->keys[i], out + 8 + i * MD_CONFIG_BYTES);
    return size;
}
