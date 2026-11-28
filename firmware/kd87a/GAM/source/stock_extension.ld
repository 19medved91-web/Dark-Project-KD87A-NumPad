MEMORY
{
    GAME_TILE (rx) : ORIGIN = 0x0001421C, LENGTH = 0x3C64
    GAME_HOST (rx) : ORIGIN = 0x00017E80, LENGTH = 0x12A0
    EXTENSION (rx) : ORIGIN = 0x00019400, LENGTH = 0x1E800
}

SECTIONS
{
    .game_tile : ALIGN(4)
    {
        *game_tile.o(.text .text.* .rodata .rodata.*)
        *lcd_frame.o(.text.beta_lcd_game_begin .text.beta_lcd_game_begin_rect .text.beta_lcd_game_end .text.beta_lcd_game_send_span
                     .text.beta_lcd_game_skip_rows .text.beta_lcd_game_record_solid .text.beta_lcd_game_reset_history)
        *external_layout.o(.text.beta_external_game_claim)
        *nor_bus.o(.text.beta_nor_game_read_claim .text.beta_nor_read_game_assets)
        *game_storage.o(.rodata.game_bank_crc)
        *game_runtime.o(.text.frame_clock .text.frame_lateness .text.frame_after
                       .text.advance_frame .text.beta_game_frame .text.draw_frame_region .text.service_bank
                       .text.tile_draw_bridge .rodata.tile_draw_bridge.bridge)
        *version_screen.o(.text.beta_overlay_job)
    } > GAME_TILE

    .game_host : ALIGN(4)
    {
        *game_storage.o(.text .text.* .rodata .rodata.*)
        *nor_bus.o(.text.beta_nor_check_erased)
        *nor_task.o(.text.beta_nor_task_erase_game_owned)
        *game_runtime.o(.text.beta_game_due)
        *lcd_frame.o(.text.game_pixels)
        *game_tile.o(.game_prepared_cache .game_copy .game_equal)
    } > GAME_HOST

    .stock_extension : ALIGN(4)
    {
        /* Native BL targets installed by build.py.
           All other code is retained through ordinary ELF relocations. */
        KEEP(*(
            .text.beta_version_key
            .text.beta_version_dispatch
            .text.single_screen_dispatch
            .text.transport_event
            .text.beta_rgb_stock_tick
            .text.beta_rgb_stock_key
            .text.beta_kd_start
            .text.single_screen_start
            .text.beta_usb_bus_reset
            .text.beta_feature_get_hook
            .text.beta_boot_notice_hook
            .text.beta_lcd_sleep
            .text.beta_lcd_frame_irq
            .text.beta_clean_boot_handoff
            .text.beta_wheel_up
            .text.beta_wheel_down
            .text.beta_wheel_mute
            .text.beta_lamp_descriptor_hook
            .text.beta_lamp_setup_hook
            .text.beta_lamp_standard_hook
            .text.beta_lamp_class_hook
            .text.beta_lamp_out_hook
            .text.beta_version_expire
            .text.beta_rtc_write_and_refresh
            .text.beta_hold_expired
            .text.beta_feature_out_hook
            .text.beta_feature_status_hook
            .text.beta_vendor_tail
            .text.beta_matrix_take_snapshot
            .text.beta_matrix_wrap
            .text.beta_matrix_sample_rows
            .text.beta_win_lock
            .text.beta_macro_tick
            .text.beta_macro_keyboard
            .text.beta_macro_nkro
            .text.beta_macro_consumer
            .text.beta_macro_system
            .text.beta_macro_mouse
        ))
        KEEP(*(.rodata.firmware_version))
        *game_tile.o(.game_prepared)
        KEEP(*(.text.beta_rgb_idle_guard .text.beta_rgb_suspend_guard))
        *(.text .text.*)
        *(.rodata .rodata.*)
    } > EXTENSION

    .unexpected : { *(.data .data.* .bss .bss.* COMMON) } > EXTENSION
    ASSERT(ADDR(.game_tile) == ORIGIN(GAME_TILE) && SIZEOF(.game_tile) > 0 &&
           SIZEOF(.game_tile) <= LENGTH(GAME_TILE), "Game compositor must fit the retired ASCII glyph region")
    ASSERT(ADDR(.game_host) == ORIGIN(GAME_HOST) && SIZEOF(.game_host) > 0 &&
           SIZEOF(.game_host) <= LENGTH(GAME_HOST), "Game host must fit the retired C04 glyph region")
    ASSERT(SIZEOF(.unexpected) == 0, "Extension must use only the audited stock workspace")
    ASSERT(ADDR(.stock_extension) + SIZEOF(.stock_extension) <= 0x36000,
           "KD reactive repair must stay within its internal Flash budget")
    /DISCARD/ : { *(.ARM.exidx* .ARM.extab* .comment .note*) }
}
