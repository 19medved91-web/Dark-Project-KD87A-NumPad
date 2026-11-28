#include "medved_rgb.h"
uint8_t md_rgb_path(const md_rgb_geometry *g, const uint8_t *mask, bool vertical, uint8_t *path) {
    for (unsigned i = 0; i < MD_RGB_POINTS; i++)
        path[i] = 0;
    if (!g->axes_valid)
        return 0;
    const uint8_t *groups = vertical ? g->columns : g->rows;
    unsigned n = 0;
    for (unsigned i = 0; i < g->count; i++)
        if (mask[i / 8u] & (1u << (i % 8u))) {
            unsigned at = n++, coordinate = vertical ? g->points[i].y : g->points[i].x;
            while (at) {
                unsigned old = path[at - 1u],
                         previous = vertical ? g->points[old].y : g->points[old].x;
                if (groups[old] < groups[i] || (groups[old] == groups[i] && previous <= coordinate))
                    break;
                path[at] = path[at - 1u];
                at--;
            }
            path[at] = (uint8_t)i;
        }
    unsigned begin = 0, ordinal = 0;
    while (begin < n) {
        unsigned end = begin + 1u;
        while (end < n && groups[path[end]] == groups[path[begin]])
            end++;
        if (ordinal & 1u)
            for (unsigned a = begin, b = end - 1u; a < b; a++, b--) {
                uint8_t tmp = path[a];
                path[a] = path[b];
                path[b] = tmp;
            }
        ordinal++;
        begin = end;
    }
    return (uint8_t)n;
}
