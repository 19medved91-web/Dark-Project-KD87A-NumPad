#include "medved_rgb.h"
bool md_rgb_geometry_valid(const md_rgb_geometry *g) {
    if (!g || !g->map_id || g->target != 2 || !g->count ||
        g->count > MD_RGB_POINTS)
        return false;
    for (unsigned i = 0; i < MD_RGB_POINTS; i++) {
        if ((!g->axes_valid || i >= g->count) && (g->rows[i] || g->columns[i]))
            return false;
        if (g->axes_valid && (g->rows[i] >= MD_RGB_POINTS || g->columns[i] >= MD_RGB_POINTS))
            return false;
        if (i >= g->count) {
            if (g->points[i].x || g->points[i].y)
                return false;
            continue;
        }
        if (g->points[i].x > 4095 || g->points[i].y > 4095)
            return false;
        for (unsigned j = 0; j < i; j++)
            if (g->axes_valid && g->rows[i] == g->rows[j] && g->columns[i] == g->columns[j])
                return false;
        for (unsigned j = 0; j < i; j++)
            if (g->points[i].x == g->points[j].x && g->points[i].y == g->points[j].y)
                return false;
    }
    return true;
}
