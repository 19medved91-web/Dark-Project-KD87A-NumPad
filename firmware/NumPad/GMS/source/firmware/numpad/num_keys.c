#include "num_keys.h"
#include "num_peer.h"
#include "num_rgb_store.h"
#include "rgb.h"
#include "num_key_events.h"

/* GMS stock 3858/3956 GPIO and the agreed 21 populated positions.
 * Its generic R5C0=Right table entry is not a 22nd physical switch. */
const NumPin num_matrix_rows[NUM_ROWS] = {
    {2u,15u}, {3u,11u}, {3u,10u}, {3u,9u}, {3u,8u}, {3u,7u}
};
const NumPin num_matrix_columns[NUM_COLUMNS] = {
    {2u,12u}, {2u,11u}, {2u,10u}, {2u,9u}
};
const uint8_t num_keyboard_usage[NUM_KEY_COUNT] = {
    0xf0u,0xf1u,0xf2u,0xf3u, 0x53u,0x54u,0x55u,0x56u,
    0x5fu,0x60u,0x61u,0x57u,0x5cu,0x5du,0x5eu,
    0x59u,0x5au,0x5bu,0x58u,0x62u,0x63u
};

/* Millisecond debounce is independent of main loop speed and RGB scan time. */
#define NUM_DEBOUNCE_MS 5u
static uint32_t stable_keys, candidate_keys, last_scan;
static uint32_t candidate_since[NUM_KEY_COUNT];
/* Diagnostic cache only. The linker appends this4-byte NOLOAD section after
 * the existing effect/store state without moving any previous RAM owner. */
static uint32_t raw_matrix_snapshot
    __attribute__((section(".effect_ram.matrix_snapshot"),used,aligned(4)));
static struct { uint8_t candidate,stable,count,blank; } light_switch
    __attribute__((section(".effect_ram.physical_switch"),used,aligned(4)));

void num_keys_init(uint32_t now) {
    stable_keys = candidate_keys = 0u;
    raw_matrix_snapshot = 0u;
    light_switch.candidate=light_switch.stable=255u;
    light_switch.count=0u;light_switch.blank=1u;
    last_scan = now - 1u;
    for (uint8_t i = 0u; i < NUM_KEY_COUNT; ++i) candidate_since[i] = now;
    for (uint8_t r = 0u; r < NUM_ROWS; ++r)
        num_platform_pin_input_inactive(num_matrix_rows[r]);
    for (uint8_t c = 0u; c < NUM_COLUMNS; ++c)
        num_platform_pin_output_low(num_matrix_columns[c]);
}

static void sample_light_switch(void) {
    uint8_t pins=num_platform_light_switch_inputs();
    /* Stock GMS 1B5E samples these two PullUp inputs. The requested third
     * logical mode enables inversion; physical position order on this GMS
     * board remains untested. P1.13 LOW retains OFF priority. */
    uint8_t position=!(pins&2u)?0u:(!(pins&1u)?1u:2u);
    if(position!=light_switch.candidate) {
        light_switch.candidate=position;light_switch.count=1u;return;
    }
    if(light_switch.count<20u)++light_switch.count;
    if(light_switch.count!=20u||position==light_switch.stable)return;
    light_switch.stable=position;light_switch.blank=(uint8_t)(position==0u);
    num_rgb_hardware_switch(position);
}

_Static_assert(NUM_ROWS == 6u && NUM_COLUMNS == 4u && NUM_KEY_COUNT == 21u,
               "The GMS bit packing requires the 6-by-4 matrix with 21 keys");

/* Place the six bits of one read into every fourth bit of the raw24 report. */
static uint32_t matrix_column(uint32_t rows) {
    rows &= 0x3fu;
    rows = (rows | (rows << 12)) & 0x000f000fu;
    rows = (rows | (rows << 6)) & 0x03030303u;
    return (rows | (rows << 3)) & 0x00111111u;
}

static uint32_t matrix_keys(uint32_t sampled_columns) {
    /* Reverse physical P2.9..12 order within each nibble to recover C0..3. */
    uint32_t order = ((sampled_columns & 0x555555u) << 1) |
                     ((sampled_columns >> 1) & 0x555555u);
    order = ((order & 0x333333u) << 2) | ((order >> 2) & 0x333333u);
    /* R3C3, R5C0 and R5C3 are unpopulated. The other keys are row-major. */
    return (order & 0x007fffu) | ((order & 0x0f0000u) >> 1) |
           ((order & 0x600000u) >> 2);
}

