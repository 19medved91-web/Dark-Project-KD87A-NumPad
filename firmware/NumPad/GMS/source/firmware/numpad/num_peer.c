#include "num_peer.h"
#include "num_key_events.h"

/* Preserve the separate 64-byte ABI reservation and event-published local
 * state. No cached state is evidence of a physical peer connection. */
MedvedNumState medved_num_state;
_Static_assert(sizeof medved_num_state == 64u, "NUM peer state must be 64 bytes");

static void clear_bytes(void *destination, uint32_t size) {
    uint8_t *d = destination;
    while (size--) *d++ = 0u;
}

uint8_t num_peer_init(uint32_t session, uint32_t now) {
    (void)now;
    clear_bytes(&medved_num_state, sizeof medved_num_state);
    if (session == 0u) return 0u;
    medved_num_state.magic = MEDVED_NUM_MAGIC;
    medved_num_state.abi_major = MEDVED_NUM_ABI_MAJOR;
    medved_num_state.abi_minor = MEDVED_NUM_ABI_MINOR;
    medved_num_state.struct_size = MEDVED_NUM_STATE_SIZE;
    medved_num_state.role = MEDVED_NUM_ROLE_NUM;
    medved_num_state.flags = MEDVED_NUM_F_VALID | MEDVED_NUM_F_KEYS;
    medved_num_state.control = MEDVED_NUM_CTL_HELLO;
    medved_num_state.session = session;
    medved_num_state.commit_marker = MEDVED_NUM_COMMIT;
    return 1u;
}

void num_peer_keys(uint32_t keys) {
    keys &= MEDVED_NUM_KEY_MASK;
    if (keys != medved_num_state.keys_bitmap) {
        medved_num_state.keys_bitmap = keys;
        ++medved_num_state.key_seq;
        num_key_events_changed(keys);
    }
}

void num_peer_numlock(uint8_t on, uint8_t valid) {
    const uint8_t mask = MEDVED_NUM_F_NUMLOCK_VALID | MEDVED_NUM_F_NUMLOCK_ON;
    uint8_t next = valid ? MEDVED_NUM_F_NUMLOCK_VALID : 0u;
    if (valid && on) next |= MEDVED_NUM_F_NUMLOCK_ON;
    if ((medved_num_state.flags & mask) != next) {
        medved_num_state.flags = (uint8_t)((medved_num_state.flags & (uint8_t)~mask) | next);
        ++medved_num_state.key_seq; /* The local sequence includes LED changes. */
    }
}

