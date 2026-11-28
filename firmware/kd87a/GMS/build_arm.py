"""Compile and link the MEDVED KD87A GMS Cortex-M0 banks and encode the LCD resources."""

import argparse
import hashlib
import os
from pathlib import Path
import shutil
import struct
import subprocess
import zlib


ROOT = Path(__file__).resolve().parent
SRC = ROOT / "src"
FIRMWARE_VERSION = "GMS_stable_1.5.1"
USB_REVISION = 0x1501
BOARD_ID = 0x4B440001
TARGET = ["--target=armv6m-none-eabi", "-mcpu=cortex-m0", "-mthumb"]

# The stock-compatible linker layout depends on the order of input objects.
DEVICE = """
    version_screen macro_kd fn_actions fn_storage key_remap fn_wire rgb_control rgb_storage
    rgb_engine calculator game_runtime game_storage game_tile device_ram crc32 nor_bus
    lcd_frame profile_playback animation_playback clock_frames nor_task nor_clear
    settings_journal external_layout lcd_assets lcd_theme windows_lighting lamp_usb lamp_descriptors
""".split()
RGB = """
    basic_effects codec effects lifecycle radar rgb_angle rgb_curve rgb_geometry rgb_paths
    ripple snake spatial_cells stars lamp_array kd_board_data kd_lamp_data kd_runtime_support
""".split()
BANKS = ("stock_extension", "game_tile", "game_host", "game_recovery")
STABLE_HASHES = {
    "stock_extension.bin": "122eadf43a2295e75657e210b53966b111de2b75ec14ebbc90e7041280edb913",
    "game_tile.bin": "dcb206b237bf402e2978e9dbec07616590ae594217033e59dbcfbe7cca66394c",
    "game_host.bin": "800d15ecc2f2bff5880b495b7a0613bb518ed0a36951959a3664a5b8b19d13f0",
    "game_recovery.bin": "d9806e2346ae424e9c29e1a9375aa8c9097c7f873790736e41f4c2607c4435bd",
    "lcd_resources.bin": "9baf56e74831d4047623146fdcf927ce3812fc8e3bf388eda8cc50333da34528",
    "game_hint.bin": "99463431f41ec44e3fe470b90374bd7e1bc1a3fb46363b2049e31bb5a96b9e25",
}


def llvm_tool(name):
    directory = os.environ.get("LLVM_BIN")
    tool = shutil.which(name, path=directory)
    if not tool:
        raise FileNotFoundError(f"Missing {name} in {directory or 'PATH'}. Set LLVM_BIN to the LLVM bin directory.")
    return tool


def mask_bytes(name, width, height):
    # Plain PBM is an editable source format. The LCD uses least significant bit first.
    path = ROOT / "assets" / (name + ".pbm")
    lines = path.read_text(encoding="ascii").splitlines()
    tokens = " ".join(line.partition("#")[0] for line in lines).split()
    if tokens[:3] != ["P1", str(width), str(height)] or len(tokens) != width * height + 3:
        raise ValueError(f"{path.name} must be a {width} x {height} plain PBM")
    pixels = tokens[3:]
    if any(pixel not in {"0", "1"} for pixel in pixels):
        raise ValueError(f"Unexpected pixel value in {path.name}")
    return bytes(sum(int(pixels[i + bit]) << bit for bit in range(8)) for i in range(0, len(pixels), 8))


