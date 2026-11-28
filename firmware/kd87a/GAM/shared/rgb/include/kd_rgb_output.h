#ifndef KD_RGB_OUTPUT_H
#define KD_RGB_OUTPUT_H
#include "kd_gpio.h"
#include "kd_rgb_layout.h"
#include "medved_lighting.h"
#include "medved_input.h"
/* Actual immutable board mapping, no MMIO. All nineteen outputs are written,
   including zeroes for unmapped positions. Input is already intensity-scaled. */
extern const uint8_t kd_rgb_bank_keys[6][19];
md_result kd_rgb_bank_duties(const md_color *,size_t count,uint8_t channel,
                            uint8_t bank,uint8_t out[19]);
md_color kd_rgb_effective_color(md_lamp_color);
/* New indication on the finished MEDVED/Windows colour: preserve its peak
   channel (including black), choose opposite hue, give neutral tones an amber
   accent. Does not alter effects, timing, profiles or Windows ownership. */
md_color kd_rgb_indicator_color(md_color);
md_result kd_rgb_bank_duties_marked(const md_color *,size_t,const uint8_t mask[MD_RGB_MASK_BYTES],
                                   uint8_t channel,uint8_t bank,uint8_t out[19]);
md_result kd_rgb_lamp_bank_duties_marked(const md_lamp_color *,size_t,const uint8_t mask[MD_RGB_MASK_BYTES],
                                        uint8_t channel,uint8_t bank,uint8_t out[19]);
/* One foreground owner; all buffers and lease are borrowed and disjoint.
   visible[85] records the last published BASE components, before indication,
   and is borrowed by md_lighting_service. Windows is seeded from this base so
   the one final indication pass is never applied twice. Not a profile store. */
typedef struct kd_rgb_output {
 const struct kd_rgb_output *owner;
 kd_gpio *gpio;
 md_device *device;
 md_lighting *lighting;
 md_lamp_color *visible;
 md_light_lease *lease;
 const md_input *input;
 uint8_t indicators[MD_RGB_MASK_BYTES];
 uint8_t indicator_flags;
 uint64_t frame_epoch;
 uint32_t lamp_serial,frame_at;
 uint32_t generation,render_generation,revision;
 uint8_t frame_source,profile;
 bool active,failed,frame_ready;
} kd_rgb_output;
md_result kd_rgb_output_init(kd_rgb_output *,kd_gpio *,md_device *,md_lighting *,
                            md_lamp_color visible[85],md_light_lease *,const md_input *);
/* Foreground renders a local complete frame and publishes it atomically. The
 * existing lighting lease protects preparation, not IRQ dwell. */
md_result kd_rgb_output_begin(kd_rgb_output *,bool refresh);
/* Called by the sole CT16B3 GPIO owner, with IRQs masked. Reads only the
 * immutable published frame; never renders or calls host/storage. */
md_result kd_rgb_output_show(kd_rgb_output *,uint8_t channel,uint8_t bank);
md_result kd_rgb_output_end(kd_rgb_output *);
#endif
