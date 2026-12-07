#include "medved_stars.h"
#include <stddef.h>
#define NONE 255u
#define FADE_MS 380u
_Static_assert(MD_RGB_POINTS==85u&&MD_STAR_MAX==20u,"KD star population bound");
_Static_assert(sizeof(((md_stars *)0)->nearby)==447u,"KD unordered-pair cache SRAM allocation");
/* Row starts of the strict lower triangle: a*(a-1)/2. Immutable indices,
   not animation state; avoid multiplication in the candidate-selection path. */
static const uint16_t pair_start[MD_RGB_POINTS]={
 0,0,1,3,6,10,15,21,28,36,
 45,55,66,78,91,105,120,136,153,171,
 190,210,231,253,276,300,325,351,378,406,
 435,465,496,528,561,595,630,666,703,741,
 780,820,861,903,946,990,1035,1081,1128,1176,
 1225,1275,1326,1378,1431,1485,1540,1596,1653,1711,
 1770,1830,1891,1953,2016,2080,2145,2211,2278,2346,
 2415,2485,2556,2628,2701,2775,2850,2926,3003,3081,
 3160,3240,3321,3403,3486
};
static uint32_t random_next(md_stars *s) {
    uint32_t x = s->random;
    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    s->random = x;
    return x;
}
static bool eligible(const md_stars *s, unsigned slot) {
    return (s->eligible[slot / 8u] & (1u << (slot % 8u))) != 0;
}
static uint32_t distance(const md_rgb_geometry *g, unsigned a, unsigned b) {
    int32_t x = (int32_t)g->points[a].x - g->points[b].x;
    int32_t y = (int32_t)g->points[a].y - g->points[b].y;
    return (uint32_t)(x * x + y * y);
}
static unsigned root(uint32_t n) {
    unsigned low = 0, high = 5792;
    while (low < high) {
        unsigned middle = (low + high + 1u) / 2u;
        if (middle * middle <= n)
            low = middle;
        else
            high = middle - 1u;
    }
    return low;
}
enum {
    NEAREST_PADDING = (_Alignof(uint32_t) - offsetof(md_stars, nearby) % _Alignof(uint32_t)) %
                      _Alignof(uint32_t)
};
_Static_assert(sizeof(((md_stars *)0)->nearby) >= NEAREST_PADDING + MD_RGB_POINTS * sizeof(uint32_t) &&
               _Alignof(md_stars) >= _Alignof(uint32_t),
               "Stars scratch must fit the aligned neighborhood cache");
