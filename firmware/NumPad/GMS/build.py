"""Build the MEDVED NumPad GMS image from source with Clang/LLD."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
from source.prepare_geometry import prepare_geometry

ROOT = Path(__file__).resolve().parent
FIRMWARE = ROOT / "source" / "firmware"
RELEASE = "GMS_stable_1.5"
RELEASE_SHA256 = "dc9b494b043d01c010a1e4f7448e16758d6818f74a80d00689719c1b22939201"
OPTIONS = [
    "--target=arm-none-eabi", "-mcpu=cortex-m0", "-mthumb", "-Os",
    "-ffreestanding", "-fno-builtin", "-fno-unwind-tables", "-fno-asynchronous-unwind-tables",
    "-Wall", "-Wextra", "-Werror", "-fstack-usage", "-fno-stack-protector",
    "-fdata-sections", "-ffunction-sections",
]
# The original linker script selects code banks by object name. Input order is
# part of the reproducible layout within each bank.
UNITS = [
    "numpad/udiv.c", "numpad/num_keys.c", "numpad/num_peer.c", "numpad/num_usb.c",
    "numpad/num_runtime.c", "numpad/rgb.c", "numpad/num_effect.c", "numpad/num_effect_store.c",
    "compat/num_stock.c", "numpad/hardware/startup.S", "numpad/hardware/num_platform_sn32.c",
    "numpad/hardware/num_usb_sn32.c", "numpad/hardware/num_bindings.c",
    "numpad/hardware/num_rgb_sn32.c", "numpad/hardware/num_rgb_storage_sn32.c",
    "shared/lamp_array.c", "numpad/lamp_num.c", "numpad/num_identity.c",
    "numpad/num_storage_layout.c", "numpad/num_key_events.c",
]


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--output-dir", type=Path, default=ROOT / "build")
    cli.add_argument("--verify-release", action="store_true", help="require the exact stable 1.5 SHA-256")
    args = cli.parse_args()
    build = args.output_dir.resolve()
    build.mkdir(parents=True, exist_ok=True)
    env = os.environ.copy()
    if env.get("LLVM_BIN"):
        env["PATH"] = str(Path(env["LLVM_BIN"]).resolve()) + os.pathsep + env.get("PATH", "")
    tools = {}
    for name in ("clang", "ld.lld", "llvm-objcopy"):
        path = shutil.which(name, path=env.get("PATH"))
        if not path:
            cli.exit(1, f"Missing {name}. Set LLVM_BIN or put LLVM tools on PATH.\n")
        tools[name] = path
    generated, includes = prepare_geometry(build)
    core = sorted(p for p in (FIRMWARE / "medved").iterdir() if p.suffix in (".c", ".S"))
    units = [(FIRMWARE / name, "") for name in UNITS]
    units.extend((path, "nfx_") for path in [*core, *generated])
    objects = []
    for source, prefix in units:
        obj = build / (prefix + source.stem + ".o")
        subprocess.run([tools["clang"], *OPTIONS, *("-I" + str(path) for path in includes),
                        "-c", source, "-o", obj], cwd=build, env=env, check=True)
        objects.append(obj)

    elf = build / (RELEASE + ".elf")
    linker_script = FIRMWARE / "numpad" / "hardware" / "sn32f248b.ld"
    subprocess.run([tools["clang"], *OPTIONS, "-nostdlib", "-fuse-ld=lld",
                    "--ld-path=" + tools["ld.lld"], "-Wl,--gc-sections,--no-undefined,--build-id=none",
                    "-Xlinker", "-T", "-Xlinker", linker_script, "-Xlinker", "-Map",
                    "-Xlinker", build / "image.map", *objects, "-o", elf],
                   cwd=build, env=env, check=True)
    with tempfile.TemporaryDirectory(dir=build) as staging:
        raw = Path(staging) / (RELEASE + ".nmd")
        subprocess.run([tools["llvm-objcopy"], "-O", "binary", "--gap-fill=0x00", elf, raw],
                       cwd=build, env=env, check=True)
        image = raw.read_bytes()
        if len(image) != 65536 or image[-4:] != bytes.fromhex("5555aaaa"):
            cli.exit(1, "Invalid NumPad GMS image size or ISP marker.\n")
        digest = hashlib.sha256(image).hexdigest()
        if args.verify_release and digest != RELEASE_SHA256:
            cli.exit(1, f"Release mismatch. Expected {RELEASE_SHA256}, got {digest}.\n")
        destination = build / raw.name
        raw.replace(destination)
    print(f"{digest}  {destination}")


if __name__ == "__main__":
    main()
