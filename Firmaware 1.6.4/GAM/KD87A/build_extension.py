"""Compile the stable KD87A GAM ARM extension from this source snapshot."""

import argparse
from pathlib import Path
import subprocess


ROOT = Path(__file__).resolve().parent
VERSION = "GAM_stable 1.6.4"
ARM_FLAGS = ("--target=armv6m-none-eabi", "-mcpu=cortex-m0", "-mthumb")
SOURCE = ROOT / "source"
GENERATED = ROOT / "generated"
MACRO = ROOT / "shared" / "macro20"
RGB = ROOT / "shared" / "rgb"
CLANG64 = Path("C:/msys64/clang64/bin")


def source_paths():
    # Production link order, including the scan and USB interrupt handlers.
    for filename in (
        "source/stock_hooks.S",
        "source/version_screen.c",
        "source/revisions/GAM_stable_1.5.1/macro_kd.c",
        "source/fn_actions.c",
        "source/revisions/GAM_beta_0.0.169/fn_storage.c",
        "source/key_remap.c",
        "source/revisions/GAM_beta_0.0.168/fn_wire.c",
        "source/rgb_control.c",
        "source/revisions/GAM_stable_1.5.1/rgb_storage.c",
        "source/revisions/GAM_beta_0.0.153/rgb_engine.c",
        "source/revisions/GAM_beta_0.0.152/calculator.c",
        "source/revisions/GAM_beta_0.0.152/game_runtime.c",
        "source/revisions/GAM_beta_0.0.169/game_storage.c",
        "source/revisions/GAM_beta_0.0.152/game_tile.c",
        "source/device_ram.c",
        "source/crc32.c",
        "source/nor_bus.c",
        "source/lcd_frame.c",
        "source/revisions/GAM_stable_1.5.1/profile_playback.c",
        "source/revisions/GAM_stable_1.5.1/animation_playback.c",
        "source/clock_frames.c",
        "source/revisions/GAM_stable_1.5.1/nor_task.c",
        "source/revisions/GAM_stable_1.5.1/nor_clear.c",
        "source/revisions/GAM_stable_1.5.1/settings_journal.c",
        "source/revisions/GAM_stable_1.5.1/external_layout.c",
        "source/lcd_assets.c",
        "source/revisions/GAM_stable_1.5.1/lcd_theme.c",
        "source/revisions/GAM_stable_1.5.1/windows_lighting.c",
        "source/lamp_usb.c",
        "source/lamp_descriptors.c",
        "shared/macro20/macro20_player.c",
        "shared/macro20/macro20_store.c",
        "shared/macro20/macro20_trigger.c",
        "shared/macro20/macro20_reports.c",
        "source/matrix_fast.S",
        "source/rgb_publish.S",
        "source/lamp_hooks.S",
        "source/basic_effects.c",
        "source/codec.c",
        "source/effects.c",
        "source/lifecycle.c",
        "source/radar.c",
        "shared/rgb/core/src/rgb_angle.c",
        "shared/rgb/core/src/rgb_curve.c",
        "shared/rgb/core/src/rgb_geometry.c",
        "shared/rgb/core/src/rgb_paths.c",
        "shared/rgb/core/src/ripple.c",
        "source/snake.c",
        "shared/rgb/core/src/spatial_cells.c",
        "source/stars.c",
        "source/lamp_array.c",
        "shared/rgb/src/kd_board_data.c",
        "shared/rgb/src/kd_lamp_data.c",
        "shared/rgb/src/kd_runtime_support.c",
        "shared/rgb/hal/kd_runtime_abi.S",
        "source/reactive_patterns.c",
        "source/scan_period.S",
        "source/usb_irq_events.S",
    ):
        yield ROOT / filename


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
    elf = output / "stock_extension.elf"
    run(
        "-nostdlib", "-fuse-ld=lld",
        "-Wl,--no-undefined,--build-id=none,--gc-sections,--entry=beta_version_key",
        "-Wl,-T," + str(SOURCE / "stock_extension.ld"),
        "-Wl,-Map," + str(output / "stock_extension.map"),
        *objects, "-o", elf,
    )
    print(elf)


if __name__ == "__main__":
    main()
