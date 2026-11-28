"""Erase detached stock blocks after their original callers are gone."""

import re

from prune_keyed_glyphs import _rows
from prune_stock_leftovers import KEEP_RANGES, verify_no_references


AUDITED_GROUPS = {
    "C08": (
        (0x0A0C, 0x0A1A), (0x0E94, 0x0EC2), (0x42BA, 0x42CC), (0x42D4, 0x430E),
        (0x6D30, 0x6D68), (0x7F5A, 0x7F6E), (0x8E32, 0x8E6A), (0x1250C, 0x12544),
        (0x0B18, 0x0B1C), (0x42CC, 0x42D4), (0x6F0C, 0x6F10),
    ),
    "C12": (
        (0x0644, 0x0648), (0x3D68, 0x3D6A), (0x4A98, 0x4A9C), (0x4C1E, 0x4C20),
        (0x69DE, 0x69E2), (0xDD84, 0xDD86), (0xFD06, 0xFD08), (0x10026, 0x10028),
        (0x103E2, 0x103E4), (0x10AB2, 0x10AB4), (0x1168A, 0x1168C), (0x11A7A, 0x11A7C),
        (0x128B2, 0x128B6), (0x12E72, 0x12E74),
    ),
    "C13": (
        (0x6F20, 0x6F4C), (0x6F9E, 0x6FAA), (0x6FD0, 0x6FD6), (0x6FF8, 0x6FFA),
        (0x12DF4, 0x12E12), (0x12E74, 0x12E92),
    ),
    "C14": ((0x12CC, 0x130E), (0x1322, 0x1358), (0x1400, 0x1408)),
}
MATRIX_KEEP_RANGES = ((0x42B8, 0x42BA), (0x430E, 0x4358))
USB_FIFO_KEEP_RANGES = (
    (0x1088, 0x12CC), (0x130E, 0x1322), (0x1358, 0x1400), (0x1408, 0x1574), (0x1578, 0x190A),
)
DETACHED_BODIES = {
    "stock_matrix_rows": ((0x427C, 0x42B8),),
    "stock_fn_lcd": ((0x0538, 0x054C), (0x2D7E, 0x2DBA), (0x3A3C, 0x3A82), (0x3ADC, 0x3B12)),
    "retired_tick_padding": ((0x04D6, 0x04E0), (0x09C6, 0x09D4)),
}


def prune_detached_stock(image, parent, require, replace, branch, redirects, sources):
    for row in _rows("REMOVAL_CANDIDATES.csv"):
        name = row["candidate"]
        if name not in AUDITED_GROUPS:
            continue
        intervals = tuple(tuple(int(value, 16) for value in item.split(".."))
                          for field in ("code_ranges_exclusive", "data_ranges_exclusive")
                          for item in row[field].split(";") if item)
        require(intervals == AUDITED_GROUPS[name], f"{name} differs from the stock audit")

    for address, expected in (
        (0x0536, "09e0"), (0x2D7C, "1de0"), (0x3A3A, "23e0"), (0x3A82, "f0bd"),
        (0x3ADA, "1ae0"), (0x427A, "1de0"), (0x42B8, "10bd"),
        (0x42C8, "04f03efe0604080e13181d07"),
    ):
        value = bytes.fromhex(expected)
        require(image[address:address + len(value)] == parent[address:address + len(value)] == value,
                f"Detached stock entry or shared tail differs at {address:#x}")

    # Replace the padding left by retired periodic calls with one branch.
    for start, end in ((0x04D4, 0x04E0), (0x09C4, 0x09D4)):
        nops = b"\x00\xBF" * ((end - start) // 2)
        require(image[start:end] == parent[start:end] == nops, f"Retired tick padding differs at {start:#x}")
        branch(start, end, "Skip padding left by retired periodic calls")
    require(image[0x04BA:0x04BC] == parent[0x04BA:0x04BC] == bytes.fromhex("0fe0"),
            "Stock alternate periodic path differs")
    branch(0x04BA, 0x04E0, "Keep the alternate periodic path on the same continuation")

    groups = {**AUDITED_GROUPS, **DETACHED_BODIES}
    ranges = tuple(span for group in groups.values() for span in group)
    protected = tuple(span for span in KEEP_RANGES if span not in ((0x427C, 0x4358), (0x1088, 0x190A)))
    protected += MATRIX_KEEP_RANGES + USB_FIFO_KEEP_RANGES
    for start, end in ranges:
        require(not any(start < last and first < end for first, last in protected),
                f"Detached stock block overlaps a protected range at {start:#x}")
        require(image[start:end] == parent[start:end], f"Detached stock body differs at {start:#x}")

    verify_no_references(image, ranges, redirects)
    for source in sources:
        for literal in re.findall(r"\b0x[0-9a-f]+", source.read_text(encoding="utf-8-sig"), re.I):
            address = int(literal, 16)
            require(not any(start <= address < end for start, end in ranges),
                    f"Adapter {source.name} has a value in a detached stock range: {literal}")

    records = {}
    for name, intervals in groups.items():
        records[name] = {
            "ranges": [[hex(start), hex(end)] for start, end in intervals],
            "erased_non_ff_bytes": sum(byte != 0xFF for start, end in intervals for byte in image[start:end]),
        }
        for start, end in intervals:
            replace(start, b"\xFF" * (end - start), f"Erase detached stock block {name}")
    return records
