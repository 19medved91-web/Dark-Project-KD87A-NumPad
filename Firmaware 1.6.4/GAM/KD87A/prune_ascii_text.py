"""Remove disconnected stock ASCII rendering after the C04 glyph cleanup."""

import json

from prune_display import AUDIT
from prune_keyed_glyphs import CODE_BYTES, RANGES as KEYED_RANGES, _check_parent_prefix, _rows


INSTRUCTION_RANGES = ((0xFA66, 0xFC28), (0xFC48, 0xFE6A))
LITERAL_RANGES = ((0xFC30, 0xFC48), (0xFEBC, 0xFED4))
FONT_RANGE = (0x1421C, 0x17E80)
RANGES = INSTRUCTION_RANGES + LITERAL_RANGES + (FONT_RANGE,)
ASCII_TABLES = (
    (0x1421C, 0x14690), (0x14690, 0x14C80), (0x14C80, 0x150B8),
    (0x150B8, 0x154F0), (0x154F0, 0x166C0), (0x166C0, 0x17E80),
)


def _contains(address):
    return any(start <= address < end for start, end in RANGES)


def _overlaps(address, width):
    return any(address < end and start < address + width for start, end in RANGES)


def _verify_prefix_after_keyed(image, redirects, parent_code):
    # Compare the untouched parent prefix after explicitly accounting for the
    # six already approved C04 intervals. All other bytes receive the same
    # baseline/BL/BCD checks as the preceding cleanup pass.
    canonical = bytearray(image[:CODE_BYTES])
    for start, end in KEYED_RANGES:
        if canonical[start:end] != b"\xFF" * (end - start):
            raise ValueError("ASCII cleanup requires the completed C04 pass")
        canonical[start:end] = parent_code[start:end]
    _check_parent_prefix(canonical, redirects, parent_code)
    for site, targets in redirects.items():
        if _contains(site) or any(_contains(target & ~1) for target in targets):
            raise ValueError(f"Patched control edge touches old ASCII text at {site:#x}")


def _verify_stock_inputs(image):
    def retained(site):
        # FFFF is an erased halfword. The preceding prefix guard pins all
        # other native opcodes apart from explicitly modelled BL relocation.
        return not _contains(site) and image[site:site + 2] != b"\xFF\xFF"

    tables = tuple((int(row["start"], 16), int(row["end_exclusive"], 16))
                   for row in _rows("FONT_TABLES.csv") if row["consumer"] == "0xfa66;0xfb98")
    if tables != ASCII_TABLES:
        raise ValueError("ASCII font ownership or bounds differ from the stock audit")

    graph = json.loads((AUDIT / "evidence/STATIC_GRAPH.json").read_text(encoding="utf-8"))
    incoming = {(site, destination) for _, site, destination, _ in graph["edges"]
                if not _contains(site) and _contains(destination & ~1)}
    if len(incoming) != 29:
        raise ValueError("Stock ASCII caller inventory changed")
    for site, destination in incoming:
        if image[site:site + 4] != b"\xFF" * 4:
            raise ValueError(f"Stock caller {site:#x} still reaches old ASCII text {destination:#x}")
    for row in _rows("SWITCH_CASES.csv"):
        if retained(int(row["call_site"], 16)) and _contains(int(row["thumb_target"], 16) & ~1):
            raise ValueError("Retained switch case into old ASCII text")
    for row in _rows("VECTORS.csv"):
        if row["entry"] and _contains(int(row["entry"], 16) & ~1):
            raise ValueError("Stock vector into old ASCII text")
    pointer_classes = ("PC_LITERAL", "VECTOR_TABLE", "SCATTER_TABLE", "SWITCH_TABLE")
    for row in _rows("ENTRY_POINTER_MATCHES.csv"):
        if (_contains(int(row["entry"], 16)) and not _contains(int(row["offset"], 16)) and
                any(kind in row["classes"] for kind in pointer_classes)):
            raise ValueError(f"Typed pointer into old ASCII text at {row['offset']}")

    for row in _rows("FLASH_DATA_REFERENCES.csv"):
        site = int(row["site"], 16)
        if retained(site) and _contains(int(row["value_or_pointer"], 16)):
            raise ValueError(f"Retained ADR or literal reference into old ASCII text from {site:#x}")
    for row in _rows("MEMORY_OPERANDS.csv"):
        if not row["address"] or not row["width"]:
            continue
        site = int(row["instruction"], 16)
        if retained(site) and _overlaps(int(row["address"], 16), int(row["width"])):
            raise ValueError(f"Retained fixed-width reference into old ASCII text from {site:#x}")
    for address, readers in graph["literal_references"].items():
        if _overlaps(int(address, 16), 4) and any(retained(reader) for reader in readers):
            raise ValueError(f"Retained shared PC literal in old ASCII text at {address}")


def prune_ascii_text(image, redirects, replace, parent_code):
    """Verify and erase only the old text renderers, literals and six ASCII tables."""
    _verify_prefix_after_keyed(image, redirects, parent_code)
    _verify_stock_inputs(image)
    # F50A and FA28 are shared return tails outside these intervals. Also keep
    # the F7EC literal, FE6A graphics entry, common LCD primitives and RTC.
    non_ff = sum(byte != 0xFF for start, end in RANGES for byte in image[start:end])
    for start, end in RANGES:
        replace(start, b"\xFF" * (end - start), "Remove disconnected stock ASCII text code or data")
    return {
        "instruction_bytes": sum(end - start for start, end in INSTRUCTION_RANGES),
        "literal_bytes": sum(end - start for start, end in LITERAL_RANGES),
        "resource_bytes": FONT_RANGE[1] - FONT_RANGE[0],
        "total_bytes": sum(end - start for start, end in RANGES),
        "removed_non_ff_bytes": non_ff,
        "ranges": [[hex(start), hex(end)] for start, end in RANGES],
    }
