"""Remove stock display bytes that lose their last audited control/data reference."""

from collections import defaultdict
import csv
import importlib.util
import json
from pathlib import Path
import re
import sys


AUDIT = Path("C:/MeDVeD/Исследования и тесты/Актуальные/KD_STOCK_FULL_AUDIT")
DISPLAY_RANGES = (
    (0x4518, 0x4562),    # USB progress pixels.
    (0x459E, 0x45B6),    # Old USB animation after resource installation.
    (0x6622, 0x6640),    # UART progress percentage.
    (0x6682, 0x66AC),    # UART progress pixels and old animation.
    (0xF26C, 0xF2CE),    # Full-screen progress and diagnostic fills.
    (0xFA66, 0xFDB0),    # Old text renderers and display-only helpers.
    (0xFED4, 0xFF10),    # Boot animation.
    (0xFF28, 0x121E4),   # Queued displays, scene handlers and animation tick.
)


def in_display(address):
    return any(start <= address < end for start, end in DISPLAY_RANGES)


def prune_display(redirects, replace):
    audit = AUDIT
    spec = importlib.util.spec_from_file_location("stock_audit", audit / "tools/audit_io.py")
    module = importlib.util.module_from_spec(spec)
    sys.dont_write_bytecode = True
    spec.loader.exec_module(module)
    stock_graph = json.loads((audit / "evidence/STATIC_GRAPH.json").read_text(encoding="utf-8"))
    instructions = module.ins
    members = stock_graph["members"]
    code = set().union(*(set(block) for block in members.values()))

    def rows(name):
        with (audit / "tables" / name).open(encoding="utf-8-sig", newline="") as handle:
            return list(csv.DictReader(handle))

    switches = defaultdict(set)
    tables = {}
    for row in rows("SWITCH_CASES.csv"):
        site = int(row["call_site"], 16)
        switches[site].add(int(row["thumb_target"], 16))
        tables[site] = (int(row["table"], 16), int(row["count"]) + 2)

    roots = {int(entry, 16) for entry in members if not in_display(int(entry, 16))}
    roots.update(int(row["entry"], 16) for row in rows("VECTORS.csv") if row["entry"])
    conditions = set("beq bne bcs bcc bhs blo bmi bpl bvs bvc bhi bls bge blt bgt ble".split())
    special = {0xFA: {0x104, 0x12F78}, 0x7FA0: {0xC0}, 0x152: set(),
               0x8F60: set(), 0x6FF0: set()}
    no_return = {0x6FEC, 0x13E, 0x6FD6}
    edges = {}
    for address in code:
        entry = instructions[address]
        operation = entry["op"].split(".")[0]
        next_address = address + entry["size"]
        if address in switches:
            targets = switches[address] | {0x8F48}
        elif address in special:
            targets = special[address]
        elif operation in conditions | {"bl", "blx", "b"}:
            match = re.match(r"(?:0x)?([0-9a-f]+)\b", entry["args"])
            target = int(match[1], 16) if match else None
            targets = {target}
            if operation != "b" and target not in no_return:
                targets.add(next_address)
        elif operation in {"bx", "udf", "bkpt"} or (operation == "pop" and "pc" in entry["args"]):
            targets = set()
        else:
            targets = {next_address}
        edges[address] = targets & code

    def reachable(graph):
        seen = set()
        pending = list(roots)
        while pending:
            address = pending.pop()
            if address not in seen:
                seen.add(address)
                pending.extend(graph.get(address, ()))
        return seen

    before = reachable(edges)
    after = reachable(edges | redirects)
    timer = next(row for row in rows("CONTROL_STATE_OWNERS.csv") if row["address"] == "0x20000227")
    stock_writers = {int(site, 16) for site in re.findall(r"@(0x[0-9a-f]+)=", timer["fixed_writes"])}
    if stock_writers & after != {0x558}:
        raise ValueError("Old LCD code still writes the version countdown")
    removed = {address for address in before - after if in_display(address)}

    # An instruction used as a direct data source by retained code is kept.
    for row in rows("FLASH_DATA_REFERENCES.csv"):
        reader = int(row["site"], 16)
        target = int(row["value_or_pointer"], 16)
        if reader in after and reader not in redirects:
            removed.discard(target & ~1)

    instruction_bytes = 0
    ranges = []
    for address in sorted(removed):
        end = address + instructions[address]["size"]
        if ranges and ranges[-1][1] == address:
            ranges[-1][1] = end
        else:
            ranges.append([address, end])
    for start, end in ranges:
        replace(start, b"\xff" * (end - start), "Unreachable former LCD instructions")
        instruction_bytes += end - start

    data_bytes = 0
    for site, (start, size) in tables.items():
        if site in removed and in_display(start):
            replace(start, b"\xff" * size, "Unused former LCD switch table")
            data_bytes += size
    for row in rows("IMAGE_INTERVALS.csv"):
        start = int(row["start"], 16)
        if row["class"] != "PC_LITERAL" or not in_display(start):
            continue
        readers = {int(value, 16) for value in re.findall(r"0x[0-9a-f]+", row["evidence"], re.I)}
        if readers and readers <= removed:
            size = int(row["bytes"])
            replace(start, b"\xff" * size, "Unused former LCD literal")
            data_bytes += size

    if {0xFED4, 0x10D18, 0x10FC4, 0x10FEA, 0x11486, 0x1153A, 0x1174A,
        0x1183A, 0x11C4E, 0x11D24, 0x11D50, 0x11D94, 0x11DC6, 0x11E2C} & after:
        raise ValueError("A former LCD scene still has an audited entry")
    return {"instruction_bytes": instruction_bytes, "literal_and_table_bytes": data_bytes}
