#ifndef MEDVED_SMOOTH_CONTRAST_H
#define MEDVED_SMOOTH_CONTRAST_H
#include <stdint.h>

/* Continuous transform of the CURRENT animation frame, with no dominant
 * channel selection or additional state/timer. R->G, G->B, B->R; neutral
 * colours are inverted smoothly (black->white, white->black).
 * For any component x between low and high, 255-high-low+x is in [0,255].
 * Native global brightness/OFF is applied after this render-only overlay. */
static inline uint8_t medved_contrast_component(const uint8_t c[3],unsigned ch) {
    uint8_t high=c[0],low=c[0];
    if (c[1]>high) high=c[1]; if (c[2]>high) high=c[2];
    if (c[1]<low) low=c[1]; if (c[2]<low) low=c[2];
    uint8_t rotated=ch==0u?c[2]:(ch==1u?c[0]:c[1]);
    return (uint8_t)(255-(int)high-(int)low+(int)rotated);
}
#endif
