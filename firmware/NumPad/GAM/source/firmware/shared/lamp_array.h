#ifndef MEDVED_LAMP_ARRAY_H
#define MEDVED_LAMP_ARRAY_H
#include <stdint.h>
#ifndef LAMP_COUNT
#define LAMP_COUNT 21
#endif
#define LAMP_FIRST_ID 1u
#define LAMP_LAST_ID 6u
typedef struct {
    uint8_t allowed, autonomous, requested, revision, latched_revision, active;
    uint8_t received, pending;
    uint8_t staged[LAMP_COUNT][3], committed[LAMP_COUNT][3], frame[LAMP_COUNT][3];
    uint8_t staged_intensity[LAMP_COUNT], committed_intensity[LAMP_COUNT], frame_intensity[LAMP_COUNT];
} LampState;
static inline uint8_t lamp_scale(uint8_t value,uint8_t intensity) {
    unsigned v=(unsigned)value*intensity;
    return (uint8_t)((v+1u+(v>>8))>>8);
}
typedef struct { uint32_t x,y; uint8_t key; } LampPosition;
void lamp_init(volatile LampState *s);
uint16_t lamp_get(volatile LampState *s, const LampPosition *positions,
                  uint8_t id,uint8_t *out,uint16_t capacity);
uint8_t lamp_set(volatile LampState *s,uint8_t id,const uint8_t *p,uint16_t size);
void lamp_latch(volatile LampState *s);
void lamp_gate(volatile LampState *s,uint8_t allowed);
void lamp_status(volatile LampState *s,volatile uint8_t *reply);
#endif
