"""Generate the KD87A cross geometry, packed distance corrections and pulse curve."""

import argparse
import math
from pathlib import Path
import re


ROOT = Path(__file__).resolve().parents[1]
HALF_PITCH = 95


def board_points():
    source = (ROOT / "src/rgb/kd_board_data.c").read_text(encoding="utf-8")
    table = re.search(r"\.points\s*=\s*\{(.*?)\}\s*,\s*\.map_id", source, re.S)
    if table is None:
        raise ValueError("Missing KD87A LED geometry")
    pairs = re.findall(r"\{\s*(\d+)\s*,\s*(\d+)\s*\}", table.group(1))
    if len(pairs) != 85:
        raise ValueError("Expected 85 KD87A LED positions")
    return [(int(x), int(y)) for x, y in pairs]


def cross_tables(points):
    bounds = [0] + [i for i in range(1, len(points)) if points[i][1] != points[i - 1][1]] + [len(points)]
    arms = []
    for source, (x, y) in enumerate(points):
        covered = []
        for start, end in zip(bounds, bounds[1:]):
            if start <= source < end:
                covered.extend(range(start, end))
                continue
            hits = [i for i in range(start, end) if abs(x - points[i][0]) <= HALF_PITCH]
            if len(hits) > 1:
                raise ValueError("Multiple cross targets on a remote row")
            arms.append(hits[0] if hits else 255)
            covered.extend(hits)
        expected = [i for i, (xx, yy) in enumerate(points)
                    if abs(x - xx) <= HALF_PITCH or abs(y - yy) <= HALF_PITCH]
        if covered != expected:
            raise ValueError(f"Incomplete cross coverage at slot {source}")
    return bounds, arms


def packed_distances(points):
    corrections = []
    for i, (x, y) in enumerate(points):
        for xx, yy in points[i + 1:]:
            hi, lo = sorted((abs(x - xx), abs(y - yy)), reverse=True)
            distance = (math.isqrt(hi * hi + lo * lo) + 8) >> 4
            estimate = (hi - (hi >> 4) + ((lo * 5) >> 4) + 8) >> 4
            correction = distance - estimate
            if distance > 216 or not 0 <= correction <= 15:
                raise ValueError("KD87A distance exceeds the packed table limits")
            corrections.append(correction)
    return [lo | (hi << 4) for lo, hi in zip(corrections[::2], corrections[1::2], strict=True)]


def pulse_curve():
    pulse = []
    for age in range(181):
        # Integer smoothstep with a 32 ms attack and 148 ms release.
        n, span = (age, 32) if age <= 32 else (180 - age, 148)
        numerator = 255 * n * n * (3 * span - 2 * n)
        denominator = span ** 3
        pulse.append((numerator + denominator // 2) // denominator)
    return pulse


def array(name, values):
    rows = [", ".join(map(str, values[i:i + 24])) for i in range(0, len(values), 24)]
    return f"static const uint8_t {name}[{len(values)}] = {{\n    " + ",\n    ".join(rows) + "\n};\n"


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--output", type=Path, default=ROOT / "build/reactive_distances.h",
                     help="output header (default: build/reactive_distances.h)")
    output = cli.parse_args().output
    points = board_points()
    bounds, arms = cross_tables(points)
    header = ("/* Exact distance corrections, two per byte in the off-diagonal triangle. */\n"
              f"#define REACTIVE_CROSS_HALF_PITCH {HALF_PITCH}u\n"
              + array("reactive_distances", packed_distances(points)) + array("reactive_pulse", pulse_curve())
              + array("cross_row_bounds", bounds) + array("cross_remote_slots", arms))
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(header.encode("ascii"))


if __name__ == "__main__":
    main()
