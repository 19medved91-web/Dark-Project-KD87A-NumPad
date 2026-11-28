"""Build and package KD87A GMS stable 1.5.1 using the user's verified factory image."""

import argparse
import hashlib
from pathlib import Path
import struct
import zlib

from build_arm import build_arm


ROOT = Path(__file__).resolve().parent
STOCK_SHA256 = "ea05e5a2c452da8e1ecdb77a16eb1d867c7942999ca4c60eb7ccd787d2efd8b0"
RELEASE_SHA256 = "06c8ab25366d338a164bb1dcc011ac44cb8f5b0e9b1abc60cfbb5c8fea8a0717"
IMAGE_NAME = "GMS_stable_1.5.1.md"
CODE_BYTES = 0x37C00
REVISION = 0x1501
BOARD_ID = 0x4B440001
BANKS = {
    ".game_recovery": (0x044D8, 0x045B6),
    ".game_tile": (0x1421C, 0x17E80),
    ".game_host": (0x17E80, 0x19130),
    ".stock_extension": (0x19400, 0x35600),
}
HINT_REGION = (0x19130, 0x19358)


def read_arm_elf(path):
    """Read the linked ARM sections and Thumb entry points directly from the same ELF."""
    data = path.read_bytes()
    if data[:6] != b"\x7fELF\x01\x01" or struct.unpack_from("<HH", data, 16) != (2, 40):
        raise ValueError(f"{path}: expected a linked little-endian ARM ELF32")
    table_offset = struct.unpack_from("<I", data, 32)[0]
    stride, count, strings_index = struct.unpack_from("<HHH", data, 46)
    if stride != 40 or strings_index >= count or table_offset + stride * count > len(data):
        raise ValueError(f"{path}: invalid section table")
    headers = [struct.unpack_from("<10I", data, table_offset + i * stride) for i in range(count)]

    def section(index):
        offset, length = headers[index][4:6]
        if offset + length > len(data):
            raise ValueError(f"{path}: truncated section")
        return data[offset:offset + length]

    def string(pool, offset):
        return pool[offset:pool.index(b"\0", offset)].decode("ascii")

    names = section(strings_index)
    symbols = {}
    banks = {}
    for i, header in enumerate(headers):
        name = string(names, header[0])
        if name in BANKS:
            origin, limit = BANKS[name]
            blob = section(i)
            if header[3] != origin or not 0 < len(blob) <= limit - origin:
                raise ValueError(f"{name} is outside its native allocation")
            banks[name] = blob
        elif header[2] & 2 and header[5]:
            raise ValueError(f"Unexpected allocated section {name}")
        if header[1] == 2:  # SHT_SYMTAB
            strings = section(header[6])
            for index, address, _, info, _, section_index in struct.iter_unpack("<IIIBBH", section(i)):
                if (info & 15) == 2 and section_index and info >> 4 in (1, 2):
                    symbols[string(strings, index)] = address
    if banks.keys() != BANKS.keys():
        raise ValueError("Incomplete linked firmware")
    return banks, symbols


def thumb_call(site, entry):
    displacement = (entry & ~1) - site - 4
    if not entry & 1 or site & 1 or not -(1 << 24) <= displacement < (1 << 24):
        raise ValueError(f"Invalid Thumb call {site:#x} -> {entry:#x}")
    sign = (displacement >> 24) & 1
    j1 = 1 ^ sign ^ ((displacement >> 23) & 1)
    j2 = 1 ^ sign ^ ((displacement >> 22) & 1)
    high = 0xF000 | (sign << 10) | ((displacement >> 12) & 0x3FF)
    low = 0xD000 | (j1 << 13) | (j2 << 11) | ((displacement >> 1) & 0x7FF)
    return struct.pack("<HH", high, low)