void num_keys_scan(uint32_t now) {
    if (now == last_scan) return;
    last_scan = now;
    /* Stock electrical direction: column HIGH, read-row HIGH. Keep the
     * existing raw24 diagnostic ABI: one nibble per row, bits=P2.9..12. */
    uint32_t sampled_columns = 0u;
    num_rgb_matrix_begin();
    for (uint8_t c = 0u; c < NUM_COLUMNS; ++c) {
        num_platform_matrix_column_high(num_matrix_columns[c]);
        num_platform_matrix_settle();
        uint8_t rows = num_platform_matrix_rows_read();
        sampled_columns |= matrix_column(rows) << (num_matrix_columns[c].bit - 9u);
        num_platform_matrix_column_low(num_matrix_columns[c]);
    }
    num_rgb_matrix_end();
    /* Preserve every already sampled cell, including the three key-map holes.
     * Nibble bit0..3 is physical P2.9..12, not logical column index0..3. */
    raw_matrix_snapshot = sampled_columns;
    sample_light_switch();
    uint32_t raw = matrix_keys(sampled_columns);
    /* The scan/arbitration cadence stays unchanged. With neither a new edge
     * nor a pending debounce transition, all21 loop iterations were no-ops. */
    if (raw == candidate_keys && raw == stable_keys) return;
    uint32_t previous = stable_keys;
    for (uint8_t i = 0u; i < NUM_KEY_COUNT; ++i) {
        uint32_t mask = 1u << i;
        if ((raw ^ candidate_keys) & mask) {
            candidate_keys ^= mask;
            candidate_since[i] = now;
        } else if (((raw ^ stable_keys) & mask) &&
                   now - candidate_since[i] >= NUM_DEBOUNCE_MS) {
            stable_keys ^= mask;
        }
    }
    if (previous != stable_keys) num_peer_keys(stable_keys);
}

uint32_t num_keys_bitmap(void) { return stable_keys; }

uint32_t num_keys_matrix_raw24(void) { return raw_matrix_snapshot; }
uint32_t num_keys_scan_tick(void) { return last_scan; }
uint8_t num_keys_hardware_light_blank(void) { return light_switch.blank; }

void num_keys_reports(uint8_t keyboard[9], uint8_t consumer[2]) {
    for (uint8_t i = 0u; i < 9u; ++i) keyboard[i] = 0u;
    keyboard[0] = 1u;
    consumer[0] = 2u;
    consumer[1] = 0u;
    uint8_t count = 0u,rollover=0u;
    uint32_t ordinary_keys = num_key_events_ordinary_keys(stable_keys);
    for (uint8_t i = 0u; i < NUM_KEY_COUNT; ++i) {
        if (!(ordinary_keys & (1u << i)))continue;
        uint8_t target=num_rgb_store_key_target(i);
        if(target>=0xf0u&&target<=0xf3u)consumer[1]|=(uint8_t)(1u<<(target-0xf0u));
        else if(target>=0xe0u&&target<=0xe7u)keyboard[1]|=(uint8_t)(1u<<(target-0xe0u));
        else if(target>=4u&&target<=0x65u&&!rollover) {
            uint8_t duplicate=0u;
            for(uint8_t k=0u;k<count;++k)if(keyboard[3u+k]==target)duplicate=1u;
            if(!duplicate) {
                if(count<6u)keyboard[3u+count++]=target;
                else rollover=1u;
            }
        }
    }
    if(rollover)
        for (uint8_t i = 3u; i < 9u; ++i) keyboard[i] = 1u; /* ErrorRollOver */
}

uint8_t num_keys_active(void) {
    /* Include a new press still waiting for debounce, not only held keys. */
    return (uint8_t)((stable_keys | candidate_keys) != 0u);
}

/* Preserve physical key state for RGB effects and the peer ABI. Only the
 * local pre-host NumLock indicator fallback uses the cached assigned mask. */
uint8_t num_keys_numlock_down(void) {
    return (uint8_t)((num_key_events_ordinary_keys(stable_keys) & num_rgb_store_numlock_mask())!=0u);
}
