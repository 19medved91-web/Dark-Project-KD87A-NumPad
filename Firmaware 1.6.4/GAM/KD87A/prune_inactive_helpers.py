"""Erase the audited inactive internal Flash, RTC/I2C and UART helpers."""

import re

from prune_keyed_glyphs import _rows
from prune_stock_leftovers import KEEP_RANGES, verify_no_references


AUDITED_RANGES = {
    "C06": ((0x20A4, 0x20FE), (0x12372, 0x123C8)),
    "C07": ((0x7C7E, 0x7CE4), (0x7D6E, 0x7DB0), (0x12AF2, 0x12B74), (0x12CA0, 0x12CDC)),
    "C09": ((0x552A, 0x557A), (0x55DE, 0x5632), (0x12666, 0x12672),
            (0x12684, 0x126BE), (0x56C4, 0x56C8)),
}
RTC_KEEP_RANGES = (
    (0x443E, 0x4442), (0x44BE, 0x44C2), (0x6436, 0x643A),
    (0x7B9C, 0x7C7E), (0x7CE4, 0x7D6E),
    (0x12A1E, 0x12AF2), (0x12B74, 0x12CA0),
)


def prune_inactive_helpers(image, parent, rtc_parent, require, replace, redirects, sources, thumb_bl):
    for row in _rows("REMOVAL_CANDIDATES.csv"):
        group = row["candidate"]
        if group not in AUDITED_RANGES:
            continue
        intervals = tuple(tuple(int(value, 16) for value in interval.split(".."))
                          for field in ("code_ranges_exclusive", "data_ranges_exclusive")
                          for interval in row[field].split(";") if interval)
        require(intervals == AUDITED_RANGES[group], f"{group} differs from the stock audit")

    # 123C8 had two callers. The old USB writer is already erased and the
    # alternate Flash helper is removed together with this backend.
    require(image[0x211C:0x2120] == b"\xFF" * 4 and
            image[0x20EC:0x20F0] == thumb_bl(0x20EC, 0x123C8),
            "Alternative FMC callers differ")
    groups = dict(AUDITED_RANGES)
    groups["C06"] += ((0x123C8, 0x1243C),)
    ranges = tuple(interval for group in groups.values() for interval in group)

    for group, intervals in groups.items():
        checkpoint = rtc_parent if group == "C07" else parent
        for start, end in intervals:
            require(not any(start < last and first < end for first, last in KEEP_RANGES + RTC_KEEP_RANGES),
                    f"Inactive helper overlaps a protected range at {start:#x}")
            require(image[start:end] == checkpoint[start:end],
                    f"Inactive helper {group} differs from its checkpoint at {start:#x}")
    verify_no_references(image, ranges, redirects)
    for source in sources:
        for literal in re.findall(r"\b0x[0-9a-f]+", source.read_text(encoding="utf-8-sig"), re.I):
            address = int(literal, 16)
            require(not any(start <= address < end for start, end in ranges),
                    f"Adapter {source.name} has a value in the inactive helper range: {literal}")

    records = {}
    for group, intervals in groups.items():
        records[group] = {
            "ranges": [[hex(start), hex(end)] for start, end in intervals],
            "erased_non_ff_bytes": sum(byte != 0xFF for start, end in intervals for byte in image[start:end]),
        }
        for start, end in intervals:
            replace(start, b"\xFF" * (end - start), f"Erase inactive helper {group}")
    for start, end in RTC_KEEP_RANGES:
        require(image[start:end] == rtc_parent[start:end],
                f"Retained RTC code differs from beta_0.0.32 at {start:#x}")
    return records
