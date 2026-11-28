#ifndef BETA_GAME_RUNTIME_H
#define BETA_GAME_RUNTIME_H

#include <stdbool.h>
#include <stdint.h>
#include "nor_bus.h"

enum { BETA_GAME_PASS, BETA_GAME_USED, BETA_GAME_HINT, BETA_GAME_LEAVE };

enum {
    BETA_GAME_TRACE_CORE = 1,
    BETA_GAME_TRACE_INIT_BANK,
    BETA_GAME_TRACE_INIT_CALL,
    BETA_GAME_TRACE_OUTPUT,
    BETA_GAME_TRACE_FRAME_RETURNED = 6,
    BETA_GAME_TRACE_BANK_STEP = 0x80,   // Low 5 bits carry the bank index.
    BETA_GAME_TRACE_BANK_RETURN = 0xA0, // Low 5 bits carry the bank index.
    BETA_GAME_TRACE_FRAME = 0xC0,
    BETA_GAME_TRACE_BANK_LOAD,
    BETA_GAME_TRACE_BANK_PREPARE = 0xC3,
    BETA_GAME_TRACE_TILE_PREPARE,
    BETA_GAME_TRACE_COMPOSE,
    BETA_GAME_TRACE_LCD_BEGIN,
    BETA_GAME_TRACE_LCD_SEND,
    BETA_GAME_TRACE_LCD_END,
    BETA_GAME_TRACE_RESOURCE_READ,
    BETA_GAME_TRACE_SAVE,
    BETA_GAME_TRACE_RESTORE,
    BETA_GAME_TRACE_VERIFY_CRC = 0xCC,
    BETA_GAME_TRACE_VERIFY_BAD = 0xCD,
    BETA_GAME_TRACE_VERIFY_READ_ERROR = 0xCE,
    BETA_GAME_TRACE_VERIFY_OK = 0xCF,
    BETA_GAME_TRACE_PREPARE_IVTM = 0xD0,   // Low 3 bits carry SYS0_IVTM before the call.
    BETA_GAME_TRACE_PREPARE_RETURN = 0xD8, // Same mapping, after the callback returns.
    BETA_GAME_TRACE_BANK_READ_ERROR = 0xE0, // Step returned after an asset read failed.
};

#define BETA_GAME_TRACE_SIGNATURE 0x474D0000u
#define BETA_GAME_TRACE_RETRY_FLAG 0x2000u
#define BETA_GAME_TRACE_CLOSED_FLAG 0x4000u
#define BETA_GAME_TRACE_WORD (*(volatile uint32_t *)(uintptr_t)BETA_GAME_TRACE_ADDRESS)

static inline uint32_t beta_game_reset_flags(void)
{
    return *(volatile const uint32_t *)(uintptr_t)0x40060014u & 0x1Fu;
}

static inline uint8_t beta_game_trace_current_stage(void)
{
    return *(volatile const uint8_t *)(uintptr_t)BETA_GAME_TRACE_ADDRESS;
}

static inline void beta_game_trace_stage(uint8_t stage)
{
    // The low byte holds the stage. Keep the pre-launch flags and marker.
    *(volatile uint8_t *)(uintptr_t)BETA_GAME_TRACE_ADDRESS = stage;
}

void beta_game_runtime_init(void);
void beta_game_stack_arm(void);
void beta_game_stack_sample(void);
bool beta_game_busy(void);
bool beta_game_owns_buffers(void);
bool beta_game_active(void);
bool beta_game_holding(void);
bool beta_game_due(void);
unsigned beta_game_chord(bool down, bool physical_fn, bool may_start);
void beta_game_input(unsigned usage, bool down);
BetaNorResult beta_game_launch(void);
void beta_game_stop(void);
void beta_game_begin_output(void);
void beta_game_end_session(void);
bool beta_game_frame(void);
unsigned beta_game_hid_pending(void);
void beta_game_hid_sent(unsigned kind);

#endif