static unsigned pitch(md_stars *s, const md_rgb_geometry *g) {
    // Start calculates pitch before neighbors() fills the whole cache.
    // Fixed-size copies preserve the byte array's type and compile to words.
    uint8_t *const nearest = __builtin_assume_aligned(s->nearby + NEAREST_PADDING, _Alignof(uint32_t));
    unsigned n = 0;
    for (unsigned i = 0; i < g->count; i++)
        if (eligible(s, i)) {
            uint32_t best = UINT32_MAX;
            for (unsigned j = 0; j < g->count; j++)
                if (i != j && eligible(s, j)) {
                    uint32_t d = distance(g, i, j);
                    if (d < best)
                        best = d;
                }
            if (best != UINT32_MAX) {
                unsigned at = n++;
                while (at != 0) {
                    uint32_t previous;
                    __builtin_memcpy(&previous, nearest + (at - 1u) * sizeof(previous), sizeof(previous));
                    if (previous <= best) break;
                    __builtin_memcpy(nearest + at * sizeof(previous), &previous, sizeof(previous));
                    --at;
                }
                __builtin_memcpy(nearest + at * sizeof(best), &best, sizeof(best));
            }
        }
    if (n == 0) return 1u;
    uint32_t middle;
    __builtin_memcpy(&middle, nearest + (n / 2u) * sizeof(middle), sizeof(middle));
    return root(middle);
}
static void neighbors(md_stars *s,const md_rgb_geometry *g){
    /* Same predicate and rounding; rebuild only when pitch/spacing change.
       Random sequence, candidate order and timing are not changed. */
    unsigned radius = (s->pitch * s->spacing + 99u) / 100u;
    for(unsigned i=0;i<MD_STAR_NEIGHBOR_BYTES;i++)s->nearby[i]=0;
    for(unsigned a=1;a<g->count;a++)
        for(unsigned b=0;b<a;b++)
            if(distance(g,a,b)<radius*radius){
                unsigned at=pair_start[a]+b;
                s->nearby[at/8u]|=(uint8_t)(1u<<(at%8u));
            }
}
static bool near(const md_stars *s,unsigned a,unsigned b){
    if(a==b)return true;
    if(a<b){unsigned swap=a;a=b;b=swap;}
    unsigned at=pair_start[a]+b;
    return((s->nearby[at/8u]>>(at%8u))&1u)!=0;
}
static bool compatible(const md_stars *s, unsigned slot,
                       const uint8_t *chosen, unsigned count, unsigned except) {
    for (unsigned i = 0; i < count; i++)
        if (i != except && near(s, slot, chosen[i]))
            return false;
    return true;
}
static void shuffle(md_stars *s, uint8_t *slots, unsigned n) {
    for (unsigned i = n; i > 1; i--) {
        unsigned other = random_next(s) % i;
        uint8_t v = slots[i - 1u];
        slots[i - 1u] = slots[other];
        slots[other] = v;
    }
}
static void constellation(md_stars *s, const md_rgb_geometry *g) {
    uint8_t order[MD_RGB_POINTS], chosen[MD_STAR_MAX];
    s->count = 0;
    for (unsigned attempt = 0; attempt < 32; attempt++) {
        unsigned n = 0, count = 0;
        for (unsigned slot = 0; slot < g->count; slot++)
            if (eligible(s, slot))
                order[n++] = (uint8_t)slot;
        shuffle(s, order, n);
        for (unsigned i = 0; i < n && count < s->requested; i++)
            if (compatible(s, order[i], chosen, count, NONE))
                chosen[count++] = order[i];
        if (count > s->count) {
            s->count = (uint8_t)count;
            for (unsigned i = 0; i < count; i++)
                s->slots[i] = chosen[i];
        }
        if (count == s->requested)
            return;
    }
}
void md_stars_speed(md_stars *s, uint8_t speed) {
    if (speed < 1 || speed > 6)
        return;
    unsigned duration = 1800u - (speed - 1u) * 260u;
    if (s->hold_ms && !s->fading_out && s->elapsed >= FADE_MS)
        s->elapsed = (uint16_t)(FADE_MS + (s->elapsed - FADE_MS) * (duration - FADE_MS) /
                                              (s->hold_ms - FADE_MS));
    s->hold_ms = (uint16_t)duration;
}
void md_stars_start(md_stars *s, const md_rgb_geometry *g, const uint8_t mask[MD_STAR_MASK_BYTES],
                    uint32_t seed, uint8_t speed) {
    *s = (md_stars){.random = seed ? seed : 0x6d656476u,
                    .spacing = 165,
                    .outgoing = NONE,
                    .incoming = NONE,
                    .last_added = NONE,
                    .initial = true};
    for (unsigned i = 0; i < MD_STAR_MASK_BYTES; i++)
        s->eligible[i] = mask[i];
    for (unsigned slot = 0; slot < g->count; slot++)
        if (eligible(s, slot))
            s->pool++;
    unsigned half = (s->pool * 12u + 50u) / 100u;
    if (!half)
        half = 1;
    unsigned target = 2u * half;
    if (target > s->pool)
        target = s->pool;
    s->requested = (uint8_t)target;
    md_stars_speed(s, speed);
    if (!s->pool) {
        s->stationary = true;
        return;
    }
    s->pitch = (uint16_t)pitch(s, g);
    neighbors(s,g);
    constellation(s, g);
    if (s->count < s->requested) {
        s->spacing = 135;
        neighbors(s,g);
        constellation(s, g);
    }
    for (unsigned i = 0; i < s->count; i++)
        s->hues[i] = (uint16_t)(random_next(s) % 360u);
    s->stationary = s->count == s->pool;
}
static bool begin_move(md_stars *s, const md_rgb_geometry *g) {
    uint8_t order[MD_STAR_MAX];
    for (unsigned i = 0; i < s->count; i++)
        order[i] = (uint8_t)i;
    shuffle(s, order, s->count);
    /* Defer the most recently added star, without forbidding it as a last resort. */
    for (unsigned i = 0; i + 1u < s->count; i++)
        if (s->slots[order[i]] == s->last_added) {
            uint8_t value = order[i];
            for (unsigned j = i; j + 1u < s->count; j++)
                order[j] = order[j + 1u];
            order[s->count - 1u] = value;
            break;
        }
    for (unsigned i = 0; i < s->count; i++) {
        unsigned out = order[i], candidates = 0, distant = 0;
        uint8_t any = NONE, far = NONE;
        for (unsigned slot = 0; slot < g->count; slot++)
            if (eligible(s, slot)) {
                bool used = false;
                for (unsigned j = 0; j < s->count; j++)
                    if (s->slots[j] == slot)
                        used = true;
                if (used || !compatible(s, slot, s->slots, s->count, out))
                    continue;
                if (random_next(s) % ++candidates == 0)
                    any = (uint8_t)slot;
                if (!near(s, slot, s->slots[out]) && random_next(s) % ++distant == 0)
                    far = (uint8_t)slot;
            }
        if (candidates) {
            s->outgoing = (uint8_t)out;
            s->incoming = distant ? far : any;
            s->fading_out = true;
            return true;
        }
    }
    return false;
}
void md_stars_tick(md_stars *s, const md_rgb_geometry *g, uint32_t delta) {
    if (!s->count || !delta)
        return;
    for (unsigned transitions = 0; transitions < 8; transitions++) {
        unsigned duration = s->fading_out ? FADE_MS : s->hold_ms;
        unsigned left = duration - s->elapsed;
        if (delta < left) {
            s->elapsed = (uint16_t)(s->elapsed + delta);
            return;
        }
        delta -= left;
        s->elapsed = 0;
        if (s->fading_out) {
            s->slots[s->outgoing] = s->incoming;
            s->hues[s->outgoing] = (uint16_t)(random_next(s) % 360u);
            s->last_added = s->incoming;
            s->fading_out = false;
            s->outgoing = NONE;
            s->incoming = NONE;
        } else {
            s->initial = false;
            if (s->stationary) {
                s->elapsed = FADE_MS;
                return;
            }
            if (!begin_move(s, g)) {
                if (s->spacing > 135) {
                    s->spacing = 135;
                    neighbors(s,g);
                    (void)begin_move(s, g);
                }
                if (!s->fading_out) {
                    s->stationary = true;
                    s->elapsed = FADE_MS;
                    return;
                }
            }
        }
        if (!delta)
            return;
    }
    s->time_coalesced = delta != 0;
}
uint8_t md_stars_level(const md_stars *s, uint8_t slot, uint16_t *hue) {
    if (hue)
        *hue = 0;
    for (unsigned i = 0; i < s->count; i++)
        if (s->slots[i] == slot) {
            if (hue)
                *hue = s->hues[i];
            if (s->fading_out && i == s->outgoing)
                return (uint8_t)(255u - md_rgb_ease(s->elapsed, FADE_MS));
            if (!s->fading_out && (s->initial || slot == s->last_added))
                return md_rgb_ease(s->elapsed, FADE_MS);
            return 255;
        }
    return 0;
}
