"""Erase only the verified remnants of C02, C03, C05 and C11."""

import json
from pathlib import Path
import re

from prune_ascii_text import RANGES as ASCII_RANGES
from prune_display import AUDIT
from prune_keyed_glyphs import CODE_BYTES, RANGES as KEYED_RANGES, _check_parent_prefix, _rows


GROUPS = {
    "C02": ((0xEF38, 0xEF3C), (0xEF40, 0xEF4C)),
    "C03": ((0x6C00, 0x6C5C), (0x6D00, 0x6D18)),
    "C05": (
        (0x8F18, 0x8F48), (0xF3EC, 0xF3EE), (0xF400, 0xF454),
        (0xF468, 0xF50A), (0xF50E, 0xF600), (0xFE6A, 0xFEBC),
        (0x12FB4, 0x13060), (0xF7EC, 0xF7F0), (0x13060, 0x13064),
    ),
    "C11": ((0x12178, 0x121AA), (0x1224C, 0x12258)),
}
RANGES = tuple(interval for group in GROUPS.values() for interval in group)

# The parent already NOPs two FF10 calls and two frame-address stores inside
# C11. These registrations describe only fallthrough within the same isolated
# block. No other patched instruction may be removed by this pass.
C11_DETACHED_NOP_WIDTHS = {0x1217E: 4, 0x1218E: 2, 0x1219E: 4, 0x121A6: 2}

# Native protected spans from build.py plus the live paths adjacent to these
# four groups. In particular keep SPI1 init 6D18, LCD 0xEF4C/F1B6/F1DE,
# shared return F50A, arithmetic helper 12DE0 and storage entry 12260.
KEEP_RANGES = (
    (0, 0xC0), (0x840, 0x858), (0x85C, 0x860), (0x868, 0x86C),
    (0x870, 0x878), (0x87C, 0x886), (0x8B6, 0x8BA), (0x8BC, 0x8C0),
    (0x1012, 0x1048), (0x104C, 0x1084), (0x1088, 0x190A),
    (0x190E, 0x1942), (0x1946, 0x19A4), (0x19A8, 0x19AA),
    (0x19AE, 0x19D4), (0x19D8, 0x1A08), (0x1A0C, 0x1AAC),
    (0x1AB0, 0x1AE6), (0x1AE8, 0x1E38), (0x3B16, 0x3B1E),
    (0x423E, 0x4276), (0x427C, 0x4358), (0x13166, 0x132E8),
    (0x6D18, 0x6D30), (0xEF4C, 0xF3EC), (0xF3EE, 0xF400),
    (0xF454, 0xF468), (0xF50A, 0xF50E), (0xFA28, 0xFA2A),
    (0x12260, 0x12372), (0x12DE0, 0x12DF4), (CODE_BYTES, 0x40000),
)


def _contains(address):
    return any(start <= address < end for start, end in RANGES)


def _overlaps(address, width):
    return any(address < end and start < address + width for start, end in RANGES)


