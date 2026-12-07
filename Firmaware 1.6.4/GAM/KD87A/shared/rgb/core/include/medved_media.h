#ifndef MEDVED_MEDIA_H
#define MEDVED_MEDIA_H
#include "medved.h"
#define MD_MEDIA_CAPACITY 64u
typedef enum { MD_MEDIA_MUTE, MD_MEDIA_DOWN, MD_MEDIA_UP, MD_MEDIA_STOP } md_media_key;
typedef struct {
    uint8_t key, operation;
} md_media_event;
typedef struct {
    uint32_t epoch, ticket;
    uint8_t mask;
} md_media_report;
typedef struct {
    md_media_event events[MD_MEDIA_CAPACITY];
    uint8_t references[4], queued_references[4], head, count, pulse_phase;
    uint32_t epoch, ticket;
    md_media_report pending;
    bool waiting, force_zero, pending_pulse, exhausted;
} md_media;
void md_media_init(md_media *media);
void md_media_reset(md_media *media);
md_result md_media_hold(md_media *media, md_media_key key, bool down);
md_result md_media_wheel(md_media *media, int8_t direction);
bool md_media_next(md_media *media, md_media_report *report);
md_result md_media_ack(md_media *media, const md_media_report *report);
bool md_media_current(const md_media *media, const md_media_report *report);
uint16_t md_media_usage(md_media_key key);
/* Read the current published/held value without consuming a queued edge or ACK. */
uint8_t md_media_snapshot(const md_media *media);
#endif
