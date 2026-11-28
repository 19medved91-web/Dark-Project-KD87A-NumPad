#ifndef MEDVED_NUM_KEY_EVENTS_H
#define MEDVED_NUM_KEY_EVENTS_H
#include <stdint.h>
/* Volatile host opt-in for macro events and calculator input routing. */
void num_key_events_reset(void);
/* Endpoint halt/flush can discard a FIFO-copied packet before host ACK. */
void num_key_events_transport_flushed(void);
void num_key_events_changed(uint32_t bitmap);
void num_key_events_service(uint32_t now);
uint8_t num_key_events_control(const uint8_t report[64]);
uint8_t num_key_events_reply(uint8_t report[64]);
void num_key_events_reply_release(void);
/* Only ordinary USB/fallback output is filtered. Matrix/RGB stay physical. */
uint32_t num_key_events_ordinary_keys(uint32_t bitmap);
void num_key_events_reports_published(void);
#endif
