"""Remove the isolated, audited stock C04 keyed glyph renderer and masks."""

import csv
import hashlib
import json
import struct

from prune_display import AUDIT


PARENT_CODE_SHA256 = "0df9df30dacfe6f5550d9963b12db3941deaa4c68b74b78f5efce9dd1dbf6ace"
CODE_BYTES = 0x37C00
STOCK_PREFIX_END = 0x19400
EXTENSION_END = 0x24C00
BCD_DEVICE_ADDRESS = 0x7FF8
KEYED_ENTRIES = (0xF600, 0xF6F8, 0xF7FC, 0xF8F2, 0xF9E8)
INSTRUCTION_RANGES = ((0xF600, 0xF7EA), (0xF7F8, 0xFA28), (0xFA2A, 0xFA66))
LITERAL_RANGES = ((0xF7F0, 0xF7F8), (0xFC28, 0xFC30))
FONT_RANGE = (0x17E80, 0x19358)
RANGES = INSTRUCTION_RANGES + LITERAL_RANGES + (FONT_RANGE,)


def _rows(name):
    with (AUDIT / "tables" / name).open(encoding="utf-8-sig", newline="") as handle:
        yield from csv.DictReader(handle)


def _inside(address):
    return any(start <= address < end for start, end in RANGES)


def _overlaps(address, width):
    return any(address < end and start < address + width for start, end in RANGES)


def _bl_target(code, address):
    high, low = struct.unpack_from("<HH", code, address)
    if high & 0xF800 != 0xF000 or low & 0xD000 != 0xD000:
        return None
    sign = (high >> 10) & 1
    i1 = 1 ^ ((low >> 13) & 1) ^ sign
    i2 = 1 ^ ((low >> 11) & 1) ^ sign
    delta = (sign << 24) | (i1 << 23) | (i2 << 22) | ((high & 0x3FF) << 12) | ((low & 0x7FF) << 1)
    if sign:
        delta -= 1 << 25
    return address + 4 + delta


def _check_parent_prefix(image, redirects, parent_code):
    if len(parent_code) != CODE_BYTES or hashlib.sha256(parent_code).hexdigest() != PARENT_CODE_SHA256:
        raise ValueError("Wrong beta_0.0.27 MCU code checkpoint for C04 cleanup")
    if len(image) < CODE_BYTES:
        raise ValueError("Incomplete image for C04 cleanup")

    # The preceding cleanup passes must reproduce the parent native prefix.
    # Only registered stock-to-extension call relocations and the original
    # stock bcdDevice before its final version patch may differ at this stage.
    expected = bytearray(parent_code[:STOCK_PREFIX_END])
    if image[BCD_DEVICE_ADDRESS:BCD_DEVICE_ADDRESS + 2] == b"\x02\x01":
        expected[BCD_DEVICE_ADDRESS:BCD_DEVICE_ADDRESS + 2] = b"\x02\x01"
    for site, targets in redirects.items():
        if _inside(site) or any(_inside(target & ~1) for target in targets):
            raise ValueError(f"Patched control edge touches C04 at {site:#x}")
        if not 0 <= site <= STOCK_PREFIX_END - 4:
            continue
        if image[site:site + 4] == parent_code[site:site + 4]:
            continue
        old_target = _bl_target(parent_code, site)
        new_target = _bl_target(image, site)
        if (old_target is not None and new_target is not None and
                STOCK_PREFIX_END <= old_target < EXTENSION_END and
                STOCK_PREFIX_END <= new_target < EXTENSION_END):
            expected[site:site + 4] = image[site:site + 4]
    if image[:STOCK_PREFIX_END] != expected:
        address = next(i for i, (actual, prior) in enumerate(zip(image, expected)) if actual != prior)
        raise ValueError(f"Native prefix changed outside C04 proof at {address:#x}")


