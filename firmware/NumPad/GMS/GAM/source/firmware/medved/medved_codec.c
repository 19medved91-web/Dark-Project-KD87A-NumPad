#include "medved.h"
uint32_t md_get32(const uint8_t *p) {
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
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
