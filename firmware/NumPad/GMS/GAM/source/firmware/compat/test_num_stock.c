#include <assert.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include "num_stock.h"

static uint8_t visible[21][3];
static unsigned writes, owner_calls;
void num_rgb_set_physical(uint8_t key, uint8_t r, uint8_t g, uint8_t b) {
    assert(key < 21);
    visible[key][0] = r; visible[key][1] = g; visible[key][2] = b;
    ++writes;
}
void num_rgb_set_owner_mode(void) { ++owner_calls; }
void num_rgb_set_global(uint8_t r, uint8_t g, uint8_t b) {
    num_rgb_set_owner_mode();
    for (uint8_t key = 0; key < 21; ++key) num_rgb_set_physical(key,r,g,b);
}
static void command(uint8_t cmd, uint8_t count, uint8_t expected_ack) {
    uint8_t p[64] = {4}, a[64];
    p[1] = cmd; p[8] = count;
    assert(num_stock_report_out(p));
    num_stock_report_in(a);
    assert(a[0] == 4 && a[1] == cmd && a[3] == expected_ack);
}
static void build_frame(uint8_t frame[9][64], uint8_t off) {
    unsigned i;
    memset(frame, 0, 576);
    if (!off) for (i = 0; i < 21; ++i) {
        unsigned index = num_stock_light_index[i];
        uint8_t *cell = frame[index >> 4] + ((index & 15) << 2);
        cell[0] = (uint8_t)index;
        cell[1] = (uint8_t)(i + 1);
        cell[2] = (uint8_t)(i + 50);
        cell[3] = (uint8_t)(i + 100);
    }
    frame[8][62] = 0xaa; frame[8][63] = 0x55;
}
static void send_frame(uint8_t frame[9][64]) {
    unsigned i;
    command(0x18, 0, 1); command(0x23, 9, 1);
    for (i = 0; i < 9; ++i) assert(num_stock_report_out(frame[i]));
}
int main(void) {
    uint8_t frame[9][64], mode[64] = {0x80}, got[64], before[21][3];
    unsigned i, old_writes;
    static const uint8_t expected_indices[21] = {
        119,117,118,121,32,33,34,122,50,51,52,123,68,69,70,86,87,88,106,104,105
    };
    assert(memcmp(expected_indices, num_stock_light_index, 21) == 0);
    num_stock_init();
    assert(!num_stock_get_profile(got));
    mode[14] = 0xaa; mode[15] = 0x55;
    command(0x18, 0, 1); command(0x13, 1, 1);
    assert(num_stock_report_out(mode));
    assert(owner_calls == 0); /* No visible change before apply. */
    command(0x02, 0, 1); command(0xf0, 0, 1);
    assert(owner_calls == 1 && num_stock_get_profile(got));
    assert(memcmp(mode, got, 64) == 0);

    build_frame(frame, 0);
    send_frame(frame);
    assert(writes == 0);
    command(0x02, 0, 1); command(0xf0, 0, 1);
    assert(writes == 21 && owner_calls == 2);
    for (i = 0; i < 21; ++i) {
        assert(visible[i][0] == i + 1 && visible[i][1] == i + 50);
        assert(visible[i][2] == i + 100);
    }
    memcpy(before, visible, sizeof(before));
    old_writes = writes;

    /* A raw block beginning 04 18 is still data, never a reset command. */
    frame[0][0] = 4; frame[0][1] = 0x18;
    send_frame(frame); command(0x02, 0, 1);
    assert(writes == old_writes + 21 && !memcmp(before, visible, sizeof(before)));
    old_writes = writes;

    /* Valid sentinel bytes overlap record143; corruption rejects whole frame. */
    frame[8][63] = 0;
    send_frame(frame); command(0x02, 0, 0);
    assert(writes == old_writes && !memcmp(before, visible, sizeof(before)));
    frame[8][63] = 0x55;
    /* A nonzero wrong index in a physical cell must not redirect the color. */
    frame[5][24] = 87; /* physical1 needs86, not87. */
    send_frame(frame); command(0x02, 0, 0);
    assert(writes == old_writes && !memcmp(before, visible, sizeof(before)));

    /* Incomplete group cannot commit; USB-reset initialization discards it. */
    build_frame(frame, 0);
    command(0x18, 0, 1); command(0x23, 9, 1);
    for (i = 0; i < 8; ++i) assert(num_stock_report_out(frame[i]));
    assert(writes == old_writes);
    num_stock_init();
    command(0x02, 0, 1);
    assert(writes == old_writes);

    /* Header counts are exact, not arbitrary buffer lengths. */
    command(0x13, 0, 0); command(0x02, 0, 0);
    command(0x23, 3, 0); command(0x02, 0, 0);
    mode[15] = 0;
    command(0x18, 0, 1); command(0x13, 1, 1);
    assert(num_stock_report_out(mode)); command(0x02, 0, 0);
    assert(!num_stock_get_profile(got));

    /* Zero-filled absent entries encode OFF and clear all prior physical LEDs. */
    build_frame(frame, 1); send_frame(frame); command(0x02, 0, 1);
    for (i = 0; i < 21; ++i)
        assert(!(visible[i][0] | visible[i][1] | visible[i][2]));
    assert(writes == old_writes + 21);
    /* The existing0.28 light-app globalRGB packet shares the same backend. */
    memset(mode, 0, sizeof mode);
    mode[0] = 1; mode[1] = 0x12; mode[2] = 0x34; mode[3] = 0x56;
    assert(num_stock_report_out(mode));
    for (i = 0; i < 21; ++i)
        assert(visible[i][0] == 0x12 && visible[i][1] == 0x34 && visible[i][2] == 0x56);
    puts("stock protocol: all 21 cells, RGB order, atomic apply, OFF, framing, counts, ACK passed");
    return 0;
}
