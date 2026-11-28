#ifndef BETA_PROFILE_PLAYBACK_H
#define BETA_PROFILE_PLAYBACK_H

#include <stdbool.h>
#include <stdint.h>

typedef struct {
    uint8_t x, y, width, height;
} BetaProfileRect;

typedef enum {
    BETA_PROFILE_MORE,
    BETA_PROFILE_WAIT,
    BETA_PROFILE_FINISHED,
    BETA_PROFILE_ERROR,
} BetaProfileResult;

void beta_profile_init(void);
/* Queue the latest prepared RGB565LE event. Format 6 owns profiles 0..2;
   format 7 also owns OSD events 5..14; formats 8/9 use lossless shared blocks; format10 includes USB events3/4.
   Older USB events3/4 retain their RLE owner.
   The existing LCD worker applies it at a completed-frame boundary. No NOR or
   LCD access occurs in this call. For avatar OSD, black is the clean LE footer
   and scene is the default LE footer, followed by the NUM footer. For Clock,
   black and scene are the complete black panel and prepared LE base scene. */
void beta_profile_request(unsigned index, uint32_t table, uint32_t black,
                          uint32_t scene, bool clock, unsigned format);
/* Finish the active transfer, then restore the prepared clean scene/footer. */
void beta_profile_stop(void);
void beta_profile_cancel(void);
bool beta_profile_pending(void);
BetaProfileResult beta_profile_step(void);
#endif
