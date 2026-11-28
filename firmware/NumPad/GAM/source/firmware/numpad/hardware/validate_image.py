#!/usr/bin/env python3
"""Validate the linked SN32F248B ELF and emit its exact 64-KiB USER image.

Only ELF load segments are included. Boot ROM and code options are separate
address spaces and cannot appear in this image. No hardware access is made.
"""
from pathlib import Path
import hashlib
import json
import struct
import sys
import zlib

FLASH_BASE, FLASH_SIZE = 0, 65536
RAM_BASE, RAM_SIZE = 0x20000000, 8192
SHF_ALLOC, SHT_NOBITS, SHT_SYMTAB, PT_LOAD = 2, 8, 2, 1
NUM_LAYOUT_ADDRESS = 0xEE00
NUM_LAYOUT_FIELDS = (0x4E554D31, 3, 0xE000, 0xED80, 0xFF40, 0xFFC0,
                     512, 576, 3, 4, 64, 3)
NUM_LAYOUT_SHA256 = "50615816024a87c5418fc22da2d7e8484c1d234ef968f168389a13edc7f9d6bc"


def validate(elf_path, raw_path, output_path, result_path):
    elf = Path(elf_path).read_bytes()
    raw = Path(raw_path).read_bytes()
    assert elf[:7] == b"\x7fELF\x01\x01\x01", "ELF must be 32-bit little endian"
    header = struct.unpack_from("<HHIIIIIHHHHHH", elf, 16)
    kind, machine, version, entry, phoff, shoff, _, ehsize, phsize, phnum, shsize, shnum, names_index = header
    assert kind == 2 and machine == 40 and version == 1 and ehsize == 52, "ELF is not an ARM executable"
    assert phsize == 32 and shsize == 40 and 0 <= names_index < shnum
    assert 8 <= len(raw) <= FLASH_SIZE, "raw binary exceeds the 64-KiB USER Flash"
    sections = [struct.unpack_from("<IIIIIIIIII", elf, shoff + i * shsize) for i in range(shnum)]
    names_section = sections[names_index]
    names = elf[names_section[4]:names_section[4] + names_section[5]]

    def string(table, offset):
        return table[offset:table.index(0, offset)].decode("ascii")

    by_name = {string(names, section[0]): section for section in sections}
    symbols = {}
    undefined = []
    for section in sections:
        if section[1] != SHT_SYMTAB:
            continue
        assert section[9] == 16
        strings_section = sections[section[6]]
        strings = elf[strings_section[4]:strings_section[4] + strings_section[5]]
        for offset in range(section[4], section[4] + section[5], 16):
            name_offset, value, size, info, _, index = struct.unpack_from("<IIIBBH", elf, offset)
            if not name_offset:
                continue
            name = string(strings, name_offset)
            if index == 0:
                undefined.append(name)
            else:
                symbols[name] = {"address": value, "size": size, "type": info & 15}
    assert not undefined, f"Undefined symbols in final ELF: {undefined}"
    assert symbols.get("medved_num_state", {}).get("size") == 64, "restored NUM peer state must be exactly64 bytes"
    assert symbols["medved_num_state"]["type"] == 1, "restored peer state is not a data object"
    peer = symbols["medved_num_state"]["address"]
    assert RAM_BASE <= peer and peer + 64 <= RAM_BASE + RAM_SIZE, "restored peer state is outside NUM SRAM"
    assert all(name in symbols for name in ("num_peer_init", "num_peer_keys", "num_peer_numlock")), "NUM64 local state publishers are not linked"
    assert "num_peer_tick" not in symbols, "retired peer polling FSM must not be linked"
    for required in ("Reset_Handler", "__StackTop", "_sidata", "_sdata", "_edata", "_sbss", "_ebss"):
        assert required in symbols, f"Missing startup/linker symbol {required}"
    layout = by_name.get(".num_layout")
    assert layout is not None, "Missing NUM storage layout descriptor"
    assert layout[1] == 1 and layout[2] == SHF_ALLOC, "NUM layout must be read-only PROGBITS"
    assert layout[3] == NUM_LAYOUT_ADDRESS and layout[5] == 64 and layout[8] == 4, "NUM layout section address/size/alignment changed"
    assert layout[4] + 64 <= len(elf), "NUM layout section exceeds ELF file"
    layout_symbol = symbols.get("num_storage_layout", {})
    assert layout_symbol == {"address": NUM_LAYOUT_ADDRESS, "size": 64, "type": 1}, "NUM layout object differs from its fixed section"
    layout_bytes = elf[layout[4]:layout[4] + 64]
    layout_prefix = b"MNUMRGB4" + struct.pack("<12I", *NUM_LAYOUT_FIELDS)
    layout_crc = zlib.crc32(layout_prefix) & 0xFFFFFFFF
    layout_expected = layout_prefix + struct.pack("<II", layout_crc, 0x344B4F4D)
    assert hashlib.sha256(layout_expected).hexdigest() == NUM_LAYOUT_SHA256, "Canonical NUM layout definition changed"
    assert layout_bytes == layout_expected, "NUM layout bytes/fields differ from canonical v3"
    assert struct.unpack_from("<I", layout_bytes, 56)[0] == zlib.crc32(layout_bytes[:56]) & 0xFFFFFFFF, "NUM layout CRC differs"
    assert raw[NUM_LAYOUT_ADDRESS:NUM_LAYOUT_ADDRESS + 64] == layout_bytes, "Raw image omits or changes NUM layout descriptor"
    layout_bounds = {"__rgb_objects_start": NUM_LAYOUT_FIELDS[2],
                     "__rgb_objects_data_end": NUM_LAYOUT_FIELDS[3],
                     "__rgb_objects_end": NUM_LAYOUT_ADDRESS,
                     "__rgb_storage_slot0": NUM_LAYOUT_FIELDS[4],
                     "__rgb_storage_slot1": NUM_LAYOUT_FIELDS[4] + NUM_LAYOUT_FIELDS[10],
                     "__rgb_storage_end": NUM_LAYOUT_FIELDS[5],
                     "__num_layout_start": NUM_LAYOUT_ADDRESS,
                     "__num_layout_end": NUM_LAYOUT_ADDRESS + 64}
    for name, address in layout_bounds.items():
        assert symbols.get(name, {}).get("address") == address, f"NUM layout differs from linker bound {name}"
    _, _, object_start, object_end, policy_start, policy_end, object_bytes, copy_bytes, profiles, schema, page_bytes, capabilities = NUM_LAYOUT_FIELDS
    assert object_end - object_start == profiles * 2 * copy_bytes and copy_bytes == object_bytes + page_bytes
    assert policy_end - policy_start == 2 * page_bytes and schema == 4 and capabilities == 3
    assert all(address % page_bytes == 0 for address in (object_start, object_end, policy_start, policy_end, NUM_LAYOUT_ADDRESS))
    assert object_end <= NUM_LAYOUT_ADDRESS and NUM_LAYOUT_ADDRESS + 64 <= policy_start and policy_end == 0xFFC0
    vectors = by_name.get(".vectors")
    assert vectors is not None and vectors[3] == 0 and vectors[5] >= 8, "Vector table must start at Flash address0"
    stack, reset = struct.unpack_from("<II", raw)
    assert stack % 8 == 0 and RAM_BASE < stack <= RAM_BASE + RAM_SIZE, "Invalid initial MSP"
    assert stack == symbols["__StackTop"]["address"], "Initial MSP differs from linker stack top"
    assert reset & 1 and 0 < (reset & ~1) < len(raw), "Reset vector is not a valid USER Thumb address"
    assert (reset & ~1) == (symbols["Reset_Handler"]["address"] & ~1), "Reset vector differs from Reset_Handler"
    assert (entry & ~1) == (reset & ~1), "ELF entry differs from Reset_Handler"
    for offset in range(4, vectors[5], 4):
        target = struct.unpack_from("<I", raw, offset)[0]
        assert target == 0 or (target & 1 and vectors[5] <= (target & ~1) < len(raw)), f"Invalid vector at0x{offset:X}"

    segments = []
    loads = []
    flash_end = 0
    ram_end = RAM_BASE
    for i in range(phnum):
        kind, offset, address, load, filesz, memsz, flags, align = struct.unpack_from("<IIIIIIII", elf, phoff + i * phsize)
        if kind != PT_LOAD:
            continue
        assert filesz <= memsz
        is_ram = RAM_BASE <= address <= RAM_BASE + RAM_SIZE
        if is_ram:
            assert address + memsz <= RAM_BASE + RAM_SIZE, "RAM load segment exceeds8KiB"
            ram_end = max(ram_end, address + memsz)
        else:
            assert FLASH_BASE <= address and address + memsz <= FLASH_SIZE, "Load segment lies outside USER Flash/RAM"
        if filesz:
            assert FLASH_BASE <= load and load + filesz <= FLASH_SIZE, "Image contains data outside USER Flash"
            assert load + filesz <= len(raw), "Raw image omits a load segment"
            flash_end = max(flash_end, load + filesz)
        loads.append((offset, address, load, filesz, memsz))
        segments.append({"virtual_address": f"0x{address:08X}", "load_address": f"0x{load:08X}",
                         "file_bytes": filesz, "memory_bytes": memsz, "flags": flags, "alignment": align})
    assert flash_end == len(raw), "Raw image has bytes outside ELF load segments"
    expected = bytearray(b"\xff" * FLASH_SIZE)
    mapped = bytearray(FLASH_SIZE)
    section_map = []
    fixed = {".boot_7ffc": (0x7FFC, 0xBF00BF00), ".boot_8000": (0x8000, 0xBF00BF00),
             ".isp_flag": (0xFFFC, 0xAAAA5555)}
    for name, section in by_name.items():
        if section[2] & SHF_ALLOC and section[5]:
            address, size = section[3], section[5]
            if section[1] == SHT_NOBITS:
                assert RAM_BASE <= address and address + size <= RAM_BASE + RAM_SIZE, f"{name} is outside SRAM"
            else:
                assert (0 <= address and address + size <= FLASH_SIZE) or (RAM_BASE <= address and address + size <= RAM_BASE + RAM_SIZE), f"{name} allocation exceeds memory bounds"
                containing = [segment for segment in loads if
                    segment[0] <= section[4] and section[4] + size <= segment[0] + segment[3] and
                    segment[1] <= address and address + size <= segment[1] + segment[4]]
                assert len(containing) == 1, f"{name} does not map uniquely to an ELF load segment"
                segment = containing[0]
                load = segment[2] + address - segment[1]
                assert 0 <= load and load + size <= FLASH_SIZE
                assert not any(mapped[load:load + size]), f"{name} overlaps another image section"
                if name in fixed:
                    fixed_address, word = fixed[name]
                    assert address == load == fixed_address and size == 4
                    assert struct.unpack_from("<I", elf, section[4])[0] == word, f"{name} differs from current Work source"
                elif name == ".lamp_code":
                    assert 0xC000 <= load and load + size <= object_start, "LampArray code out of reserved region"
                elif name == ".medved_effects":
                    assert address == load == 0x8040 and load + size <= 0xC000, "MEDVED effects exceed reserved USER region"
                elif name == ".num_layout":
                    assert address == load == NUM_LAYOUT_ADDRESS and size == 64, "NUM layout load offset/size changed"
                else:
                    assert load + size <= 0x7FFC, f"{name} overlaps the preserved Work words"
                expected[load:load + size] = elf[section[4]:section[4] + size]
                mapped[load:load + size] = b"\x01" * size
                section_map.append({"section": name, "load_address": f"0x{load:08X}", "bytes": size})
    for name in fixed:
        assert name in by_name, f"Missing fixed Work section {name}"
    assert raw == expected[:len(raw)], "Raw image differs from ELF section data or FF gap padding"
    if ".noinit" in by_name:
        noinit = by_name[".noinit"]
        assert noinit[1] == SHT_NOBITS, "Retained generation must be NOLOAD"
        if noinit[5]:
            assert symbols["_ebss"]["address"] <= noinit[3], ".noinit overlaps cleared .bss"
    data_start, data_end = symbols["_sdata"]["address"], symbols["_edata"]["address"]
    bss_start, bss_end = symbols["_sbss"]["address"], symbols["_ebss"]["address"]
    assert RAM_BASE <= data_start <= data_end <= bss_start <= bss_end <= stack
    assert "__StackLimit" in symbols and ram_end <= symbols["__StackLimit"]["address"], "Static allocations overlap the reserved stack"
    data_load_end = symbols["_sidata"]["address"] + data_end - data_start
    assert data_load_end <= 0x7FFC
    image = raw + b"\xff" * (FLASH_SIZE - len(raw))
    assert len(image) == 65536 and image[len(raw):] == b"\xff" * (65536 - len(raw))
    Path(output_path).write_bytes(image)
    result = {"result": "PASS", "elf": Path(elf_path).name, "output": Path(output_path).name,
              "size": len(image), "sha256": hashlib.sha256(image).hexdigest(),
              "flash_load_end": flash_end, "mapped_flash_bytes": sum(mapped),
              "code_data_load_end": f"0x{data_load_end:08X}",
              "padding_byte": "FF", "padding_bytes": FLASH_SIZE - sum(mapped),
              "initial_msp": f"0x{stack:08X}", "reset_vector": f"0x{reset:08X}",
              "peer_state_bytes": symbols["medved_num_state"]["size"],
              "peer_state_address": f"0x{peer:08X}",
              "ram_static_end": f"0x{ram_end:08X}", "stack_reserved_bytes": stack - symbols["__StackLimit"]["address"],
              "undefined_symbols": [], "segments": segments, "image_sections": section_map,
              "preserved_work_words": {f"0x{address:08X}": f"0x{word:08X}" for address,word in fixed.values()},
              "code_option_address": "0x1FFF2000", "code_options_included": False,
              "boot_rom_included": False}
    result["num_storage_layout"] = {"address": f"0x{NUM_LAYOUT_ADDRESS:08X}", "bytes": 64,
                                    "sha256": NUM_LAYOUT_SHA256, "crc32": f"0x{layout_crc:08X}",
                                    "fields_u32_le_at8": list(NUM_LAYOUT_FIELDS),
                                    "preserved_bytes": object_end - object_start + policy_end - policy_start}
    Path(result_path).write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(f"IMAGE:65536 bytes; mapped Flash:{sum(mapped)}; FF padding:{FLASH_SIZE - sum(mapped)}; peer state:64; undefined:0")
    print(f"SHA256:{result['sha256']}")
    return result


if __name__ == "__main__":
    if len(sys.argv) != 5:
        raise SystemExit("usage:validate_image.py firmware.elf raw.bin final.bin result.json")
    validate(*sys.argv[1:])
