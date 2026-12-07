"""Erase only audited stock RGB instructions/data without a retained input.

This is a build-time, host-side transform.  It does not add target code, RAM,
polling, or a runtime dependency on the audit files.
"""

from collections import defaultdict
import csv
import hashlib
import importlib.util
import json
import re
import sys

from prune_display import AUDIT, in_display


# Bounds come from FUNCTION_DETAILS/IMAGE_INTERVALS, not from adjacent guessed
# function sizes.  Shared return tails remain when any retained block reaches
# them.  GPIO-indicator/reset/init helpers are deliberately in the candidate
# area: graph reachability, rather than their names, decides what survives.
RGB_RANGES = (
    (0x3D88, 0x4070),
    (0x6C5C, 0x6CFA),
    (0x7800, 0x7B5C),
    (0xB000, 0xEF36),
)

# These hardware maps also supply the generated MEDVED engine.  Do not remove
# their original bytes as a side effect of retiring the stock effect workers.
KEEP_RGB_OBJECTS = {
    "physical_rgb_order87", "rgb_order_count", "key_index_to_column_row136",
    "matrix17x8_to_rgb", "group10x12", "group_count_and_stride",
    "group32x3", "group32_count",
}

# The new foreground path calls B824 for the existing factory-reset contract.
# B076 also remains a direct native startup call.  These explicit roots protect
# both even if the surrounding stock main-loop schedule changes later.
EXTENSION_STOCK_ROOTS = {0xB076, 0xB824}
RETIRED_ENTRIES = {
    0x3D88, 0x6C5C, 0x6CE2, 0x7800, 0x788E, 0x7A2C, 0xB11E, 0xDAF0,
    0xDC84, 0xDE2C, 0xE08E, 0xE0A6, 0xE2FE, 0xE4DA, 0xEF02, 0xEF1C,
}


def in_rgb(address):
    return any(start <= address < end for start, end in RGB_RANGES)


def _rows(name):
    with (AUDIT / "tables" / name).open(encoding="utf-8-sig", newline="") as handle:
        return list(csv.DictReader(handle))


def _ranges(addresses, sizes):
    ranges = []
    for address in sorted(addresses):
        end = address + sizes[address]
        if ranges and ranges[-1][1] == address:
            ranges[-1][1] = end
        else:
            ranges.append([address, end])
    return ranges


