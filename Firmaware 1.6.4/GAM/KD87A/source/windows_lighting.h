#ifndef BETA_WINDOWS_LIGHTING_H
#define BETA_WINDOWS_LIGHTING_H

#include <stdbool.h>
#include <stdint.h>

void beta_windows_init(bool enabled);
/* A USB session reset invalidates host frames and receipts, preserving policy. */
void beta_windows_reset(void);
bool beta_windows_enabled(void);
bool beta_windows_active(void);
void beta_windows_policy(bool enabled);
bool beta_windows_policy_dirty(void);
uint32_t beta_windows_policy_revision(void);
void beta_windows_policy_saved(uint32_t revision, bool ok);

/* Includes Report ID. SET accepts only exact data or zero-filled padding. */
unsigned beta_windows_get_report(unsigned id, uint8_t out[64]);
bool beta_windows_set_report(unsigned id, const uint8_t *data, unsigned count);
void beta_windows_get_complete(unsigned id);
void beta_windows_get_cancel(void);

/* The caller uses the existing effect callback. No recurring work is added. */
bool beta_windows_render(bool redraw);
/* Foreground scratch metadata; never copies a frame or publishes output. */
void beta_windows_frame_overlay(uint8_t mask);
bool beta_windows_frame_begin(bool windows, uint8_t mask);
const volatile uint32_t *beta_windows_render_generation(void);
/* Foreground publication cache, shared by both sources. */
void beta_windows_frame_published(uint32_t generation, bool windows);
bool beta_windows_medved_redraw(void);
void beta_windows_state(uint8_t out[16]);

#endif