def patch_native(code, symbols):
    previous_end = 0
    for line in (ROOT / "native_patches.txt").read_text(encoding="utf-8").splitlines():
        fields = line.partition("#")[0].split()
        if not fields:
            continue
        site, action, value = fields
        address = int(site, 16)
        if action == "bl":
            patch = thumb_call(address, symbols[value])
        elif action == "thumb":
            entry = symbols[value]
            if address % 4 or not entry & 1:
                raise ValueError(f"Invalid native function pointer at {site}")
            patch = struct.pack("<I", entry)
        elif action == "write":
            patch = bytes.fromhex(value)
        elif action == "erase":
            patch = b"\xff" * int(value)
        else:
            raise ValueError(f"Unknown patch action {action!r}")
        end = address + len(patch)
        if (address < previous_end or end > len(code) or
                any(address < stop and begin < end for begin, stop in (*BANKS.values(), HINT_REGION))):
            raise ValueError(f"Overlapping or out-of-range native patch at {site}")
        code[address:end] = patch
        previous_end = end


def make_container(stock, build_directory):
    if len(stock) != 0x40000 or hashlib.sha256(stock).hexdigest() != STOCK_SHA256:
        raise ValueError(f"Expected the 256 KiB stock application with SHA-256 {STOCK_SHA256}")
    code = bytearray(stock[:CODE_BYTES])
    banks, symbols = read_arm_elf(build_directory / "stock_extension.elf")
    patch_native(code, symbols)
    for name, blob in banks.items():
        begin, end = BANKS[name]
        code[begin:end] = blob.ljust(end - begin, b"\xff")
    hint = (build_directory / "game_hint.bin").read_bytes()
    start, limit = HINT_REGION
    if len(hint) != 144 * 30 // 8:
        raise ValueError("Expected the 144 × 30 monochrome game prompt")
    code[start:limit] = hint.ljust(limit - start, b"\xff")

    resources = (build_directory / "lcd_resources.bin").read_bytes()
    if len(resources) < 32:
        raise ValueError("Incomplete LCD resources")
    magic, fmt, head, board, revision, size, crc, reserved1, reserved2 = struct.unpack_from(
        "<4sHH6I", resources)
    if ((magic, fmt, head, board, revision) != (b"MLR1", 1, 32, BOARD_ID, REVISION) or
            size != len(resources) - 32 or crc != zlib.crc32(resources[32:]) or reserved1 or reserved2):
        raise ValueError("LCD revision, dimensions, or checksum do not match this firmware")
    if struct.unpack_from("<H", code, 0x7FF8)[0] != REVISION:
        raise ValueError("Native USB revision does not match this firmware")

    payload = code + resources
    header = bytearray(96)
    struct.pack_into("<8sHHIIIBBBBI", header, 0, b"MDVKD001", 3, len(header), BOARD_ID,
                     len(code), 5, 1, 5, 1, 2, len(resources))
    header[32:64] = hashlib.sha256(payload).digest()
    header[64:96] = hashlib.sha256(header[:64]).digest()
    return bytes(header + payload)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stock", required=True, type=Path, help="path to the verified factory .bin")
    parser.add_argument("--build-dir", type=Path, default=ROOT / "build")
    parser.add_argument("--output", type=Path, help=f"default: BUILD_DIR/{IMAGE_NAME}")
    parser.add_argument("--skip-compile", action="store_true", help="use an existing linked ARM build")
    parser.add_argument("--verify-release", action="store_true", help="require the official stable 1.5.1 hash")
    args = parser.parse_args()
    stock = args.stock.read_bytes()
    if not args.skip_compile:
        build_arm(args.build_dir, verify_release=args.verify_release)
    container = make_container(stock, args.build_dir)
    digest = hashlib.sha256(container).hexdigest()
    if args.verify_release and digest != RELEASE_SHA256:
        raise ValueError(f"Expected SHA-256 {RELEASE_SHA256}, got {digest}")
    output = args.output or args.build_dir / IMAGE_NAME
    if output.resolve() == args.stock.resolve():
        raise ValueError("Choose a separate path for the output image")
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_bytes(container)
    print(f"{digest}  {output}")


if __name__ == "__main__":
    main()
