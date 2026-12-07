"""Build inputs for the existing MEDVED renderer and its audited KD board data."""

from pathlib import Path
import re
import math


ROOT = Path(__file__).resolve().parent
ENGINE = (
    ROOT.parents[2] / "Разработка прошивок Codex" / "KD" /
    "Актуальная разработка" / "MEDVED_KD87A_NEW"
)
RGB_ENGINE_INCLUDES = (ENGINE / "core" / "include", ENGINE / "include")
RGB_ENGINE_SOURCES = tuple(
    ENGINE / "core" / "src" / (name + ".c")
    for name in (
        "basic_effects", "codec", "effects", "lifecycle", "radar", "rgb_angle",
        "rgb_curve", "rgb_geometry", "rgb_paths", "ripple", "snake", "spatial_cells", "stars", "lamp_array",
    )
) + (
    ENGINE / "src" / "kd_board_data.c",
    ENGINE / "src" / "kd_lamp_data.c",
    ENGINE / "src" / "kd_runtime_support.c",
    ENGINE / "hal" / "kd_runtime_abi.S",
    ROOT / "source" / "reactive_patterns.c",
)


def _replace_once(text: str, old: str, new: str, source: Path) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"RGB optimization anchor changed in {source.name}")
    return text.replace(old, new, 1)


