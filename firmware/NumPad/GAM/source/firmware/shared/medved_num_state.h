#ifndef MEDVED_NUM_STATE_H
#define MEDVED_NUM_STATE_H
#include <stdint.h>

/* A peer snapshot ABI. This does not specify an electrical transport. */
#define MEDVED_NUM_MAGIC       0x34364E4Du /* MN64 */
#define MEDVED_NUM_COMMIT      0x4B4F4E4Du /* MNOK */
#define MEDVED_NUM_ABI_MAJOR   1u
#define MEDVED_NUM_ABI_MINOR   0u
#define MEDVED_NUM_STATE_SIZE  64u
#define MEDVED_NUM_ROLE_KD     1u
#define MEDVED_NUM_ROLE_NUM    2u
#define MEDVED_NUM_STATE_00    0u
#define MEDVED_NUM_STATE_11    3u
#define MEDVED_NUM_KEY_MASK    0x001FFFFFu
#define MEDVED_NUM_F_VALID     0x01u
#define MEDVED_NUM_F_KEYS      0x02u
#define MEDVED_NUM_F_LIGHT     0x04u
#define MEDVED_NUM_F_NUMLOCK_VALID 0x08u
#define MEDVED_NUM_F_NUMLOCK_ON    0x10u
#define MEDVED_NUM_CTL_HELLO   0x01u

#pragma pack(push, 1)
typedef struct {
    uint8_t profile_id, effect, brightness, speed;
    uint8_t direction, mode_flags, owner, valid;
    uint8_t primary_r, primary_g, primary_b;
    uint8_t secondary_r, secondary_g, secondary_b;
    uint16_t zone_mask;
} MedvedNumLighting;
#pragma pack(pop)

/* Natural 32-bit alignment is part of the snapshot API, while the byte
   offsets remain identical on the wire. Transports copy bytes into this type. */
typedef struct {
    uint32_t magic;                       /* 00 */
    uint8_t abi_major, abi_minor;         /* 04 */
    uint8_t struct_size, role;            /* 06 */
    uint8_t flags, device_state;          /* 08 */
    uint8_t link_state, control;          /* 0A */
    uint32_t session;                     /* 0C: boot/session generation */
    uint32_t peer_session;                /* 10: echoed peer generation */
    uint32_t keys_bitmap;                 /* 14: bits 0..20 */
    uint16_t key_seq, key_ack;            /* 18 */
    uint16_t lighting_seq, lighting_ack;  /* 1C */
    uint16_t tx_seq, rx_ack;              /* 20 */
    uint16_t keepalive_ticks;             /* 24 */
    uint16_t reconnect_count;             /* 26 */
    MedvedNumLighting lighting;           /* 28 */
    uint32_t capabilities;                /* 38 */
    uint32_t commit_marker;               /* 3C: published last */
} MedvedNumState;

typedef char medved_num_lighting_size[(sizeof(MedvedNumLighting)==16u)?1:-1];
typedef char medved_num_state_size[(sizeof(MedvedNumState)==64u)?1:-1];
typedef char medved_num_light_offset[(__builtin_offsetof(MedvedNumState,lighting)==40u)?1:-1];
typedef char medved_num_commit_offset[(__builtin_offsetof(MedvedNumState,commit_marker)==60u)?1:-1];

/* Half-range comparison: duplicates and older snapshots cannot roll state back. */
static inline uint8_t medved_num_seq_newer(uint16_t next, uint16_t previous) {
    return (uint8_t)((int16_t)(next - previous) > 0);
}

static inline uint8_t medved_num_state_valid(const MedvedNumState *p, uint8_t role) {
    return (uint8_t)(p && p->magic == MEDVED_NUM_MAGIC &&
        p->abi_major == MEDVED_NUM_ABI_MAJOR && p->abi_minor == MEDVED_NUM_ABI_MINOR &&
        p->struct_size == MEDVED_NUM_STATE_SIZE && p->role == role &&
        (p->flags & MEDVED_NUM_F_VALID) && p->session != 0u &&
        p->commit_marker == MEDVED_NUM_COMMIT &&
        (p->device_state == MEDVED_NUM_STATE_00 || p->device_state == MEDVED_NUM_STATE_11) &&
        (p->link_state == MEDVED_NUM_STATE_00 || p->link_state == MEDVED_NUM_STATE_11) &&
        !(p->keys_bitmap & ~MEDVED_NUM_KEY_MASK));
}
#endif
