#include "clock_frames.h"

enum { LCD_WIDTH = 240, LCD_HEIGHT = 135 };

static bool valid_rect(unsigned x, unsigned y, unsigned width, unsigned height)
{
    return width != 0 && height != 0 && x < LCD_WIDTH && y < LCD_HEIGHT &&
           width <= LCD_WIDTH - x && height <= LCD_HEIGHT - y;
}

static bool valid_header(const uint8_t header[32], unsigned split)
{
    if (header == 0 || header[0] != 'M' || header[1] != 'T' ||
        header[2] != 'H' || header[3] != '1' || header[4] < 7 || header[4] > 10 || (header[4] >= 10 && (header[5] & 128u) != 0))
        return false;
    const unsigned width = header[8], height = header[9];
    const unsigned colon = header[11];
    return width != 0 && colon != 0 &&
           valid_rect(header[6], header[7], 4u * width + 4u * header[10] + colon, height) &&
           valid_rect(header[16], header[17], header[18], header[19]) &&
           split != 0 && split < header[24] &&
           valid_rect(header[22], header[23], header[24], header[25]);
}

static uint32_t stored_patch_bytes(const uint8_t header[32], unsigned width, unsigned height)
{
    const uint32_t raw = 2u * width * height;
    return header[4] >= 9u ? 2u * ((raw + 511u) / 512u) : raw;
}

uint32_t beta_clock_cache_bytes(const uint8_t header[32], unsigned split)
{
    if (!valid_header(header, split)) return 0;
    const unsigned digits = header[4] >= 9u ? 29u : 40u;
    return 2u + digits * stored_patch_bytes(header, header[8], header[9]) +
        2u * stored_patch_bytes(header, header[11], header[9]) +
        7u * stored_patch_bytes(header, header[18], header[19]) +
        31u * stored_patch_bytes(header, split, header[25]) +
        12u * stored_patch_bytes(header, header[24] - split, header[25]);
}

bool beta_clock_frame(const uint8_t header[32], uint32_t cache_base, unsigned split,
                      unsigned slot, unsigned value, BetaClockFrame *frame)
{
    const uint32_t total = beta_clock_cache_bytes(header, split);
    if (frame == 0 || total == 0 || cache_base > UINT32_MAX - total || slot > 7)
        return false;
    const unsigned width = header[8], height = header[9];
    const unsigned colon = header[11], gap = header[10];
    const bool compact = header[4] >= 9u;
    uint32_t offset = 2;
    unsigned x, y, frame_width, frame_height;
    if (slot < 4) {
        const unsigned limit = compact ? (slot == 0u ? 2u : slot == 2u ? 5u : 9u) : 9u;
        if (value > limit) return false;
        const unsigned first = compact ? (slot == 0u ? 0u : slot == 1u ? 3u : slot == 2u ? 13u : 19u) : slot * 10u;
        offset += (first + value) * stored_patch_bytes(header, width, height);
        x = header[6] + slot * (width + gap) + (slot >= 2 ? colon + gap : 0u);
        y = header[7];
        frame_width = width;
        frame_height = height;
    } else {
        offset += (compact ? 29u : 40u) * stored_patch_bytes(header, width, height);
        if (slot == 4) {
            if (value > 1) return false;
            offset += value * stored_patch_bytes(header, colon, height);
            x = header[6] + 2u * (width + gap);
            y = header[7];
            frame_width = colon;
            frame_height = height;
        } else {
            offset += 2u * stored_patch_bytes(header, colon, height);
            if (slot == 5) {
                if (value > 6) return false;
                offset += value * stored_patch_bytes(header, header[18], header[19]);
                x = header[16];
                y = header[17];
                frame_width = header[18];
                frame_height = header[19];
            } else {
                const unsigned left = split;
                offset += 7u * stored_patch_bytes(header, header[18], header[19]);
                x = header[22];
                y = header[23];
                frame_height = header[25];
                if (slot == 6) {
                    if (value > 30) return false;
                    frame_width = left;
                } else {
                    if (value > 11) return false;
                    offset += 31u * stored_patch_bytes(header, left, frame_height);
                    x += left;
                    frame_width = header[24] - left;
                }
                offset += value * stored_patch_bytes(header, frame_width, frame_height);
            }
        }
    }
    frame->offset = cache_base + offset;
    frame->x = (uint8_t)x;
    frame->y = (uint8_t)y;
    frame->width = (uint8_t)frame_width;
    frame->height = (uint8_t)frame_height;
    return true;
}