def prune_obsolete(redirects, replace, image):
    """Apply bounded RGB pruning after all native redirects are registered.

    Every audited non-RGB/non-discarded-LCD entry is conservatively a root.
    Keeping these extra roots avoids using a guessed whole-program entry set
    as a reason to erase input, transport, sleep, reset, GPIO or flash helpers.
    """
    spec = importlib.util.spec_from_file_location("rgb_cleanup_stock_audit", AUDIT / "tools/audit_io.py")
    module = importlib.util.module_from_spec(spec)
    sys.dont_write_bytecode = True
    spec.loader.exec_module(module)
    graph = json.loads((AUDIT / "evidence/STATIC_GRAPH.json").read_text(encoding="utf-8"))
    instructions = module.ins
    code = set().union(*(set(block) for block in graph["members"].values()))
    sizes = {address: instructions[address]["size"] for address in code}

    switches, tables = defaultdict(set), {}
    for row in _rows("SWITCH_CASES.csv"):
        site = int(row["call_site"], 16)
        switches[site].add(int(row["thumb_target"], 16))
        tables[site] = (int(row["table"], 16), int(row["count"]) + 2)

    conditions = set("beq bne bcs bcc bhs blo bmi bpl bvs bvc bhi bls bge blt bgt ble".split())
    # The six nonstandard/register transfers recorded in STATIC_GRAPH are the
    # scatter walker/return, main entry, arithmetic switch helper and BOOT tail.
    special = {0xFA: {0x104, 0x12F78}, 0x7FA0: {0xC0}, 0x152: set(),
               0x8F60: set(), 0x6FF0: set()}
    expected_unresolved = {(0xC0, 0xFA), (0xC8, 0xFA), (0x14C, 0x152),
                           (0x6FEC, 0x6FF0), (0x7F88, 0x7FA0), (0x8F48, 0x8F60)}
    if {(entry, site) for entry, site, _ in graph["unresolved_edges_or_conflicts"]} != expected_unresolved:
        raise ValueError("Stock indirect-entry proof changed; RGB pruning requires review")
    no_return = {0x6FEC, 0x13E, 0x6FD6}
    edges = {}
    for address in code:
        instruction = instructions[address]
        operation = instruction["op"].split(".")[0]
        next_address = address + sizes[address]
        if address in switches:
            targets = switches[address] | {0x8F48}
        elif address in special:
            targets = special[address]
        elif operation in conditions | {"bl", "blx", "b"}:
            match = re.match(r"(?:0x)?([0-9a-f]+)\b", instruction["args"])
            if match is None:
                raise ValueError(f"Unmodelled indirect branch at {address:#x}")
            target = int(match[1], 16)
            targets = {target}
            if operation != "b" and target not in no_return:
                targets.add(next_address)
        elif operation in {"bx", "udf", "bkpt"} or (operation == "pop" and "pc" in instruction["args"]):
            targets = set()
        else:
            targets = {next_address}
        edges[address] = targets & code

    # A live reader of a code-valued literal/address keeps the entire reachable
    # target, not just its first instruction.  This also conservatively retains
    # a numeric code-address match even when it is actually used as data.
    references = _rows("FLASH_DATA_REFERENCES.csv")
    for row in references:
        reader = int(row["site"], 16)
        target = int(row["value_or_pointer"], 16) & ~1
        if reader in code and target in code:
            edges[reader].add(target)

    roots = {int(entry, 16) for entry in graph["members"]
             if not in_rgb(int(entry, 16)) and not in_display(int(entry, 16))}
    roots.update(int(row["entry"], 16) for row in _rows("VECTORS.csv") if row["entry"])
    roots.update(EXTENSION_STOCK_ROOTS)
    final_edges = edges | redirects
    after, pending = set(), list(roots)
    while pending:
        address = pending.pop()
        if address not in after:
            after.add(address)
            pending.extend(final_edges.get(address, ()))
    if RETIRED_ENTRIES & after:
        raise ValueError("An obsolete RGB entry remains reachable: " +
                         ", ".join(hex(address) for address in sorted(RETIRED_ENTRIES & after)))
    if not EXTENSION_STOCK_ROOTS <= after:
        raise ValueError("Required native RGB initialization/factory roots were lost")

    removed = {address for address in code if in_rgb(address) and address not in after}
    # A later patch inside the removed body must be explicitly modelled.  An
    # unregistered new hook cannot silently disappear during cleanup.
    for address in removed:
        size = sizes[address]
        if image[address:address + size] != module.raw[address:address + size] and address not in redirects:
            raise ValueError(f"Unregistered patch in obsolete RGB instruction at {address:#x}")
    instruction_ranges = _ranges(removed, sizes)
    for start, end in instruction_ranges:
        replace(start, b"\xff" * (end - start), "Remove unreachable audited stock RGB instructions")

    removed_bytes = {byte for address in removed for byte in range(address, address + sizes[address])}
    retained_bytes = {byte for address in code - removed
                      for byte in range(address, address + sizes[address])}
    data_ranges, data_seen = [], set()

    def erase_data(start, size, reason):
        span = set(range(start, start + size))
        if span & retained_bytes or span & removed_bytes or span & data_seen:
            raise ValueError(f"RGB data overlaps retained code or another removal at {start:#x}")
        if image[start:start + size] != module.raw[start:start + size]:
            raise ValueError(f"RGB data was changed before cleanup at {start:#x}")
        replace(start, b"\xff" * size, reason)
        data_seen.update(span)
        data_ranges.append([start, start + size, reason])

    for site, (start, size) in tables.items():
        if site in removed and in_rgb(start):
            erase_data(start, size, "Remove unused audited stock RGB switch table")
    for row in _rows("IMAGE_INTERVALS.csv"):
        start = int(row["start"], 16)
        if row["class"] != "PC_LITERAL" or not in_rgb(start):
            continue
        readers = {int(value, 16) for value in re.findall(r"0x[0-9a-f]+", row["evidence"], re.I)}
        if readers and readers <= removed:
            erase_data(start, int(row["bytes"]), "Remove unused audited stock RGB literal")

    # Standalone, individually hashed RGB objects are eligible only when every
    # audited ADR/literal consumer was removed and no retained reader points
    # into the object.  Hardware maps are explicitly protected above.
    for row in _rows("RGB_DATA_OBJECTS.csv"):
        if row["name"] in KEEP_RGB_OBJECTS:
            continue
        start, end = int(row["start"], 16), int(row["end_exclusive"], 16)
        readers = {int(value, 16) for value in re.findall(r"@(0x[0-9a-f]+)=", row["literal_or_ADR_references"], re.I)}
        if not readers or not readers <= removed:
            continue
        if any(int(ref["site"], 16) in after and
               start <= int(ref["value_or_pointer"], 16) < end for ref in references):
            continue
        if hashlib.sha256(module.raw[start:end]).hexdigest() != row["sha256"]:
            raise ValueError(f"Audited RGB object differs at {start:#x}")
        erase_data(start, end - start, "Remove unused audited stock RGB object " + row["name"])

    return {
        "instruction_bytes": sum(end - start for start, end in instruction_ranges),
        "data_bytes": len(data_seen),
        "instruction_ranges": [[hex(start), hex(end)] for start, end in instruction_ranges],
        "data_ranges": [[hex(start), hex(end), reason] for start, end, reason in data_ranges],
        "retired_entries": [hex(address) for address in sorted(RETIRED_ENTRIES)],
        "retained_native_roots": [hex(address) for address in sorted(EXTENSION_STOCK_ROOTS)],
        "proof": "bounded stock instruction graph, switch targets, vectors, native redirects, ADR/literal references",
    }
