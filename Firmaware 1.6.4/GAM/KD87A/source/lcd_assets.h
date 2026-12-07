#ifndef BETA_LCD_ASSETS_H
#define BETA_LCD_ASSETS_H

#include "nor_bus.h"

enum {
    BETA_LCD_ASSET_SLOT_A = 0xFEA000,
    BETA_LCD_ASSET_SLOT_B = 0xFEB000,
    BETA_LCD_ASSET_SLOT_BYTES = 4096,
    BETA_LCD_ASSET_HEADER_BYTES = 32,
    BETA_LCD_ASSET_SEAL_OFFSET = 4088,
    BETA_LCD_ASSET_CAPACITY = 4056,
};

#define BETA_LCD_ASSET_COMMIT_MAGIC UINT32_C(0x31414C4D)
#define BETA_LCD_ASSET_OWNER_MAGIC UINT32_C(0x31534C4D)

/* Cold verification is read-only and stops at the first unavailable transfer.
   Call after the external NOR initialization, in foreground context only. */
void beta_lcd_assets_init(void);
bool beta_lcd_assets_ready(void);
/* Retry a cold scan once after an in-flight NOR operation has drained. */
bool beta_lcd_assets_recover_startup(void);
/* Offset is absolute within the MLR1 blob, including its 32-byte header. */
BetaNorResult beta_lcd_assets_read(uint32_t offset, uint8_t *out, unsigned count);
unsigned beta_lcd_assets_request(uint32_t tx, const uint8_t *body, unsigned size,
                                 uint8_t *out, unsigned *length);
bool beta_lcd_assets_pending(void);
/* One bounded NOR task/read operation per scheduled foreground visit. */
void beta_lcd_assets_step(void);
/* Drain an already started NOR packet; never begin another packet after this. */
void beta_lcd_assets_end_session(void);

/* Supplied by the existing transport and LCD worker respectively. */
void beta_lcd_assets_complete(unsigned status);
void beta_lcd_assets_changed(void);

#endif