def write_lcd_resources(out_dir):
    version = mask_bytes("version", 136, 27)
    reset = mask_bytes("reset", 200, 48)
    notice = mask_bytes("notice", 240, 24)
    pixels = version + reset + notice
    header = struct.pack("<4sHHIIIIII", b"MLR1", 1, 32, BOARD_ID, USB_REVISION,
                         len(pixels), zlib.crc32(pixels), 0, 0)
    resources = header + pixels
    (out_dir / "lcd_resources.bin").write_bytes(resources)
    (out_dir / "game_hint.bin").write_bytes(mask_bytes("game_hint", 144, 30))
    constants = {
        "BETA_LCD_ASSET_BYTES": len(resources),
        "BETA_LCD_ASSET_CRC": zlib.crc32(resources),
        "BETA_LCD_ASSET_BOARD": BOARD_ID,
        "BETA_LCD_ASSET_REVISION": USB_REVISION,
        "BETA_VERSION_MASK_OFFSET": len(header),
        "BETA_RESET_MASK_OFFSET": len(header) + len(version),
        "BETA_NOTICE_MASK_OFFSET": len(header) + len(version) + len(reset),
    }
    definitions = "".join(f"#define {name} {value:#x}u\n" for name, value in constants.items())
    (out_dir / "lcd_resources.h").write_text("#ifndef BETA_LCD_RESOURCES_H\n#define BETA_LCD_RESOURCES_H\n"
                                            + definitions + "#endif\n", encoding="ascii")
    (out_dir / "version_mask.h").write_text(
        "enum { VERSION_MASK_WIDTH = 136, VERSION_MASK_HEIGHT = 27 };\n"
        "enum { RESET_MASK_WIDTH = 200, RESET_MASK_HEIGHT = 48 };\n"
        "enum { NOTICE_MASK_HEIGHT = 24 };\n", encoding="ascii")


def source_files():
    device = SRC / "device"
    rgb = SRC / "rgb"
    return [
        device / "stock_hooks.S",
        *(device / (name + ".c") for name in DEVICE),
        *(SRC / "macro20" / ("macro20_" + name + ".c") for name in ("player", "store", "trigger", "reports")),
        *(device / (name + ".S") for name in ("matrix_fast", "rgb_publish", "lamp_hooks")),
        *(rgb / (name + ".c") for name in RGB),
        rgb / "kd_runtime_abi.S",
        device / "reactive_patterns.c",
    ]


def build_arm(out_dir=None, *, verify_release=False):
    out = Path(out_dir or ROOT / "build").resolve()
    obj_dir = out / "objects"
    obj_dir.mkdir(parents=True, exist_ok=True)
    clang = llvm_tool("clang")
    objcopy = llvm_tool("llvm-objcopy")
    linker = llvm_tool("ld.lld")
    write_lcd_resources(out)
    includes = [out, SRC / "tables", SRC / "macro20", SRC / "rgb", SRC / "device"]
    cflags = ["-std=c11", "-ffreestanding", "-fno-builtin", "-fno-unwind-tables",
              "-ffunction-sections", "-fdata-sections", "-fno-asynchronous-unwind-tables",
              "-Wall", "-Wextra", "-Werror", "-fstack-usage", f'-DFIRMWARE_VERSION="{FIRMWARE_VERSION}"']
    for include in includes:
        cflags.extend(["-I", str(include)])
    objects = []
    for source in source_files():
        obj = obj_dir / (source.stem + ".o")
        flags = ["-O2" if source.stem == "game_tile" else "-Oz", *cflags] if source.suffix == ".c" else []
        subprocess.run([clang, *TARGET, *flags, "-c", source, "-o", obj], check=True)
        objects.append(obj)
    elf = out / "stock_extension.elf"
    # LLD is invoked through Clang with identical Cortex-M0 emulation defaults.
    subprocess.run([clang, *TARGET, "-nostdlib", "-fuse-ld=lld", f"--ld-path={linker}",
                    "-Wl,--no-undefined,--build-id=none,--gc-sections,--entry=beta_version_key",
                    "-Wl,--undefined=beta_fn_wheel_timeout,--undefined=beta_rgb_wired_suspend",
                    "-Wl,--undefined=beta_usb_wired_resume", "-Xlinker", "-T", "-Xlinker",
                    SRC / "device" / "stock_extension.ld", "-Xlinker", "-Map", "-Xlinker",
                    out / "stock_extension.map", *objects, "-o", elf], check=True)
    for bank in BANKS:
        subprocess.run([objcopy, "-O", "binary", "--only-section=." + bank, elf, out / (bank + ".bin")],
                       check=True)
    if verify_release:
        for filename, expected in STABLE_HASHES.items():
            actual = hashlib.sha256((out / filename).read_bytes()).hexdigest()
            if actual != expected:
                raise ValueError(f"{filename}: expected SHA-256 {expected}, got {actual}")
    return out


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, help="output directory (default: build next to this script)")
    parser.add_argument("--verify-release", action="store_true", help="check all six stable 1.5.1 output hashes")
    args = parser.parse_args()
    print(build_arm(args.out, verify_release=args.verify_release))
