#ifndef BETA_CALCULATOR_H
#define BETA_CALCULATOR_H

#include <stdbool.h>
#include <stdint.h>

enum {
    BETA_CALC_PANEL_Y = 26,
    BETA_CALC_PANEL_END = 108,
    BETA_CALC_TEXT_CELLS = 16,
    BETA_CALC_EXPRESSION = 0,
    BETA_CALC_RESULT,
    BETA_CALC_MEMORY,
};

typedef struct {
    /* Thirteen decimal digits, least significant first; sign in nibble 13. */
    uint8_t packed[7];
} BetaCalculatorNumber;

typedef struct {
    BetaCalculatorNumber operand, value, memory;
    uint8_t operation, fraction, flags;
} BetaCalculatorValue;

void beta_calculator_key(BetaCalculatorValue *value, unsigned key);
void beta_calculator_text(const BetaCalculatorValue *value, char *top, char *bottom);
bool beta_calculator_has_memory(const BetaCalculatorValue *value);
bool beta_calculator_prompt_row(unsigned y);
bool beta_calculator_screen_row(unsigned y);
bool beta_calculator_cell(unsigned field, unsigned cell, char letter);
/* Only the native LCD worker draws; USB commands publish metadata and keys. */
unsigned beta_calculator_request(uint32_t tx, const uint8_t *body, unsigned size,
                                 uint8_t *reply, unsigned *length);
void beta_calculator_end_session(void);

#endif
