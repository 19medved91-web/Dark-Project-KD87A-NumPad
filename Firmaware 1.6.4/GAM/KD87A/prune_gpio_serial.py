"""Erase the audited dormant GPIO transport and alternate sleep path."""

import re

from prune_keyed_glyphs import _rows
from prune_stock_leftovers import KEEP_RANGES, verify_no_references


RANGES = (
    (0x08C2, 0x09B8), (0x0CAC, 0x0D24), (0x56E4, 0x5842), (0x584A, 0x5ADE),
    (0x5B0C, 0x5EFE), (0x5F40, 0x605A), (0x609E, 0x616E),
    (0x0ADC, 0x0B04), (0x0B08, 0x0B10), (0x0D44, 0x0D50), (0x5842, 0x584A),
    (0x5AE0, 0x5B0C), (0x5F00, 0x5F40), (0x6174, 0x6188), (0x618C, 0x6190),
    (0x13598, 0x135EA),
)
SERVICE_RANGES = ((0x5EFE, 0x5F00), (0x605A, 0x609E), (0x6170, 0x6174), (0x6188, 0x618C))


def prune_gpio_serial(image, parent, require, replace, redirects, sources, thumb_bl):
    audit = next(row for row in _rows("REMOVAL_CANDIDATES.csv") if row["candidate"] == "C01")
    ranges = tuple(tuple(int(value, 16) for value in interval.split(".."))
                   for field in ("code_ranges_exclusive", "data_ranges_exclusive")
                   for interval in audit[field].split(";"))
    require(ranges == RANGES, "Dormant GPIO intervals differ from the stock audit")

    # The two periodic calls only update counters owned by the erased GPIO
    # transport. The surrounding tick still handles other devices and input.
    for site, target in ((0x4D4, 0x607E), (0x4D8, 0x605A)):
        require(image[site:site + 4] == thumb_bl(site, target), f"GPIO periodic call differs at {site:#x}")
        replace(site, b"\x00\xBF" * 2, "Skip periodic counters for the removed GPIO transport")
        redirects[site] = {site + 4}

    removed_ranges = RANGES + SERVICE_RANGES
    for start, end in removed_ranges:
        require(not any(start < last and first < end for first, last in KEEP_RANGES),
                f"Dormant GPIO overlaps a protected region at {start:#x}")
        require(image[start:end] == parent[start:end], f"Dormant GPIO body differs at {start:#x}")

    verify_no_references(image, removed_ranges, redirects)
    for source in sources:
        for literal in re.findall(r"\b0x[0-9a-f]+", source.read_text(encoding="utf-8-sig"), re.I):
            address = int(literal, 16)
            require(not any(start <= address < end for start, end in removed_ranges),
                    f"Adapter {source.name} has a value in the dormant GPIO range: {literal}")

    removed = sum(byte != 0xFF for start, end in removed_ranges for byte in image[start:end])
    for start, end in removed_ranges:
        replace(start, b"\xFF" * (end - start), "Erase dormant GPIO serial or alternate sleep (C01)")
    return {
        "group": "C01",
        "ranges": [[hex(start), hex(end)] for start, end in removed_ranges],
        "erased_non_ff_bytes": removed,
        "removed_periodic_calls": ["0x4d4", "0x4d8"],
        "scope": "Supported stock paths; arbitrary malformed legacy macro pointers are outside the proof",
    }
