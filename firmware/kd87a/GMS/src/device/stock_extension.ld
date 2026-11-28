MEMORY
{
    GAME_RECOVERY (rx) : ORIGIN = 0x000044D8, LENGTH = 0xDE
    GAME_TILE (rx) : ORIGIN = 0x0001421C, LENGTH = 0x3C64
    GAME_HOST (rx) : ORIGIN = 0x00017E80, LENGTH = 0x12B0
    EXTENSION (rx) : ORIGIN = 0x00019400, LENGTH = 0x1E800
}

SECTIONS
{
    .game_recovery : ALIGN(4)
    {
        KEEP(*stock_hooks.o(.text.beta_game_hard_fault))
        *game_tile.o(.text.beta_game_tile_commit)
    } > GAME_RECOVERY

    .game_tile : ALIGN(4)
    {
        *game_tile.o(.text .text.* .rodata .rodata.*)
        *lcd_frame.o(.text.beta_lcd_game_begin .text.beta_lcd_game_begin_rect .text.beta_lcd_game_end .text.beta_lcd_game_send_span
                     .text.beta_lcd_game_skip_rows)
        *external_layout.o(.text.beta_external_game_claim)
        *nor_bus.o(.text.beta_nor_game_read_claim .text.beta_nor_read_game_assets)
        *game_storage.o(.rodata.game_bank_crc .text.beta_game_verify_installed_step .text.read_installed_header)
        *fn_wire.o(.text.game_trace_reply .text.game_stack_reply .text.nor_id_reply)
        *game_runtime.o(.text.frame_clock .text.frame_lateness .text.frame_after .text.advance_frame
                       .text.capture_prepare_clocks
                       .text.beta_game_frame .text.service_bank .text.trace_bank_result .text.draw_frame_region
                       .text.pause_matrix_irq .text.resume_matrix_irq .text.call_bank_prepare .text.call_bank_full_draw
                       .text.tile_draw_bridge .rodata.tile_draw_bridge.bridge)
        *stock_hooks.o(.text.beta_game_stack_arm .text.beta_game_stack_sample)
        *stock_hooks.o(.text.beta_game_prepare_frame .text.beta_game_prepare_sram_code
                       .text.beta_game_clock_snapshot .text.beta_game_fault_record)
        /* The native USER reset code branches to this established address. */
        FILL(0xFFFFFFFF)
        . = ABSOLUTE(0x00017B44);
        KEEP(*stock_hooks.o(.text.beta_game_stack_capture))
        FILL(0)
        *stock_hooks.o(.text.beta_game_call_bank)
        *version_screen.o(.text.draw_game_restore_row)
        *lcd_frame.o(.text.beta_lcd_game_row)
    } > GAME_TILE

    .game_host : ALIGN(4)
    {
        *game_storage.o(.text .text.* .rodata .rodata.*)
        *game_runtime.o(.text.beta_game_due .text.beta_game_hid_pending .text.beta_game_hid_sent)
        *version_screen.o(.text.beta_overlay_job)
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
        /* Keep the 160 compositor and every following code address fixed.
           The longer stable identity occupies erased space after the tables. */
        . += 16;
        *game_tile.o(.game_prepared)
        *lcd_frame.o(.text.beta_lcd_game_record_solid .text.beta_lcd_game_reset_history)
        *(.text .text.*)
        *(.rodata .rodata.*)
        KEEP(*(.firmware_identity))
    } > EXTENSION

    .unexpected : { *(.data .data.* .bss .bss.* COMMON) } > EXTENSION
    ASSERT(ADDR(.game_recovery) == ORIGIN(GAME_RECOVERY) &&
           SIZEOF(.game_recovery) <= LENGTH(GAME_RECOVERY), "Game recovery exceeds the retired EP3 worker")
    ASSERT(ADDR(.game_tile) == ORIGIN(GAME_TILE) && SIZEOF(.game_tile) > 0 &&
           SIZEOF(.game_tile) <= LENGTH(GAME_TILE), "Game compositor must fit the retired ASCII glyph region")
    ASSERT((beta_game_stack_capture & ~1) == 0x00017B44, "Native USER reset target moved")
    ASSERT(ADDR(.game_host) == ORIGIN(GAME_HOST) && SIZEOF(.game_host) > 0 &&
           SIZEOF(.game_host) <= LENGTH(GAME_HOST), "Game host must fit the retired C04 glyph region")
    ASSERT(SIZEOF(.unexpected) == 0, "Extension must use only the audited stock workspace")
    ASSERT(ADDR(.stock_extension) + SIZEOF(.stock_extension) <= 0x35600,
           "KD internal Flash must preserve 9728 bytes for additional RGB effects")
    /DISCARD/ : { *(.ARM.exidx* .ARM.extab* .comment .note*) }
}