def _verify_prefix(image, redirects, parent_code):
    earlier = KEYED_RANGES + ASCII_RANGES
    for start, end in KEEP_RANGES + earlier:
        if _overlaps(start, end - start):
            raise ValueError(f"Stock remnant overlaps a protected interval at {start:#x}")
    canonical = bytearray(image[:CODE_BYTES])
    for start, end in earlier:
        if canonical[start:end] != b"\xFF" * (end - start):
            raise ValueError("Stock remnants require completed keyed and ASCII cleanup")
        canonical[start:end] = parent_code[start:end]
    _check_parent_prefix(canonical, redirects, parent_code)
    if not C11_DETACHED_NOP_WIDTHS.keys() <= redirects.keys():
        raise ValueError("Detached C11 registrations changed")
    for site, targets in redirects.items():
        width = C11_DETACHED_NOP_WIDTHS.get(site)
        if width is not None:
            expected = b"\x00\xBF" * (width // 2)
            if (targets != {site + width} or image[site:site + width] != expected or
                    parent_code[site:site + width] != expected):
                raise ValueError(f"Detached C11 opcode or successor changed at {site:#x}")
        elif _contains(site) or any(_contains(target & ~1) for target in targets):
            raise ValueError(f"Patched control edge touches a stock remnant at {site:#x}")


def _verify_group_bounds(image):
    records = {row["candidate"]: row for row in _rows("REMOVAL_CANDIDATES.csv")}
    for group, intervals in GROUPS.items():
        record = records[group]
        audited = set()
        for field in ("code_ranges_exclusive", "data_ranges_exclusive"):
            for interval in record[field].split(";"):
                start, end = (int(value, 16) for value in interval.split(".."))
                audited.update(range(start, end))
        selected = {address for start, end in intervals for address in range(start, end)}
        if not selected <= audited or any(image[address] != 0xFF for address in audited - selected):
            raise ValueError(f"Remaining intervals differ from the {group} audit")


def verify_no_references(image, ranges, redirects=None, replaced_readers=()):
    def contains(address):
        return any(start <= address < end for start, end in ranges)

    def overlaps(address, width):
        return any(address < end and start < address + width for start, end in ranges)

    def retained(site):
        return not contains(site) and image[site:site + 2] != b"\xFF\xFF"

    def retained_reader(site):
        return site not in replaced_readers and retained(site)

    graph = json.loads((AUDIT / "evidence/STATIC_GRAPH.json").read_text(encoding="utf-8"))
    for site, targets in (redirects or {}).items():
        if retained(site) and any(contains(target & ~1) for target in targets):
            raise ValueError(f"Replacement branch into a stock remnant from {site:#x}")
    for _, site, destination, _ in graph["edges"]:
        if retained(site) and site not in (redirects or {}) and contains(destination & ~1):
            raise ValueError(f"Retained branch into a stock remnant from {site:#x}")
    for row in _rows("SWITCH_CASES.csv"):
        if retained(int(row["call_site"], 16)) and contains(int(row["thumb_target"], 16) & ~1):
            raise ValueError("Retained switch case into a stock remnant")
    for row in _rows("VECTORS.csv"):
        if row["entry"] and contains(int(row["entry"], 16) & ~1):
            raise ValueError("Stock vector into a stock remnant")
    pointer_classes = ("PC_LITERAL", "VECTOR_TABLE", "SCATTER_TABLE", "SWITCH_TABLE")
    for row in _rows("ENTRY_POINTER_MATCHES.csv"):
        if (contains(int(row["entry"], 16)) and not contains(int(row["offset"], 16)) and
                any(kind in row["classes"] for kind in pointer_classes)):
            raise ValueError(f"Typed pointer into a stock remnant at {row['offset']}")
    for row in _rows("FLASH_DATA_REFERENCES.csv"):
        site = int(row["site"], 16)
        if retained_reader(site) and contains(int(row["value_or_pointer"], 16)):
            raise ValueError(f"Retained ADR or literal reference into a stock remnant from {site:#x}")
    for row in _rows("MEMORY_OPERANDS.csv"):
        if not row["address"] or not row["width"]:
            continue
        site = int(row["instruction"], 16)
        if retained_reader(site) and overlaps(int(row["address"], 16), int(row["width"])):
            raise ValueError(f"Retained fixed-width reference into a stock remnant from {site:#x}")
    for address, readers in graph["literal_references"].items():
        if overlaps(int(address, 16), 4) and any(retained_reader(reader) for reader in readers):
            raise ValueError(f"Retained shared PC literal in a stock remnant at {address}")


def _verify_adapter_addresses():
    for source in Path(__file__).with_name("source").rglob("*"):
        if source.suffix.lower() not in {".c", ".h", ".s", ".ld"}:
            continue
        for address in re.findall(r"\b0x[0-9a-f]+", source.read_text(encoding="utf-8-sig"), re.I):
            if _contains(int(address, 16)):
                raise ValueError(f"Adapter {source.name} contains an address into a stock remnant: {address}")


def prune_stock_leftovers(image, redirects, replace, parent_code):
    """Erase the four exact audited groups after both font cleanup passes."""
    _verify_prefix(image, redirects, parent_code)
    _verify_group_bounds(image)
    verify_no_references(image, RANGES)
    _verify_adapter_addresses()

    removed = {}
    for group, intervals in GROUPS.items():
        removed[group] = {
            "bytes": sum(end - start for start, end in intervals),
            "removed_non_ff_bytes": sum(byte != 0xFF for start, end in intervals for byte in image[start:end]),
            "ranges": [[hex(start), hex(end)] for start, end in intervals],
        }
        for start, end in intervals:
            replace(start, b"\xFF" * (end - start), f"Remove audited stock remnant {group}")
    return {
        "groups": removed,
        "total_bytes": sum(record["bytes"] for record in removed.values()),
        "removed_non_ff_bytes": sum(record["removed_non_ff_bytes"] for record in removed.values()),
    }
