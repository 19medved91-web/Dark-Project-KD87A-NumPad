#include "calculator.h"
#include "calculator_mask.h"
#include "kd_runtime_support.h"
#include "lcd_frame.h"
#include <stddef.h>

enum {
    FRACTION_DIGITS = 3,
    DIGITS = 13,
    DECIMAL = 1u,
    ENTERED = 2u,
    RESULT = 4u,
    ERROR = 8u,
    SIGN = 0x10u,
    ADD = 12,
    SUBTRACT,
    MULTIPLY,
    DIVIDE,
    EQUALS,
    BACKSPACE,
    CLEAR,
    MEMORY_CLEAR,
    MEMORY_RECALL,
    MEMORY_ADD,
    MEMORY_SUBTRACT,
    LCD_WIDTH = 240,
    MASK_X = (LCD_WIDTH - BETA_CALC_MASK_WIDTH) / 2,
    TITLE_Y = 12,
    TOP_Y = 47,
    BOTTOM_Y = 79,
    VALUE_RIGHT = 232,
    INK = 0xff,
};

typedef BetaCalculatorNumber Number;

static unsigned digit(const Number *number, unsigned index)
{
    return number->packed[index / 2] >> (4u * (index & 1u)) & 15u;
}

static void write_digit(Number *number, unsigned index, unsigned value)
{
    const unsigned shift = 4u * (index & 1u);
    uint8_t *const byte = &number->packed[index / 2];
    *byte = (uint8_t)((*byte & ~(15u << shift)) | (value << shift));
}

static bool nonzero(const Number *number)
{
    for (unsigned i = 0; i < DIGITS; ++i)
        if (digit(number, i) != 0) return true;
    return false;
}

static bool negative(const Number *number)
{
    return (number->packed[DIGITS / 2] & SIGN) != 0;
}

static void sign(Number *number, bool minus)
{
    if (minus && nonzero(number)) number->packed[DIGITS / 2] |= SIGN;
    else number->packed[DIGITS / 2] &= (uint8_t)~SIGN;
}

static bool sum(Number *out, const Number *a, const Number *b, bool subtract)
{
    const bool a_minus = negative(a), b_minus = negative(b) != subtract;
    const bool same_sign = a_minus == b_minus;
    bool minus = a_minus;
    if (!same_sign) {
        /* Subtract the smaller magnitude to keep every stored digit positive. */
        for (unsigned i = DIGITS; i > 0; --i) {
            const unsigned av = digit(a, i - 1u), bv = digit(b, i - 1u);
            if (av == bv) continue;
            if (av < bv) {
                const Number *swap = a;
                a = b;
                b = swap;
                minus = b_minus;
            }
            break;
        }
    }
    unsigned carry = 0;
    for (unsigned i = 0; i < DIGITS; ++i) {
        const unsigned av = digit(a, i), bv = digit(b, i);
        unsigned place;
        if (same_sign) {
            place = av + bv + carry;
            carry = place >= 10;
            if (carry != 0) place -= 10;
        } else {
            const unsigned reduce = bv + carry;
            carry = av < reduce;
            place = av + (carry != 0 ? 10u : 0u) - reduce;
        }
        write_digit(out, i, place);
    }
    sign(out, minus);
    return carry == 0;
}

static bool product(Number *out, const Number *a, const Number *b)
{
    unsigned carry = 0;
    for (unsigned column = 0; column < DIGITS * 2u; ++column) {
        unsigned total = carry;
        for (unsigned i = 0; i < DIGITS && i <= column; ++i)
            if (column - i < DIGITS) total += digit(a, i) * digit(b, column - i);
        /* ARMv6-M has no division instruction. The bounded decimal column
           sum keeps the existing shared 32-bit divider sufficient. */
        kd_divmod32 result;
        (void)kd_divide_u32(total, 10, &result);
        carry = result.quotient;
        if (column < FRACTION_DIGITS) continue;
        const unsigned output = column - FRACTION_DIGITS;
        if (output < DIGITS) write_digit(out, output, result.remainder);
        else if (result.remainder != 0) return false;
    }
    sign(out, negative(a) != negative(b));
    return true;
}

