#ifndef BETA_ANIMATION_PLAYBACK_H
#define BETA_ANIMATION_PLAYBACK_H
#include <stdbool.h>
#include <stdint.h>
typedef enum {
    BETA_ANIMATION_WAIT,
    BETA_ANIMATION_MORE,
    BETA_ANIMATION_DRAWN,
    BETA_ANIMATION_ERROR,
} BetaAnimationResult;
/* A28-byte GIF/media/profile cursor in the mutually exclusive profile-player64-byte
   slot. All images are prepared format10 dictionary references. No pixel
   buffer or profile-player context is used while a movie is selected. */
bool beta_animation_busy(void);
bool beta_animation_holding(void);
bool beta_animation_due(void);
/* Events0..2 and5..14 publish only the latest prepared event/time. The caller
   checks the optional package feature. ISR-safe; no I/O. */
void beta_animation_media_event(unsigned index);
/* One-shot posting from the existing native periodic slot; no NOR/LCD work. */
bool beta_animation_wake_due(void);
void beta_animation_wake_queued(void);
BetaAnimationResult beta_animation_step(const uint8_t header[32], bool restore);
/* Fn text preempts media: close the active frame, restore the saved GIF if a
   card is visible, then return DRAWN. It does not clear the movie context. */
BetaAnimationResult beta_animation_prepare_overlay(const uint8_t header[32], bool *restored);
/* Only drain the active frame before another owner or CPU text can proceed. */
BetaAnimationResult beta_animation_finish(void);
#endif
