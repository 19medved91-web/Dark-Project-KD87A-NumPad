#ifndef KD_BOARD_H
#define KD_BOARD_H
#include "kd_matrix_data.h"
#include "kd_rgb_layout.h"
/* Read-only data from the authorised KD maps. Logical effects coordinates use
   100 micrometres/unit. Axes are layout groups, never matrix scan indices. */
extern const md_rgb_geometry kd_board_geometry;
extern const uint8_t kd_board_input_rgb[MD_KEYS];
/* Cold, zero-initialized and disjoint owners only. boot is the durable journal
   result, never a fabricated constant or host clock. No HID/GPIO/NVM access.
   Follow with USB binding/IO initialization, then Fn and RGB store restore. */
md_result kd_board_prepare(md_device *,md_input *,md_matrix *,uint64_t boot,uint32_t now,uint8_t debounce_ms);
#endif