static bool remainder_at_least(const uint8_t *remainder, const Number *divisor)
{
    if (remainder[DIGITS] != 0) return true;
    for (unsigned i = DIGITS; i > 0; --i) {
        const unsigned a = remainder[i - 1u], b = digit(divisor, i - 1u);
        if (a != b) return a > b;
    }
    return true;
}

static bool quotient(Number *out, const Number *a, const Number *b)
{
    if (!nonzero(b)) return false;
    /* A remainder below the divisor gains only one decimal place per step.
       After scaling there are 16 input digits and at most 9 subtracts each. */
    uint8_t remainder[DIGITS + 1];
    kd_bytes_zero(remainder, sizeof(remainder));
    for (unsigned pos = DIGITS + FRACTION_DIGITS; pos != 0; --pos) {
        const unsigned column = pos - 1u;
        for (unsigned i = DIGITS; i > 0; --i) remainder[i] = remainder[i - 1u];
        remainder[0] = (uint8_t)(column < FRACTION_DIGITS ? 0 : digit(a, column - FRACTION_DIGITS));
        unsigned place = 0;
        while (place < 9 && remainder_at_least(remainder, b)) {
            unsigned borrow = 0;
            for (unsigned i = 0; i < DIGITS; ++i) {
                const unsigned reduce = digit(b, i) + borrow;
                const unsigned current = remainder[i];
                borrow = current < reduce;
                remainder[i] = (uint8_t)(current + (borrow != 0 ? 10u : 0u) - reduce);
            }
            remainder[DIGITS] -= (uint8_t)borrow;
            ++place;
        }
        if (column < DIGITS) write_digit(out, column, place);
        else if (place != 0) return false;
    }
    sign(out, negative(a) != negative(b));
    return true;
}

static bool operate(BetaCalculatorValue *value)
{
    Number result;
    kd_bytes_zero(&result, sizeof(result));
    const Number *const a = &value->operand, *const b = &value->value;
    bool ok;
    switch (value->operation) {
    case ADD: ok = sum(&result, a, b, false); break;
    case SUBTRACT: ok = sum(&result, a, b, true); break;
    case MULTIPLY: ok = product(&result, a, b); break;
    default: ok = quotient(&result, a, b); break;
    }
    if (ok) kd_bytes_copy(&value->value, &result, sizeof(result));
    return ok;
}

static unsigned fractional_digits(const Number *number)
{
    for (unsigned i = 0; i < FRACTION_DIGITS; ++i)
        if (digit(number, i) != 0) return FRACTION_DIGITS - i;
    return 0;
}

static void clear_entry(BetaCalculatorValue *value)
{
    kd_bytes_zero(&value->operand, sizeof(value->operand));
    kd_bytes_zero(&value->value, sizeof(value->value));
    value->operation = value->fraction = value->flags = 0;
}

static void memory_key(BetaCalculatorValue *value, unsigned key)
{
    if (key == MEMORY_CLEAR) {
        kd_bytes_zero(&value->memory, sizeof(value->memory));
    } else if (key == MEMORY_RECALL) {
        if ((value->flags & ERROR) != 0) clear_entry(value);
        kd_bytes_copy(&value->value, &value->memory, sizeof(value->value));
        value->fraction = (uint8_t)fractional_digits(&value->value);
        value->flags = ENTERED | (value->fraction != 0 ? DECIMAL : 0);
    } else if ((value->flags & ERROR) == 0) {
        Number result;
        kd_bytes_zero(&result, sizeof(result));
        if (sum(&result, &value->memory, &value->value, key == MEMORY_SUBTRACT))
            kd_bytes_copy(&value->memory, &result, sizeof(result));
        else value->flags = ERROR;
    }
}

