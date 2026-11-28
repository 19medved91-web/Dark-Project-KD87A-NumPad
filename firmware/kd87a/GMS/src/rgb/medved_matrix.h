#ifndef MEDVED_MATRIX_H
#define MEDVED_MATRIX_H
#include "medved.h"
#define MD_MATRIX_BYTES ((MD_KEYS + 7u) / 8u)
typedef struct {
    uint8_t slot;
    bool down;
} md_key_edge;
typedef struct {
    uint32_t changed_at[MD_KEYS], last_sample;
    uint8_t candidate[MD_MATRIX_BYTES],stable[MD_MATRIX_BYTES],settle_ms;
    bool sampled;
} md_matrix;
md_result md_matrix_init(md_matrix *matrix, uint8_t settle_ms);
md_result md_matrix_sample(md_matrix *matrix, const uint8_t *pressed, uint32_t now,
                           md_key_edge *edges, size_t capacity, size_t *count);
void md_matrix_reset(md_matrix *matrix);
#endif