def _check_audit():
    matches = [row for row in _rows("REMOVAL_CANDIDATES.csv") if row["candidate"] == "C04"]
    if len(matches) != 1:
        raise ValueError("Missing unique C04 audit record")
    record = matches[0]

    def ranges(field):
        return tuple(tuple(int(value, 16) for value in interval.split(".."))
                     for interval in record[field].split(";"))

    if (tuple(int(value, 16) for value in record["entries"].split(";")) != KEYED_ENTRIES or
            ranges("code_ranges_exclusive") != INSTRUCTION_RANGES or
            ranges("data_ranges_exclusive") != LITERAL_RANGES + (FONT_RANGE,)):
        raise ValueError("C04 entry or interval boundaries differ from the stock audit")

    graph = json.loads((AUDIT / "evidence/STATIC_GRAPH.json").read_text(encoding="utf-8"))
    for _, site, destination, _ in graph["edges"]:
        if not _inside(site) and _inside(destination & ~1):
            raise ValueError(f"Stock control edge into C04 from {site:#x}")
    for row in _rows("SWITCH_CASES.csv"):
        if not _inside(int(row["call_site"], 16)) and _inside(int(row["thumb_target"], 16) & ~1):
            raise ValueError("Stock switch edge into C04")
    for row in _rows("VECTORS.csv"):
        if row["entry"] and _inside(int(row["entry"], 16) & ~1):
            raise ValueError("Stock vector into C04")
    pointer_classes = ("PC_LITERAL", "VECTOR_TABLE", "SCATTER_TABLE", "SWITCH_TABLE")
    for row in _rows("ENTRY_POINTER_MATCHES.csv"):
        if (_inside(int(row["entry"], 16)) and not _inside(int(row["offset"], 16)) and
                any(kind in row["classes"] for kind in pointer_classes)):
            raise ValueError(f"Retained typed pointer into C04 at {row['offset']}")

    for row in _rows("FLASH_DATA_REFERENCES.csv"):
        site = int(row["site"], 16)
        if not _inside(site) and _inside(int(row["value_or_pointer"], 16)):
            raise ValueError(f"Retained ADR or literal reference into C04 from {site:#x}")
    for row in _rows("MEMORY_OPERANDS.csv"):
        if not row["address"] or not row["width"]:
            continue
        site = int(row["instruction"], 16)
        if not _inside(site) and _overlaps(int(row["address"], 16), int(row["width"])):
            raise ValueError(f"Retained fixed-width memory reference into C04 from {site:#x}")
    for address, readers in graph["literal_references"].items():
        if _overlaps(int(address, 16), 4) and any(not _inside(reader) for reader in readers):
            raise ValueError(f"Shared PC literal in C04 at {address}")


def prune_keyed_glyphs(image, redirects, replace, parent_code):
    """Verify C04 against the frozen parent, then fill its six ranges with FF."""
    _check_parent_prefix(image, redirects, parent_code)
    _check_audit()
    # Leave ASCII, scatter and shared tails F50A/FA28 in the native prefix.
    # The ordinary ASCII glyph footprint ends before FONT_RANGE. Unbounded
    # addresses from malformed legacy macro/vendor records are outside the
    # static audit's supported address contracts, as in the preceding cleanup.
    non_ff = sum(byte != 0xFF for start, end in RANGES for byte in image[start:end])
    for start, end in RANGES:
        replace(start, b"\xFF" * (end - start), "Remove isolated stock C04 keyed glyph code or data")
    return {
        "stock_audit_candidate": "C04",
        "instruction_bytes": sum(end - start for start, end in INSTRUCTION_RANGES),
        "literal_bytes": sum(end - start for start, end in LITERAL_RANGES),
        "resource_bytes": FONT_RANGE[1] - FONT_RANGE[0],
        "total_bytes": sum(end - start for start, end in RANGES),
        "removed_non_ff_bytes": non_ff,
        "ranges": [[hex(start), hex(end)] for start, end in RANGES],
        "parent_code_sha256": PARENT_CODE_SHA256,
    }