void beta_calculator_key(BetaCalculatorValue *value, unsigned key)
{
    if (key >= MEMORY_CLEAR) {
        memory_key(value, key);
        return;
    }
    if (key == CLEAR || ((value->flags & ERROR) != 0 && key <= 11)) {
        clear_entry(value);
        if (key == CLEAR) return;
    }
    if ((value->flags & ERROR) != 0) return;
    if (key >= ADD && key <= EQUALS) {
        if (value->operation != 0 && (value->flags & ENTERED) != 0 && !operate(value)) {
            value->flags = ERROR;
            return;
        }
        kd_bytes_copy(&value->operand, &value->value, sizeof(value->value));
        value->operation = key == EQUALS ? 0 : (uint8_t)key;
        value->flags = key == EQUALS ? RESULT : 0;
        value->fraction = 0;
        return;
    }
    if (key == BACKSPACE) {
        if ((value->flags & ENTERED) == 0) return;
        if ((value->flags & DECIMAL) != 0) {
            if (value->fraction == 0) value->flags &= (uint8_t)~DECIMAL;
            else {
                write_digit(&value->value, FRACTION_DIGITS - value->fraction, 0);
                --value->fraction;
            }
        } else {
            for (unsigned i = FRACTION_DIGITS; i + 1u < DIGITS; ++i)
                write_digit(&value->value, i, digit(&value->value, i + 1u));
            write_digit(&value->value, DIGITS - 1u, 0);
        }
        sign(&value->value, negative(&value->value));
        return;
    }
    if ((value->flags & ENTERED) == 0) {
        kd_bytes_zero(&value->value, sizeof(value->value));
        value->fraction = 0;
        value->flags = ENTERED;
    }
    if (key == 11) {
        value->flags |= DECIMAL;
    } else if ((value->flags & DECIMAL) != 0) {
        if (value->fraction < FRACTION_DIGITS)
            write_digit(&value->value, FRACTION_DIGITS - ++value->fraction, key - 1u);
    } else if (digit(&value->value, DIGITS - 1u) == 0) {
        for (unsigned i = DIGITS - 1u; i > FRACTION_DIGITS; --i)
            write_digit(&value->value, i, digit(&value->value, i - 1u));
        write_digit(&value->value, FRACTION_DIGITS, key - 1u);
    }
}

bool beta_calculator_has_memory(const BetaCalculatorValue *value)
{
    return nonzero(&value->memory);
}

static void number_text(char *text, unsigned end, const Number *number,
                        bool decimal, unsigned entered_fraction)
{
    const unsigned fraction = decimal ? entered_fraction : fractional_digits(number);
    if (decimal || fraction != 0) {
        for (unsigned i = fraction; i != 0; --i)
            text[--end] = (char)('0' + digit(number, FRACTION_DIGITS - i));
        text[--end] = ',';
    }
    unsigned highest = DIGITS - 1u;
    while (highest > FRACTION_DIGITS && digit(number, highest) == 0) --highest;
    for (unsigned i = FRACTION_DIGITS; i <= highest; ++i)
        text[--end] = (char)('0' + digit(number, i));
    if (negative(number)) text[--end] = '-';
}

void beta_calculator_text(const BetaCalculatorValue *value, char *top, char *bottom)
{
    kd_bytes_zero(top, BETA_CALC_TEXT_CELLS);
    kd_bytes_zero(bottom, BETA_CALC_TEXT_CELLS);
    if ((value->flags & ERROR) != 0) {
        kd_bytes_copy(bottom + BETA_CALC_TEXT_CELLS - 3, "Err", 3);
        return;
    }
    if (value->operation != 0) {
        static const char operators[] = "+-*/";
        top[BETA_CALC_TEXT_CELLS - 1] = operators[value->operation - ADD];
        number_text(top, BETA_CALC_TEXT_CELLS - 1, &value->operand, false, 0);
    } else if ((value->flags & RESULT) != 0) {
        top[BETA_CALC_TEXT_CELLS - 1] = '=';
    }
    number_text(bottom, BETA_CALC_TEXT_CELLS, &value->value,
                (value->flags & DECIMAL) != 0, value->fraction);
}

static bool bit(const uint8_t *row, unsigned column)
{
    return row != NULL && (row[column / 8u] & (1u << (column & 7u))) != 0;
}

