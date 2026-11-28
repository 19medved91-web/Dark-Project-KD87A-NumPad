#ifndef BETA_NOR_BUS_H
#define BETA_NOR_BUS_H

#include <stdbool.h>
#include <stdint.h>
#include "sram_layout.h"

#define BETA_NOR_STATE_ADDRESS 0x20007D30u
#define BETA_GAME_TRACE_ADDRESS GMS_GAME_TRACE_ADDRESS

enum {
    BETA_NOR_CHIP_BYTES = 0x1000000,
    BETA_NOR_SECTOR_BYTES = 4096,
    BETA_NOR_PAGE_BYTES = 256,
    BETA_NOR_BLOCK_BYTES = 65536,

    // Translate all GAM MEDVED partitions together. Keep 64 KiB block alignment
    // and place the full system partition below the previous GMS system area.
    BETA_NOR_GMS_SHIFT = 0x30000,
    BETA_NOR_THEME_EXPANSION_START = 0x300000 - BETA_NOR_GMS_SHIFT,
    BETA_NOR_THEME_EXPANSION_END = 0x900000 - BETA_NOR_GMS_SHIFT,
    BETA_NOR_MACRO_START = BETA_NOR_THEME_EXPANSION_END,
    BETA_NOR_MACRO_END = 0x980000 - BETA_NOR_GMS_SHIFT,
    BETA_NOR_GAME_START = BETA_NOR_MACRO_END,
    BETA_NOR_GAME_END = BETA_NOR_GAME_START + BETA_NOR_SECTOR_BYTES,
    BETA_NOR_GAME_SAVE_END = BETA_NOR_GAME_END + BETA_NOR_SECTOR_BYTES,
    BETA_NOR_GAME_ASSETS_END = BETA_NOR_GAME_SAVE_END + 512 * BETA_NOR_SECTOR_BYTES,
    BETA_NOR_GAME_ASSET_TRAILER_BYTES = 8,

    BETA_NOR_START = 0xFC9000 - BETA_NOR_GMS_SHIFT,
    BETA_NOR_END = 0xFF5000 - BETA_NOR_GMS_SHIFT,
    BETA_THEME_OWNER_SECTOR = BETA_NOR_START,
    BETA_THEME_SLOT_START = BETA_THEME_OWNER_SECTOR + BETA_NOR_SECTOR_BYTES,
    BETA_THEME_SLOT_END = BETA_THEME_SLOT_START + 0x20000,
    BETA_LCD_ASSET_SLOT_A = BETA_THEME_SLOT_END,
    BETA_LCD_ASSET_SLOT_B = BETA_LCD_ASSET_SLOT_A + BETA_NOR_SECTOR_BYTES,
    BETA_NOTICE_SECTOR = BETA_LCD_ASSET_SLOT_B + BETA_NOR_SECTOR_BYTES,
    BETA_SETTINGS_FIRST = BETA_NOTICE_SECTOR + BETA_NOR_SECTOR_BYTES,
    BETA_SETTINGS_JOURNAL_FIRST = BETA_SETTINGS_FIRST + 6 * BETA_NOR_SECTOR_BYTES,
    BETA_SETTINGS_JOURNAL_SECOND = BETA_SETTINGS_JOURNAL_FIRST + BETA_NOR_SECTOR_BYTES,
    BETA_SETTINGS_END = BETA_SETTINGS_JOURNAL_SECOND + BETA_NOR_SECTOR_BYTES,

    BETA_NOR_TRANSFER_BYTES = 32,
    BETA_NOR_THEME_BURST_BYTES = 128,
    BETA_NOR_THEME_INSTALL_BURST_BYTES = 512,
    BETA_NOR_THEME_VERIFY_BYTES = BETA_NOR_SECTOR_BYTES,
    BETA_NOR_CLEAR_VERIFY_BYTES = BETA_NOR_SECTOR_BYTES,
    BETA_NOR_LEGACY_HEADER_ADDRESS = 0xBB1000,
    BETA_NOR_LEGACY_HEADER_BYTES = 32,
    BETA_NOR_WIP = 1,
    BETA_NOR_WEL = 2,
};

typedef enum {
    BETA_NOR_OK,
    BETA_NOR_BUSY,
    BETA_NOR_IO,
    BETA_NOR_RANGE,
    BETA_NOR_UNSUPPORTED,
} BetaNorResult;

/* Initialize software ownership before USB. This performs no SPI access. */
void beta_nor_bus_init(void);
bool beta_nor_claim(void);
bool beta_nor_owned(void);
bool beta_nor_game_read_claim(void);
/* A command that might have reached the chip keeps its lease until SR1
   confirms that both WIP and WEL are clear. */
void beta_nor_release(void);

/* At most one bounded SPI transaction per call, foreground only. BUSY means no
   transaction was started. Read SR1 before probing a possibly busy chip.
   Probe and check SR2 before writing. After WREN, read SR1 to confirm WEL. */
BetaNorResult beta_nor_status(uint8_t *status);
BetaNorResult beta_nor_status_register(unsigned index, uint8_t *status);
BetaNorResult beta_nor_probe(void);
/* Last successful probe, packed in SPI byte order starting with the low byte. */
uint32_t beta_nor_cached_jedec(void);
BetaNorResult beta_nor_write_enable(void);
BetaNorResult beta_nor_write_disable(void);
BetaNorResult beta_nor_read(uint32_t address, uint8_t *out, unsigned count);
/* Read game data with FIFO within the payload of a single sector. */
BetaNorResult beta_nor_read_game_assets(uint32_t address, uint8_t *out, unsigned count);
BetaNorResult beta_nor_read_theme_burst(uint32_t address, uint8_t *out, unsigned count);
BetaNorResult beta_nor_verify_theme_page(uint32_t address, const uint8_t *expected, unsigned count);
/* Compare a bounded erased range directly; no sector-sized SRAM buffer. */
BetaNorResult beta_nor_check_theme_erased(uint32_t address, unsigned count, bool *erased);
/* The matching frame generation keeps CS asserted after four READ responses.
   Cancellation returns BUSY without touching the successor's bus or flags. */
BetaNorResult beta_nor_lcd_read_begin(uint32_t address, unsigned count, uint32_t generation);
/* SPI0 completion IRQ only, with the matching frame's existing read lease.
   Bounded drain96 polls + four READ-header bytes96 polls total. */
BetaNorResult beta_nor_lcd_read_next_owned(uint32_t address, unsigned count, uint32_t generation);
/* Release the frame driver's read-only lease, including a non-returning BOOT IRQ. */
void beta_nor_lcd_read_release(void);
BetaNorResult beta_nor_read_legacy_header(uint8_t out[BETA_NOR_LEGACY_HEADER_BYTES]);
bool beta_nor_range(uint32_t address, unsigned count, bool theme);
BetaNorResult beta_nor_program(uint32_t address, const uint8_t *data, unsigned count, bool theme);
BetaNorResult beta_nor_program_theme_page(uint32_t address, const uint8_t *data, unsigned count);
BetaNorResult beta_nor_erase(uint32_t address, bool theme);
/* Aligned, wholly-owned theme blocks only; no adjacent system bytes. */
BetaNorResult beta_nor_erase_theme_block(uint32_t address);

/* Used only by the explicit whole-chip maintenance operation. */
bool beta_nor_clear_claim(void);
BetaNorResult beta_nor_clear_chip(void);
BetaNorResult beta_nor_clear_verify_erased(uint32_t address, unsigned count, bool *erased);
BetaNorResult beta_nor_clear_block(uint32_t address);

#endif
