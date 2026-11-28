"""Compile the stable KD87A GAM ARM extension from this source snapshot."""

import argparse
from pathlib import Path
import subprocess


ROOT = Path(__file__).resolve().parent
VERSION = "GAM_stable_1.5.1"
ARM_FLAGS = ("--target=armv6m-none-eabi", "-mcpu=cortex-m0", "-mthumb")
SOURCE = ROOT / "source"
GENERATED = ROOT / "generated"
MACRO = ROOT / "shared" / "macro20"
RGB = ROOT / "shared" / "rgb"
CLANG64 = Path("C:/msys64/clang64/bin")


def source_paths():
    names = (
        "version_screen", "macro_kd", "fn_actions", "fn_storage", "key_remap", "fn_wire",
        "rgb_control", "rgb_storage", "rgb_engine", "calculator", "game_runtime", "game_storage",
        "game_tile", "device_ram", "crc32", "nor_bus", "lcd_frame", "profile_playback",
        "animation_playback", "clock_frames", "nor_task", "nor_clear", "settings_journal",
        "external_layout", "lcd_assets", "lcd_theme", "windows_lighting", "lamp_usb",
        "lamp_descriptors",
    )
    yield from (SOURCE / f"{name}.c" for name in names)
    yield from (MACRO / f"macro20_{name}.c" for name in ("player", "store", "trigger", "reports"))
    yield from (SOURCE / name for name in ("matrix_fast.S", "rgb_publish.S", "lamp_hooks.S"))
    names = (
        "basic_effects", "codec", "effects", "lifecycle", "radar", "rgb_angle", "rgb_curve",
        "rgb_geometry", "rgb_paths", "ripple", "snake", "spatial_cells", "stars", "lamp_array",
    )
    for name in names:
        filename = f"{name}.c"
        adapted_source = GENERATED / filename
        yield adapted_source if adapted_source.is_file() else RGB / "core" / "src" / filename
    yield from (RGB / "src" / f"kd_{name}.c" for name in ("board_data", "lamp_data", "runtime_support"))
    yield RGB / "hal" / "kd_runtime_abi.S"
    yield SOURCE / "reactive_patterns.c"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--toolchain", type=Path, help="Directory containing clang and LLD")
    args = parser.parse_args()
    toolchain = args.toolchain or (CLANG64 if CLANG64.is_dir() else None)
    clang = toolchain / "clang" if toolchain else "clang"
    output = ROOT / "build"
    output.mkdir(exist_ok=True)
    include_paths = [GENERATED, MACRO, RGB / "core" / "include", RGB / "include"]

    def run(*flags):
        subprocess.run([clang, *ARM_FLAGS, *flags], check=True)

    def compile_source(source):
        obj = output / f"{source.stem}.o"
        flags = []
        if source.suffix == ".c":
            optimization = "-O2" if source.stem == "game_tile" else "-Oz"
            flags = [
                optimization, "-std=c11", "-ffreestanding", "-fno-builtin", "-fno-unwind-tables",
                "-ffunction-sections", "-fdata-sections", "-fno-asynchronous-unwind-tables",
                "-Wall", "-Wextra", "-Werror", "-fstack-usage", f'-DFIRMWARE_VERSION="{VERSION}"',
            ]
            for path in include_paths:
                flags.extend(("-I", path))
        run(*flags, "-c", source, "-o", obj)
        return obj

    objects = [compile_source(source) for source in source_paths()]
    hooks = compile_source(SOURCE / "stock_hooks.S")
    elf = output / "stock_extension.elf"
    run(
        "-nostdlib", "-fuse-ld=lld",
        "-Wl,--no-undefined,--build-id=none,--gc-sections,--entry=beta_version_key",
        "-Wl,-T," + str(SOURCE / "stock_extension.ld"),
        "-Wl,-Map," + str(output / "stock_extension.map"),
        hooks, *objects, "-o", elf,
    )
    print(elf)


if __name__ == "__main__":
    main()
