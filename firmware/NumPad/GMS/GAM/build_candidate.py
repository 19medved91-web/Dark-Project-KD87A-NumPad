"""Build the NumPad GAM USER image from the checked-out sources."""

import argparse
import os
from pathlib import Path
import subprocess
import sys

sys.dont_write_bytecode = True

ROOT = Path(__file__).resolve().parent
SOURCE = ROOT / "source"
FIRMWARE = SOURCE / "firmware"
HARDWARE = FIRMWARE / "numpad/hardware"
BUILD = ROOT / "build"
OUTPUT = ROOT / "release/GAM_stable_1.5.nmd"

FLAGS = (
    "--target=arm-none-eabi", "-mcpu=cortex-m0", "-mthumb", "-Os",
    "-ffreestanding", "-fno-builtin", "-fno-unwind-tables",
    "-fno-asynchronous-unwind-tables", "-Wall", "-Wextra", "-Werror",
    "-fstack-usage", "-fno-stack-protector", "-fdata-sections", "-ffunction-sections",
)

# The order matters for the linked image. It follows the production build.
UNITS = (
    "numpad/udiv.c", "numpad/num_keys.c", "numpad/num_peer.c", "numpad/num_usb.c",
    "numpad/num_runtime.c", "numpad/rgb.c", "numpad/num_effect.c",
    "numpad/num_effect_store.c", "compat/num_stock.c", "numpad/hardware/startup.S",
    "numpad/hardware/num_platform_sn32.c", "numpad/hardware/num_usb_sn32.c",
    "numpad/hardware/num_bindings.c", "numpad/hardware/num_rgb_sn32.c",
    "numpad/hardware/num_rgb_storage_sn32.c", "shared/lamp_array.c",
    "numpad/lamp_num.c", "numpad/num_identity.c", "numpad/num_storage_layout.c",
    "numpad/num_key_events.c",
)


def build(llvm_bin):
    # Use the same generated geometry and image validator as the release build.
    sys.path.insert(0, str(SOURCE))
    from prepare_geometry import prepare_geometry
    from firmware.numpad.hardware.validate_image import validate

    def run(tool, *args, capture_output=False):
        if llvm_bin is not None:
            suffix = ".exe" if os.name == "nt" else ""
            tool = str(llvm_bin / (tool + suffix))
        return subprocess.run(
            [tool, *map(str, args)], cwd=BUILD, check=True, text=True,
            capture_output=capture_output,
        ).stdout

    BUILD.mkdir(exist_ok=True)
    generated, includes = prepare_geometry(BUILD)
    effects = sorted(
        path for path in (FIRMWARE / "medved").iterdir() if path.suffix in (".c", ".S")
    )
    effects.extend(generated)
    sources = [FIRMWARE / unit for unit in UNITS]
    sources.extend(effects)
    objects = []
    include_flags = ["-I" + str(path) for path in includes]
    for source in sources:
        prefix = "nfx_" if source in effects else ""
        obj = BUILD / (prefix + source.stem + ".o")
        if obj in objects:
            raise RuntimeError(f"Two source files would produce {obj.name}")
        run("clang", *FLAGS, *include_flags, "-c", source, "-o", obj)
        objects.append(obj)

    elf = BUILD / (OUTPUT.stem + ".elf")
    run(
        "clang", *FLAGS, "-nostdlib", "-fuse-ld=lld", "-Wl,--gc-sections",
        "-Wl,--no-undefined,--build-id=none", "-Wl,-T," + str(HARDWARE / "sn32f248b.ld"),
        "-Wl,-Map," + str(BUILD / "image.map"), *objects, "-o", elf,
    )
    if run("llvm-nm", "-u", elf, capture_output=True).strip():
        raise RuntimeError("Linked firmware contains undefined symbols")

    raw = BUILD / "image.raw"
    run("llvm-objcopy", "-O", "binary", "--gap-fill=0xff", elf, raw)
    OUTPUT.parent.mkdir(exist_ok=True)
    result = validate(elf, raw, OUTPUT, BUILD / "IMAGE_VALIDATION.json")
    OUTPUT.with_suffix(".nmd.sha256").write_text(
        f"{result['sha256']}  {OUTPUT.name}\n", encoding="ascii"
    )


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--llvm-bin", type=Path, help="LLVM bin directory (defaults to PATH)")
    options = parser.parse_args()
    build(options.llvm_bin.resolve() if options.llvm_bin is not None else None)