static bool paint_ink_row(const uint8_t *row, unsigned y)
{
    unsigned budget = 4096;
    /* Skip every unpainted pixel. The existing theme stays visible between
       glyph strokes and anywhere outside the prompt. */
    for (unsigned x = 0; x < BETA_CALC_MASK_WIDTH;) {
        while (x < BETA_CALC_MASK_WIDTH && !bit(row, x)) ++x;
        const unsigned first = x;
        while (x < BETA_CALC_MASK_WIDTH && bit(row, x)) ++x;
        if (x == first) break;
        if (!beta_lcd_cpu_begin(MASK_X + first, x - first, y, y + 1u, &budget)) return false;
        bool complete = true;
        for (unsigned i = first; i < x && complete; ++i)
            complete = beta_lcd_cpu_byte(INK, &budget) && beta_lcd_cpu_byte(INK, &budget);
        const bool ended = beta_lcd_cpu_end();
        if (!complete || !ended) return false;
    }
    return true;
}

bool beta_calculator_prompt_row(unsigned y)
{
    enum { FIRST = (BETA_CALC_PANEL_Y + BETA_CALC_PANEL_END - BETA_CALC_PROMPT_HEIGHT) / 2 };
    if (y < FIRST || y >= FIRST + BETA_CALC_PROMPT_HEIGHT) return true;
    return paint_ink_row(beta_calc_prompt_mask + (y - FIRST) * (BETA_CALC_MASK_WIDTH / 8u), y);
}

static bool paint(unsigned x, unsigned y, unsigned width, unsigned height,
                  const uint8_t *rows, unsigned row_stride)
{
    unsigned budget = 4096;
    if (!beta_lcd_cpu_begin(x, width, y, y + height, &budget)) return false;
    bool complete = true;
    for (unsigned row = 0; row < height && complete; ++row) {
        const uint8_t *const pixels = rows == NULL ? NULL : rows + row * row_stride;
        for (unsigned column = 0; column < width && complete; ++column) {
            const unsigned color = bit(pixels, column) ? INK : 0;
            complete = beta_lcd_cpu_byte(color, &budget) && beta_lcd_cpu_byte(color, &budget);
        }
    }
    const bool ended = beta_lcd_cpu_end();
    return complete && ended;
}

bool beta_calculator_screen_row(unsigned y)
{
    /* The title's 216-pixel mask is centered. First use a full black row,
       then paint the precomputed text in its exact subwindow. */
    if (!paint(0, y, LCD_WIDTH, 1, NULL, 0)) return false;
    if (y < TITLE_Y || y >= TITLE_Y + BETA_CALC_TITLE_HEIGHT) return true;
    return paint_ink_row(beta_calc_title_mask + (y - TITLE_Y) * (BETA_CALC_MASK_WIDTH / 8u), y);
}

bool beta_calculator_cell(unsigned field, unsigned cell, char letter)
{
    static const char codes[] = "0123456789-+*/=,ErM";
    unsigned glyph = 0;
    while (codes[glyph] != 0 && codes[glyph] != letter) ++glyph;
    const bool large = field == BETA_CALC_RESULT;
    const unsigned width = large ? BETA_CALC_LARGE_WIDTH : BETA_CALC_SMALL_WIDTH;
    const unsigned height = large ? BETA_CALC_LARGE_HEIGHT : BETA_CALC_SMALL_HEIGHT;
    const unsigned stride = (width + 7u) / 8u;
    const unsigned x = field == BETA_CALC_MEMORY ? MASK_X :
                       VALUE_RIGHT - (BETA_CALC_TEXT_CELLS - cell) * width;
    const unsigned y = large ? BOTTOM_Y : field == BETA_CALC_MEMORY ? TITLE_Y : TOP_Y;
    const uint8_t *rows = NULL;
    if (codes[glyph] != 0) {
        const uint8_t *table = large ? beta_calc_large_glyphs : beta_calc_small_glyphs;
        rows = table + glyph * height * stride;
    }
    _Static_assert(VALUE_RIGHT >= BETA_CALC_TEXT_CELLS * BETA_CALC_LARGE_WIDTH &&
                   BOTTOM_Y + BETA_CALC_LARGE_HEIGHT <= 135 &&
                   TOP_Y + BETA_CALC_SMALL_HEIGHT <= BOTTOM_Y,
                   "Calculator text must stay in the display");
    return paint(x, y, width, height, rows, stride);
}