def make_reactive_tables(output: Path) -> None:
    """Immutable geometry/pulse lookup: no runtime square roots or new SRAM."""
    source = ENGINE / "src" / "kd_board_data.c"
    text = source.read_text(encoding="utf-8")
    match = re.search(r"\.points=\{(.*?)\},\s*\.map_id", text, re.S)
    if match is None:
        raise SystemExit("Missing authorised KD reactive geometry")
    points = [tuple(map(int, pair)) for pair in re.findall(r"\{(\d+),(\d+)\}", match.group(1))]
    if len(points) != 85:
        raise SystemExit("KD reactive table requires the exact85-point geometry")
    distances = []
    for first, (x, y) in enumerate(points):
        for xx, yy in points[first + 1:]:
            distance = (math.isqrt((x - xx) ** 2 + (y - yy) ** 2) + 8) // 16
            if distance > 255:
                raise SystemExit("KD reactive distance exceeds byte lookup")
            distances.append(distance)
    # Each half-open range contains consecutive LED indices reached by the cross.
    cross_bounds = []
    cross_offsets = [0]
    for x, y in points:
        targets = [i for i, (xx, yy) in enumerate(points)
                   if abs(x - xx) <= 95 or abs(y - yy) <= 95]
        start = previous = targets[0]
        for i in targets[1:]:
            if i != previous + 1:
                cross_bounds.extend((start, previous + 1))
                start = i
            previous = i
        cross_bounds.extend((start, previous + 1))
        cross_offsets.append(len(cross_bounds))
    pulse = []
    for age in range(181):
        # Integer round(255*smoothstep(t)):32ms attack,148ms release.
        n, span = (age, 32) if age <= 32 else (180 - age, 148)
        numerator = 255 * n * n * (3 * span - 2 * n)
        denominator = span ** 3
        pulse.append((numerator + denominator // 2) // denominator)
    def array(name, values, element_type="uint8_t"):
        rows = [", ".join(map(str, values[i:i + 24])) for i in range(0, len(values), 24)]
        return f"static const {element_type} {name}[{len(values)}] = {{\n    " + ",\n    ".join(rows) + "\n};\n"
    (output / "reactive_distances.h").write_text(
        "/* Generated from authorised KD coordinates; symmetric off-diagonal triangle. */\n" +
        f"enum {{ REACTIVE_MAX_DISTANCE = {max(distances)} }};\n" +
        array("reactive_distances", distances) + array("reactive_pulse", pulse) +
        array("reactive_cross_bounds", cross_bounds) +
        array("reactive_cross_offsets", cross_offsets, "uint16_t"), encoding="ascii")


def prepare_rgb_sources(output: Path) -> tuple[Path, ...]:
    """Derive bounded adapters while preserving the recorded original inputs."""
    make_reactive_tables(output)
    compiled = []
    for source in RGB_ENGINE_SOURCES:
        if source.name not in ("effects.c", "basic_effects.c", "lamp_array.c", "lifecycle.c", "stars.c", "codec.c"):
            compiled.append(source)
            continue

        text = source.read_text(encoding="utf-8")
        if source.name == "stars.c":
            edits = (
                (
                    '#include "medved_stars.h"',
                    '#include "medved_stars.h"\n#include <stddef.h>',
                ),
                (
                    """static unsigned pitch(const md_stars *s, const md_rgb_geometry *g) {
    uint32_t nearest[MD_RGB_POINTS];""",
                    """enum {
    NEAREST_PADDING = (_Alignof(uint32_t) - offsetof(md_stars, nearby) % _Alignof(uint32_t)) %
                      _Alignof(uint32_t)
};
_Static_assert(sizeof(((md_stars *)0)->nearby) >= NEAREST_PADDING + MD_RGB_POINTS * sizeof(uint32_t) &&
               _Alignof(md_stars) >= _Alignof(uint32_t),
               "Stars scratch must fit the aligned neighborhood cache");
static unsigned pitch(md_stars *s, const md_rgb_geometry *g) {
    // Start calculates pitch before neighbors() fills the whole cache.
    // Fixed-size copies preserve the byte array's type and compile to words.
    uint8_t *const nearest = __builtin_assume_aligned(s->nearby + NEAREST_PADDING, _Alignof(uint32_t));""",
                ),
                (
                    """                while (at && nearest[at - 1u] > best) {
                    nearest[at] = nearest[at - 1u];
                    at--;
                }
                nearest[at] = best;""",
                    """                while (at != 0) {
                    uint32_t previous;
                    __builtin_memcpy(&previous, nearest + (at - 1u) * sizeof(previous), sizeof(previous));
                    if (previous <= best) break;
                    __builtin_memcpy(nearest + at * sizeof(previous), &previous, sizeof(previous));
                    --at;
                }
                __builtin_memcpy(nearest + at * sizeof(best), &best, sizeof(best));""",
                ),
                (
                    "    return n ? root(nearest[n / 2u]) : 1u;",
                    """    if (n == 0) return 1u;
    uint32_t middle;
    __builtin_memcpy(&middle, nearest + (n / 2u) * sizeof(middle), sizeof(middle));
    return root(middle);""",
                ),
            )
        elif source.name == "lifecycle.c":
            edits = (
                (
                    '#include "medved.h"',
                    '#include "medved.h"\n'
                    'extern uint32_t beta_rgb_profile_delta(unsigned profile,uint32_t elapsed);\n'
                    'extern void beta_rgb_reaction_reset(md_profile *);\n'
                    'extern void beta_rgb_reaction_tick(md_profile *,uint32_t);\n'
                    'extern void beta_rgb_reaction_key(md_device *,uint8_t);',
                ),
                (
                    """    uint32_t delta = now - d->last_tick;
    d->last_tick = now;
    if(!delta)return; /* No elapsed time: avoid255 sets of software divisions per scan column. */""",
                    """    const uint32_t elapsed = now - d->last_tick;
    d->last_tick = now;
    if(!elapsed)return;""",
                ),
                (
                    """        md_profile *p = &d->profiles[profile];
        if (!p->paused) {""",
                    """        md_profile *p = &d->profiles[profile];
        const uint32_t delta = beta_rgb_profile_delta(profile,elapsed);
        if (!delta) continue;
        beta_rgb_reaction_tick(p, delta);
        if (!p->paused) {""",
                ),
                (
                    """            uint32_t period = md_rgb_period(p->keys[i].effect,p->keys[i].speed);
            if (!p->paused)
                p->phase[i] = md_rgb_phase_step(p->phase[i],delta,(uint16_t)period);""",
                    """            // Only these basic animations consume the per-key phase.
            // Other engines and reaction ages retain their existing ticks.
            const uint8_t effect = p->keys[i].effect;
            if (!p->paused && (effect == 1 || effect == 4 || effect == 5)) {
                const uint16_t period = md_rgb_period(effect,p->keys[i].speed);
                p->phase[i] = md_rgb_phase_step(p->phase[i],delta,period);
            }""",
                ),
                (
                    """            if (delta >= 720u - p->hit_age[i])
                p->hit_age[i] = 720;
            else
                p->hit_age[i] = (uint16_t)(p->hit_age[i] + delta);""",
                    "",
                ),
                (
                    """            if (delta >= 720u - p->overlay_age[i])
                p->overlay_age[i] = 720;
            else
                p->overlay_age[i] = (uint16_t)(p->overlay_age[i] + delta);""",
                    "",
                ),
                (
                    "    bool rebuild_radar = !p->revision, rebuild_snake = !p->revision;",
                    "    bool rebuild_radar = !p->revision, rebuild_snake = !p->revision;\n"
                    "    bool reset_reactions = !p->revision;",
                ),
                (
                    "            p->hit_age[i] = 720;",
                    "            reset_reactions |= p->keys[i].effect == 3 || next.effect == 3;",
                ),
                (
                    """        if (fresh || (p->keys[i].options & 24u) != (next.options & 24u) ||
            p->keys[i].overlay_brightness != next.overlay_brightness ||
            p->keys[i].overlay.r != next.overlay.r || p->keys[i].overlay.g != next.overlay.g ||
            p->keys[i].overlay.b != next.overlay.b)
            p->overlay_age[i] = 720;
        if (fresh)
            p->hit_hue[i] = p->overlay_hue[i] = 0;
        p->keys[i] = next;
    }
    render_layout""",
                    """        const md_key_config *previous = &p->keys[i];
        if (((previous->options | next.options) & 8u) &&
            ((previous->options & 121u) != (next.options & 121u) ||
             previous->overlay_brightness != next.overlay_brightness ||
             previous->overlay.r != next.overlay.r || previous->overlay.g != next.overlay.g ||
             previous->overlay.b != next.overlay.b))
            reset_reactions = true;
        if (next.effect == 3 && ((previous->options ^ next.options) & 5u))
            reset_reactions = true;
        p->keys[i] = next;
    }
    if (reset_reactions) beta_rgb_reaction_reset(p);
    render_layout""",
                ),
                (
                    """    if (key->effect == 3) {
        p->hit_age[slot] = 0;
        if (key->options & 4u) {
            p->hit_cursor = (uint16_t)((p->hit_cursor + 13751u) % 36000u);
            p->hit_hue[slot] = p->hit_cursor;
        }
    }
    if (key->options & 8u) {
        p->overlay_age[slot] = 0;
        if (key->options & 16u) {
            p->overlay_cursor = (uint16_t)((p->overlay_cursor + 13751u) % 36000u);
            p->overlay_hue[slot] = p->overlay_cursor;
        }
    }""",
                    "    beta_rgb_reaction_key(d, slot);",
                ),
            )
        elif source.name == "codec.c":
            edits = (
                ("k->options > 31", "k->options > 95"),
                (
                    """    for (unsigned i = 0; i < count; i++) {
        md_result result = md_config_validate_bytes(b + 8 + i * MD_CONFIG_BYTES);
        if (result != MD_OK)
            return result;
    }
    return MD_OK;
}""",
                    """    unsigned overlay_mode = UINT32_MAX;
    for (unsigned i = 0; i < count; i++) {
        const uint8_t *key = b + 8 + i * MD_CONFIG_BYTES;
        md_result result = md_config_validate_bytes(key);
        if (result != MD_OK)
            return result;
        // One interactive shape per profile. Disabled key/layer cells retain
        // their draft settings without constraining the active layer.
        if ((key[4] & 9u) == 9u) {
            const unsigned mode = key[4] & 96u;
            if (overlay_mode != UINT32_MAX && overlay_mode != mode) return MD_RANGE;
            overlay_mode = mode;
        }
    }
    return MD_OK;
}""",
                ),
            )
        elif source.name == "lamp_array.c":
            edits = (
                (
                    "unsigned id=md_get16(q+1);s->requested=(uint16_t)(id<s->config->count?id:0);s->query_serial++;return MD_OK;",
                    "unsigned id=md_get16(q+1);if(id>=s->config->count)return MD_RANGE;s->requested=(uint16_t)id;s->query_serial++;return MD_OK;",
                ),
                (
                    "for(unsigned i=id;i<=end;i++)if(!color_valid(properties(s->config,i),color))return MD_RANGE;",
                    "if(s->config->shared){if(!color_valid(s->config->shared,color))return MD_RANGE;}\n        else for(unsigned i=id;i<=end;i++)if(!color_valid(properties(s->config,i),color))return MD_RANGE;",
                ),
            )
        elif source.name == "effects.c":
            edits = (
                (
                    """    *f = (md_frame){.boot = d->boot,
                    .generation = d->generation,
                    .render_generation = d->render_generation,
                    .revision = d->profiles[d->selected].revision,
                    .target = MD_DEVICE_TARGET(d),
                    .profile = d->selected,
                    .count = MD_DEVICE_COUNT(d)};
    if (!md_device_lit(d))
        return;""",
                    """    _Static_assert(MD_DEVICE_COUNT(d) == MD_RGB_POINTS, "KD renderer must cover every lamp");
    f->boot = d->boot;
    f->generation = d->generation;
    f->render_generation = d->render_generation;
    f->revision = d->profiles[d->selected].revision;
    f->target = MD_DEVICE_TARGET(d);
    f->profile = d->selected;
    f->count = MD_DEVICE_COUNT(d);
    if (!md_device_lit(d)) {
        for (unsigned i = 0; i < MD_RGB_POINTS; ++i) f->colors[i] = (md_color){0};
        return;
    }""",
                ),
                (
                    """        if (!(k->options & 1u))
            continue;""",
                    """        if (!(k->options & 1u)) {
            f->colors[i] = (md_color){0};
            continue;
        }""",
                ),
                (
                    """static md_color scale(md_color c, unsigned n, unsigned d) {
    return (md_color){(uint8_t)((c.r * n) / d), (uint8_t)((c.g * n) / d), (uint8_t)((c.b * n) / d)};
}""",
                    """/* Exact floor(product/5), for every RGB8 channel and level 0..5.
   1639/8192 = 1/5 + 3/40960; 4/5 + 1275*3/40960 < 1. */
static inline uint8_t brightness_channel(unsigned product) {
    return (uint8_t)((product * 1639u) >> 13);
}
static md_color scale(md_color c, unsigned n) {
    return (md_color){brightness_channel(c.r * n), brightness_channel(c.g * n),
                      brightness_channel(c.b * n)};
}""",
                ),
                ("scale(base, k->brightness, MD_RGB_BRIGHTNESS_MAX)", "scale(base, k->brightness)"),
                (
                    '#include "medved.h"',
                    '#include "medved.h"\n'
                    'extern bool beta_rgb_reaction_pending(const md_profile *);\n'
                    'extern void beta_rgb_reaction_render(const md_profile *,const md_rgb_geometry *,md_color *);',
                ),
                (
                    """        if (k->effect == 3 && p->hit_age[i] < 720u) {
            md_color hit = (k->options & 4u) ? md_rgb_hsv_fine(p->hit_hue[i], 94) : k->reaction;
            hit = scale(hit, k->brightness, MD_RGB_BRIGHTNESS_MAX);
            base = md_rgb_reaction_active(base, hit, k->brightness, p->hit_age[i]);
        }
        if ((k->options & 8u) && k->overlay_brightness && p->overlay_age[i] < 720u) {
            md_color hit = (k->options & 16u) ? md_rgb_hsv_fine(p->overlay_hue[i], 94) : k->overlay;
            hit = scale(hit, k->overlay_brightness, MD_RGB_BRIGHTNESS_MAX);
            base = md_rgb_reaction_active(base, hit, k->overlay_brightness, p->overlay_age[i]);
        }
        f->colors[i] = base;
    }
}""",
                    """        f->colors[i] = base;
    }
    if (beta_rgb_reaction_pending(p)) beta_rgb_reaction_render(p, d->geometry, f->colors);
}""",
                ),
            )
        else:
            edits = (
                (
                    """static md_color scale(md_color c, unsigned value, unsigned span) {
    return (md_color){(uint8_t)((c.r * value + span / 2u) / span),
                      (uint8_t)((c.g * value + span / 2u) / span),
                      (uint8_t)((c.b * value + span / 2u) / span)};
}""",
                    """/* Exact floor(n/100) with the original rounding term.
   5243/524288 = 1/100 + 12/52428800; 99/100 + 25550*12/52428800 < 1. */
static inline uint8_t percent_channel(unsigned n) {
    return (uint8_t)((n * 5243u) >> 19);
}
static md_color scale(md_color c, unsigned value) {
    return (md_color){percent_channel(c.r * value + 50u),
                      percent_channel(c.g * value + 50u),
                      percent_channel(c.b * value + 50u)};
}""",
                ),
                ("scale(base, alpha, 100)", "scale(base, alpha)"),
                ("scale(base, 20u + 9u * k->brightness, 100)", "scale(base, 20u + 9u * k->brightness)"),
                (
                    "        phase = (phase + (spatial * span + 5000u) / 10000u) % period;",
                    """        // Normalized phase and this offset are both below period.
        phase += (spatial * span + 5000u) / 10000u;
        if (phase >= period)
            phase -= period;""",
                ),
            )
        for old, new in edits:
            text = _replace_once(text, old, new, source)
        generated = output / source.name
        generated.write_text(text, encoding="utf-8")
        compiled.append(generated)
    return tuple(compiled)


def make_rgb_bank_map(output: Path) -> None:
    text = (ENGINE / "src" / "kd_rgb_bank.c").read_text(encoding="utf-8")
    match = re.search(r"const uint8_t kd_rgb_bank_keys\[6\]\[19\]\s*=\s*\{(.*?)\};", text, re.S)
    if match is None:
        raise SystemExit("Missing approved KD RGB bank table")
    values = [int(value) for value in re.findall(r"\d+", match.group(1))]
    if len(values) != 6 * 19 or sorted(value for value in values if value != 255) != list(range(85)):
        raise SystemExit("Invalid approved KD RGB bank table")

    # The original IRQ uses a stride of 21 halfwords and loads the first 19.
    # Cross-check the inverse map against the approved stock PWM plane indices.
    indices_text = (ENGINE / "src" / "kd_pin_data.c").read_text(encoding="utf-8")
    indices_match = re.search(r"const uint8_t kd_rgb_led_indices\[85\]\s*=\s*\{(.*?)\};", indices_text, re.S)
    if indices_match is None:
        raise SystemExit("Missing approved stock PWM plane indices")
    indices = [int(value) for value in re.findall(r"\d+", indices_match.group(1))]
    inverse = [0] * 85
    for position, slot in enumerate(values):
        if slot != 255:
            bank, pin = divmod(position, 19)
            inverse[slot] = bank * 21 + pin
    if indices != inverse:
        raise SystemExit("Approved RGB bank map disagrees with stock PWM plane indices")
    output.write_text(
        "#include <stdint.h>\n\n"
        "static const uint8_t kd_rgb_pwm_index[85] = {\n    " +
        ",\n    ".join(", ".join(map(str, inverse[i:i + 17])) for i in range(0, 85, 17)) + "\n};\n",
        encoding="ascii",
    )
