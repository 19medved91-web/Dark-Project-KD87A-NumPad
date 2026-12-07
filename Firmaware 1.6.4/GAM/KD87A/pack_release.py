"""Package the KD87A GAM 1.6.4 extension with the separately supplied GAM .179 base."""

import argparse
import hashlib
from pathlib import Path
import struct


ROOT = Path(__file__).resolve().parent
VERSION = "GAM_stable 1.6.4"
BASE_SHA256 = "0e9e2690795a4bb488e1ecd415e581db0460c84d1c4671c2b0a37dde42e1ea75"
RELEASE_SHA256 = "b6a17d7daa3bfe1217629a222b132ac11240e3c00d3b36806426ce26cd8c937c"
HEADER_SIZE, CODE_SIZE = 96, 0x37C00
# Linked section addresses and sizes of this promotion from .179.
SECTIONS = {
    ".gms_usb_irq": (0x1018, 0x4E), ".cd_load": (0xB8C8, 0x1A0),
    ".cd_cal": (0xBCBC, 0x370), ".cd_draw": (0xC538, 0x164),
    ".theme_blocks": (0xC964, 0x69C), ".theme_clock": (0xD20C, 0x5D0),
    ".game_tile": (0x1421C, 0x3C5A), ".game_host": (0x17E80, 0x1290),
    ".stock_extension": (0x19400, 0x1CBF4), ".game_phase": (0x36000, 0x1BE8),
}


def elf_sections(data):
    if data[:7] != b"\x7fELF\x01\x01\x01" or struct.unpack_from("<HH", data, 16) != (2, 40):
        raise ValueError("Expected a linked ARM ELF32")
    offset = struct.unpack_from("<I", data, 32)[0]
    size, count, string_index = struct.unpack_from("<3H", data, 46)
    if size != 40:
        raise ValueError("Invalid ELF section header size")
    headers = list(struct.iter_unpack("<10I", data[offset:offset + size * count]))
    table = headers[string_index]
    names = data[table[4]:table[4] + table[5]]
    sections = {}
    for entry in headers:
        start, kind, flags, address, offset, length = entry[:6]
        if flags & 2:
            name = names[start:names.index(0, start)].decode("ascii")
            if kind != 1 or name in sections:
                raise ValueError(f"Unexpected section {name}")
            sections[name] = address, data[offset:offset + length]
    if {name: (address, len(blob)) for name, (address, blob) in sections.items()} != SECTIONS:
        raise ValueError("Unexpected release layout")
    return sections


def release_bytes(base, elf, overlay):
    if hashlib.sha256(base).hexdigest() != BASE_SHA256:
        raise ValueError("Expected original GAM beta 0.0.179 .md")
    header = bytearray(base[:HEADER_SIZE])
    code = bytearray(base[HEADER_SIZE:HEADER_SIZE + CODE_SIZE])
    assets = bytearray(base[HEADER_SIZE + CODE_SIZE:])
    for address, section in elf_sections(elf).values():
        code[address:address + len(section)] = section
    # The single native call outside the extension whose target moved in stable.
    if code[0x8CA8:0x8CAC] != bytes.fromhex("2d f0 ee f8"):
        raise ValueError("Unexpected GAM scan clock call")
    code[0x8CA8:0x8CAC] = bytes.fromhex("2d f0 f0 f8")
    struct.pack_into("<H", code, 0x7FF8, 0x1604)
    if len(overlay) != 0x1EB:
        raise ValueError("Invalid Fn+F1 overlay size")
    assets[:len(overlay)] = overlay
    header[24:27] = bytes((1, 6, 4))
    header[32:64] = hashlib.sha256(code + assets).digest()
    header[64:96] = hashlib.sha256(header[:64]).digest()
    result = bytes(header + code + assets)
    if hashlib.sha256(result).hexdigest() != RELEASE_SHA256:
        raise ValueError("Result differs from the original GAM stable 1.6.4 release")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True, type=Path, help="Local GAM beta 0.0.179 .md")
    args = parser.parse_args()
    payload = release_bytes(args.base.read_bytes(), (ROOT / "build/stock_extension.elf").read_bytes(),
                            bytes.fromhex((ROOT / "generated/version_overlay.hex").read_text("ascii")))
    output = ROOT / "release" / (VERSION + ".md")
    output.parent.mkdir(exist_ok=True)
    output.write_bytes(payload)
    output.with_suffix(".md.sha256").write_text(f"{RELEASE_SHA256}  {output.name}\n", encoding="ascii")
    print(output)
