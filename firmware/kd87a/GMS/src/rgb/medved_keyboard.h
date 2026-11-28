#ifndef MEDVED_KEYBOARD_H
#define MEDVED_KEYBOARD_H
#include "medved.h"
#define MD_KEYBOARD_CAPACITY 64u
typedef struct {
    uint32_t epoch, ticket;
    uint8_t modifiers;
    uint8_t bits[15];
} md_keyboard_report;
typedef struct {
    uint8_t reports[MD_KEYBOARD_CAPACITY][16], last[16], head, count;
    uint32_t epoch, ticket;
    md_keyboard_report pending;
    bool waiting, force_zero, exhausted;
} md_keyboard;
void md_keyboard_init(md_keyboard *keyboard);
void md_keyboard_reset(md_keyboard *keyboard);
/* Reserve one changed report before mutating an input route. Serialized owner only. */
md_result md_keyboard_reserve(const md_keyboard *keyboard);
/* Input routes reserve first. KD physical usages fit120 bits plus modifiers;
   the native macro owner separately retains its complete256-bit key state. */
md_result md_keyboard_push(md_keyboard *keyboard,const uint8_t down[32]);
bool md_keyboard_next(md_keyboard *keyboard, md_keyboard_report *report);
bool md_keyboard_current(const md_keyboard *keyboard, const md_keyboard_report *report);
md_result md_keyboard_ack(md_keyboard *keyboard, const md_keyboard_report *report);
#endif
