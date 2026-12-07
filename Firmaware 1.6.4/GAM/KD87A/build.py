"""Build the stock-derived KD .md candidate and record its static evidence."""

import csv
import hashlib
import json
from pathlib import Path
import re
import struct
import subprocess
import zlib

from PIL import Image, ImageDraw, ImageFont
from prune_display import AUDIT, prune_display
from prune_obsolete import prune_obsolete
from prune_keyed_glyphs import prune_keyed_glyphs
from prune_ascii_text import prune_ascii_text
from prune_stock_leftovers import prune_stock_leftovers
from prune_ep3 import prune_ep3
from prune_retired_io import prune_retired_io
from prune_gpio_serial import prune_gpio_serial
from prune_inactive_helpers import prune_inactive_helpers
from prune_detached_stock import MATRIX_KEEP_RANGES, USB_FIFO_KEEP_RANGES, prune_detached_stock
from prune_uart import prune_uart
from build_rgb import RGB_ENGINE_INCLUDES, RGB_ENGINE_SOURCES, make_rgb_bank_map, prepare_rgb_sources


ROOT = Path(__file__).resolve().parent
TOOLCHAIN = Path("C:/msys64/clang64/bin")
STOCK_SHA256 = "ea05e5a2c452da8e1ecdb77a16eb1d867c7942999ca4c60eb7ccd787d2efd8b0"
PATCH_REFERENCE_SHA256 = "9e2de7a3ce1f7271e123e2856ccd6f7bc168a471a500e858bd42cf787138612f"
PREVIOUS_SHA256 = "2b0f95f0bb40c43fefbfeaa04515260b2567bc0453b2671b451e4bef3bc19ad2"
EP3_PARENT_SHA256 = "655120acee09c61031ee097645fa744a2faecd6c2219c6272ffda2da023d1ed3"
RETIRED_IO_PARENT_SHA256 = "7feab69165adb9ce3aa962d435c3b789b70d3f058c9f3d754c18529a4aaaa86c"
MATRIX_CLEANUP_PARENT_SHA256 = "0dff56db606b4bb4fedfffcdd2d139e53f18d0bb40ca16a5c626682305a92963"
HELPER_CLEANUP_PARENT_SHA256 = "38a5c1a3da3e003e8d9d23c30d2613897646f106f6a186ce83884f867ee80871"
RTC_CLEANUP_PARENT_SHA256 = "57397d8bf6a6b1e9cf1cf573c26335eacc7e4460d2685ee6bba7b299333802f0"
DETACHED_STOCK_PARENT_SHA256 = "db08c5bdac59981f8fd56c86dca8c497401ca6bd978f90f07b0fe34da9cf5ea8"
THEME_PARENT_SHA256 = "f4aa9aa4c1755424ec8d2d5c0943a8cb24ac005950d5ad43f87d5e3b1d404f23"
THEME_TRANSPORT_PARENT_SHA256 = "2eb718caab2b253f3b5af7bf6c7d0acfb58d2f3a9a89e626d600b27ecff4cd10"
INDICATOR_PARENT_SHA256 = "0ba766d399a2580fd7012d2883063d2696f941ee7fc3c8da491010f22f8efb34"
COLON_PARENT_SHA256 = "bf1e6dd61e6f2acbc32bc28a2c18ebfebf9a7541016b5aedb352339c5e4b2375"
CLOCK_REFRESH_PARENT_SHA256 = "244647114d628918b7744c3ba66fe3ee2362ac93aee2b5d9112773fd1e8a9be2"
COLON_CADENCE_PARENT_SHA256 = "7345e6800e681d83cea3d7b52eb04e2adec47e73898fcaca6ea79ef7cb773da8"
FULL_BREATH_PARENT_SHA256 = "57d3e6766136cfc65d99e1a37310be6a3a4acf3cba12aeba141b24ad95aac6dd"
BEAR_PHASE_PARENT_SHA256 = "46e75191ffb971c72f328e4d56cfc857fceb52f947ea5ce5992357226b930d48"
EXACT_BEAR_PARENT_SHA256 = "1c16e637701a2b1e0c919799276f7838cbb91aa8343f75d7b0e31243b32d73c6"
FAST_BEAR_PARENT_SHA256 = "e1420d81f27ec54580e53250826b6846b829ff38c863815d80f4e7d1cce82ded"
PREPARED_BEAR_PARENT_SHA256 = "3735cb0983a63532abb2e0f8bd3b6fb3342de2307c4851b7079ef3053db947b8"
FULL_CLEAN_PARENT_SHA256 = "719f9c2f941a794476c0ffc3a608171974b639cf90ba4ebf8cbd96a0b3e0fccc"
CLEAN_DISPLAY_PARENT_SHA256 = "d977ce893107f92cd7650a7362c2463aea9cc9f2e9184e41281c1ff8a38f40af"
BASE_COLON_PARENT_SHA256 = "f8f9cc756ed551a50267751e668b292a86a6397ed29c6ae6581943c66fa1c7bf"
VOLATILE_CLEAR_PARENT_SHA256 = "2cee1732cb33d2811d323599353090f7be1fe48c5fb65c8781c2182b8a409556"
CLOCK_DIVIDER_PARENT_SHA256 = "4bc0ebcb32b850ccc367b549d98d0d7d6bda90e6275757f5fa0b92909fad8394"
THEME_ANIMATION_PARENT_SHA256 = "90267f905934c41a4b7e136f0198fef6b56b026f6446cd23e7e4bf777a7b9027"
THEME_MOTION_PARENT_SHA256 = "98e9964e1c7b2ea94b0cb876ebdaf13fd9e8053cac51d26858b6a6a7c8069b05"
FAST_THEME_TRANSFER_PARENT_SHA256 = "6cfe55ff50f32a8bc75d1a4c2db3e7ad1c7927669e18a4a1f0770d9aa133ba92"
PROFILE_DMA_PARENT_SHA256 = "4d8b3d42ddedb14ede3a07460c4ae166cac540a91a0da94d84be0dfd809ef68a"
THEME_WINDOW_PARENT_SHA256 = "245c8b67ea01e43c4b6cf46cd95a717beb9cdbd9970383f6cef85e34c165ba17"
LCD_DRAIN_PARENT_SHA256 = "7501a9731a52ef08af74378f533e2525b14824a01922eb0d9b67ed1f4ea19fe8"
COLOR_STREAM_PARENT_SHA256 = "a32bcb520e8dd00cbc5c94b824394a8ee7fe9d493781bfb01f849f01dd492565"
THEME_RECEIPT_PARENT_SHA256 = "13cb8c5552d1e3f73a0e2721a9213b95510b6617b0680f230ccac9452760ae68"
PIXEL_PHASE_PARENT_SHA256 = "abafbbca022ef94ffdf6012f34e56a03feddc10284137552e21b36f3e53fb41c"
FRAME_REWRITE_PARENT_SHA256 = "6e57868c2fde7be585dbb6b03cd9a5fc98843c2d5798091fa56828dfcb8f6086"
RECEIPT_LIFETIME_PARENT_SHA256 = "7f13fdb292d5dcf1b5378c188a46d5d2184eaa74f26d9807cbf435f6200c1e66"
COMPACT_PARENT_SHA256 = "eee15602b21b062773f117cce1ca66dc5087414e65ef0fd5dee7b45700437f1c"
ARTIFACT_PARENT_SHA256 = "c2e2d8df7b3ab56af76dd1b01ddf6d1f882278408d6fe13d47964efa7481cde6"
GENERIC_PARENT_SHA256 = "941985c7b1410c02e69c06dd7aec4c887559c1c31301952307d983f5890f3993"
OSD_UPDATE_PARENT_SHA256 = "462a4e4c270e60ed76987c870e80a9d0a869d3307a1847df5c0c8a6d2e2456ab"
SPEED_PARENT_SHA256 = "90c2e8dc0a8fb32db4c7dab67541fcce49d4dd892d24e889f8bcd04c4e3eeac9"
OSD_PARENT_SHA256 = "cf8b5c6d533cbfc08d67c3040506f3bf7e532ffad28bdc432c546b75ea812a15"
HARDWARE_SWITCH_PARENT_SHA256 = "dba2779cc20b968ae9383a98685e437013cca7f56c6cfaa81cebf1919f0bc06e"
HARDWARE_SWITCH_APPROVED_SHA256 = "6a51dbf9f4e72094106eea3eaf4ca09c02702463eeab87dee09b4b7bf96609ed"
NUMLOCK_PARENT_SHA256 = "1efa347affa5353ff2a5f2926ad94f2f080b3cb55eb1b5d067622cf2fc1588d3"
MOVIE_PROFILES_PARENT_SHA256 = "c3c69f958287937a870c03e7949919fbe2d1c613cb2f9ce435d547c59670dbae"
HARDWARE_SWITCH_INPUT_RANGES = ((0x2148, 0x21B6), (0x221C, 0x22AE),
                                (0x22FC, 0x2374), (0x830, 0x838), (0x2548, 0x2554))
IMAGE_BYTES = 0x40000
CODE_BYTES = 0x37C00
EXTENSION_START = 0x19400
EXTENSION_END = 0x37C00
GAME_TILE_START = 0x1421C
GAME_HOST_START = 0x17E80
OLD_GAME_HINT_ADDRESS = 0x19000
GAME_HINT_ADDRESS = 0x19120
GAME_HINT_REGION_END = 0x19358
BCD_DEVICE_ADDRESS = 0x7FF8
USB_PRODUCT_ADDRESS = 0x131E6
STOCK_USB_PRODUCT = "DP-KD-87A-000101-GMS"
GAM_USB_PRODUCT = "DP-KD-87A-000101-GAM"
GAM_PARENT_SHA256 = "e07de4104c579b7b4a5caed337ef83a294523323886a16af1f3f73037611b2a0"
GAM_BETA_128_SHA256 = "2be4bb48e160b6e832bc142b99969f2d1ecdb7f67dff4dcfde9c4775c6566abb"
HEADER_BYTES = 96
BOARD_ID = 0x4B440001
STOCK_LAYOUT = 5
MARKER = bytes.fromhex("5555aaaa")
FONT_PATH = Path("C:/Windows/Fonts/times.ttf")
RESET_PROMPT = ("Fn+Del", "3 сек. для сброса")
LCD_NOTICE = "Используй ПО"
TEXT_SIZE = 27
AUDIT_PARENT_SHA256 = "cf5d668d9ce94c1af48b78e9f398fb152048686b340d723605a8624516f0e536"
AUDIT_SOURCE_SCOPE = {
    "build.py", "source/fn_actions.c", "source/key_remap.c", "source/key_remap.h",
    "source/fn_bindings.h", "source/fn_wire.c", "source/rgb_engine.c",
    "source/lcd_assets.c", "source/macro_kd.c", "source/version_screen.c",
    "source/profile_playback.c", "source/profile_playback.h",
}
STABLE_PARENT_SHA256 = "a4631f0013cf5117eb4a65ed25960a23c2ac6a20497b55b955a8caf4b05ecd2d"
CALCULATOR_PARENT_SHA256 = "16759b8e7de0800330b7c98df0265713d344db65418fc4dc94c46b347352b924"
CALCULATOR_PARENT_ELF_SHA256 = "5485f436bb981dc75078e5b98a00406032a61d91103a71484217d76723a22001"
CALCULATOR_83_SHA256 = "ee556f79a3d33845addfbbeaef68927b281deb2e8c3f070b1d718d294755be30"
CALCULATOR_83_ELF_SHA256 = "d13af7daa9e27b129f6418b665a898e6794719c0c90ca4cbc1a12f7c99484e8a"
GAME_BASELINES = {
    "stable 1.0.md": CALCULATOR_PARENT_SHA256,
    "kd_stable 1.1.md": "184167b6ec8528e67ddbced381149693700514dcd2b0ef6001e7d4604efbb41e",
    "beta_0.0.85.md": "319d868c7e5413c2b375f4d5e0e13925de0a216ff88e258ccbc0e8f29558b836",
    "beta_0.0.86.md": "238eb7684e59a52056ce55145e8a5b4bb3c3803f40ec3d974ced074035cb0d39",
}
GAME_TRANSFER_PARENT_SHA256 = "bd4559bb4786fdeeac73137fa67abba056070f1337564090533015566036b94b"
GAME_RECOVERY_SHA256 = "707c210c9c37a72bdc3478eea1d30e172151a64a81959a1ad65000c2bf169fd1"
GAME_STREAM_PARENT_SHA256 = "10c521214373b19ff3588f8c089ee7dacf61dc1e9c5b93ea1d369f53836433db"
GAME_DENSE_PARENT_SHA256 = "f6bad50233ffc3fa57b279ad9a74a0bec3df0297f38556b4da116e558811dfc0"
GAME_EXIT_PARENT_SHA256 = "50ca89d00013d652d8aa832bc5ad4e968ab418f8dd0069cab47ab67fd963b8e3"
GAME_PAUSE_PARENT_SHA256 = "8e9eb1e461db2905ebc2482b88b0fd72120ff5ca8f7003ca0d67c7ca2959a8d8"
GAME_SCROLL_PARENT_SHA256 = "bf2f668e461743f60e4ba1dcd82f9c8b0729c15192c6ed9c4c2a159919b23882"
GAME_PREPARED_PARENT_SHA256 = "5d661b294c9054df07a56b584dd3c6aab9c1429fef403db3616ac707d6f49feb"
GAME_PIPE_PARENT_SHA256 = "bc1383d3da3374d62282a48b5365c95cced7dc9df4d526673f6998d8f53e1e68"
GAME_BATCH_PARENT_SHA256 = "0734c4d81c02bb8a9299b6aea3ac36fe60e7836c119e8be58ef2119aeacf2ffe"
GAME_LEVEL_PARENT_SHA256 = "94fd1cedff15efc8da9d10a512352dcc061418e4b850e847f6c76738a89deb09"
GAME_BLOCK_PARENT_SHA256 = "fb4f89e08e8793c84492f6a51726258052b95c02dbcb3c389cb27b611c59b757"
GAME_ENGINE_PARENT_SHA256 = "47ecdb52a1cdeb571d661a3f91b99cd5670f1a4a0eac21d10ad58753fdd9fc59"
STABLE_1_2_PARENT_SHA256 = "014214518a43bf5606bf0aa440aac6a0ca7e7a11ade29f6f903cc538c205383f"
GAME_UNCHANGED_ROWS_PARENT_SHA256 = "8615d40a81dd9ac9e755f75d03b674574fdd04ff8f4d213366f58dca96cf1175"
GAME_LCD_RETRY_PARENT_SHA256 = "889169d23aa0f5f5b0ba21338890a4f5dcf00d77cd12f65486d9f567102a58ac"
GAME_SCRATCH_PARENT_SHA256 = "e4a47534b01ebd9b2fbc166d4e6d7b488b31115e2be8018a1f9a5b34f00cc318"
GAME_ROW_PARENT_SHA256 = "e6b135f6f37eb523f04872bc9f4f175bd15d56db4231343622bd786a078fd686"
GAME_OUTPUT_PARENT_SHA256 = "406da20003f7ea75210622e996a124d311b7ff7c1c5d7443ce288386ba62aa06"
GAME_PACING_PARENT_SHA256 = "f906cbaae8f70be1c348e786eacbddce033066b1a70d3745acde6741a93bfbea"
GAME_FRAME_PARENT_SHA256 = "95d6bfa4292b6e8ee2cc46a607deae26fef58da55d780db5e3f3da34ea739e27"
GAME_SPI_PARENT_SHA256 = "01beff9b9b1d82c245071c10c7ac2a386553e166e3bbdfedd3c073bc38b97b64"
GAME_TILE_PARENT_SHA256 = "bab6d6e908952d5905dba609aadc0e77d16928a31c2e2eb270920eb4bc260a38"


def require(condition, reason):
    if not condition:
        raise SystemExit(reason)


def run(tool, *arguments):
    return subprocess.run(
        [str(TOOLCHAIN / (tool + ".exe")), *map(str, arguments)],
        check=True, stdout=subprocess.PIPE, text=True, encoding="utf-8",
    ).stdout


def thumb_bl(address, target):
    displacement = target - address - 4
    require(displacement % 2 == 0 and -(1 << 24) <= displacement < (1 << 24),
            "Thumb BL target out of range")
    bits = displacement & 0x1FFFFFF
    sign = bits >> 24
    j1 = 1 ^ ((bits >> 23) & 1) ^ sign
    j2 = 1 ^ ((bits >> 22) & 1) ^ sign
    return struct.pack("<HH", 0xF000 | (sign << 10) | ((bits >> 12) & 0x3FF),
                       0xD000 | (j1 << 13) | (j2 << 11) | ((bits >> 1) & 0x7FF))


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def extension_symbols(elf):
    symbols = {}
    for line in run("llvm-nm", "-n", elf).splitlines():
        match = re.fullmatch(r"([0-9a-fA-F]+) [Tt] (\w+)", line)
        if match:
            symbols[match[2]] = int(match[1], 16)
    return symbols


RGB_USB_SLEEP_GATES = {
    0x234: ("beta_rgb_idle_guard", 0x2E0, bytes.fromhex("e2490020")),
    0x30C: ("beta_rgb_suspend_guard", 0x36A, bytes.fromhex("08880028")),
}


def prove_usb_rgb_objects(objects, hooks):
    parent = ROOT.parent / "GAM_beta_0.0.132" / "build"
    changed = {
        obj.name for obj in objects
        if obj.read_bytes() != (parent / obj.name).read_bytes()
    }
    require(changed == {"version_screen.o", "lcd_assets.o"},
            f"Unexpected GAM stable promotion changes in ARM objects: {sorted(changed)}")
    require(hooks.read_bytes() == (parent / hooks.name).read_bytes(), "Existing native hooks changed")
    return sorted(changed)


def prove_native_prefix(previous, image, parent_elf, elf, symbols, revision):
    require(sha256(parent_elf.read_bytes()) ==
            "1405b4d15fb52e69379981e951b6e62a05d1a6b118dae21cadf4c07810613768",
            "Wrong linked GAM beta_0.0.132 checkpoint")
    bytes_before = bytearray(previous[HEADER_BYTES:HEADER_BYTES + EXTENSION_START])
    struct.pack_into("<H", bytes_before, BCD_DEVICE_ADDRESS, revision)
    previous_symbols = extension_symbols(parent_elf)
    redirects = {site: gate[0] for site, gate in RGB_USB_SLEEP_GATES.items()}
    redirects[0x4DC] = "beta_theme_movie_tick"
    for site, name in redirects.items():
        require(bytes_before[site:site + 4] == thumb_bl(site, previous_symbols[name]),
                f"Wrong predecessor for {name}")
        bytes_before[site:site + 4] = thumb_bl(site, symbols[name])

    # The game sections and native BOOT wrappers retain their addresses.
    # Only a BL immediate to the same relocated function may differ.
    old_sections, new_sections = allocated_sections(parent_elf), allocated_sections(elf)
    def calls(path, section):
        listing = run("llvm-objdump", "-d", "--section=" + section, path)
        return {int(pc, 16): (int(target, 16), name) for pc, target, name in re.findall(
            r"^\s*([0-9a-f]+):\s+[0-9a-f]{4}\s+[0-9a-f]{4}\s+bl\s+0x([0-9a-f]+) <([^>]+)>",
            listing, re.M)}

    for section, start in ((".game_tile", GAME_TILE_START), (".game_host", GAME_HOST_START)):
        old_data, new_data = bytearray(old_sections[section][2]), new_sections[section][2]
        require(bytes_before[start:start + len(old_data)] == old_data, f"Parent {section} differs from ELF")
        before, after = calls(parent_elf, section), calls(elf, section)
        require(before.keys() == after.keys(), f"Different call sites in {section}")
        for pc, (old_target, old_name) in before.items():
            target, name = after[pc]
            pos = pc - start
            require(name == old_name and old_data[pos:pos+4] == thumb_bl(pc, old_target),
                    f"Changed game call in {section} at {pc:#x}")
            old_data[pos:pos+4] = thumb_bl(pc, target)
        require(old_data == new_data, f"Game machine code changed in {section}")
        bytes_before[start:start + len(new_data)] = new_data
    if image[:EXTENSION_START] != bytes_before:
        differences = [f"{i:#x}" for i, (a, b) in enumerate(zip(image, bytes_before)) if a != b]
        raise SystemExit("USB RGB build changed unrelated native bytes at " + ", ".join(differences[:16]))


def prove_stable_version(beta, code, resources, parent_elf, elf, name, revision):
    def with_sizes(linked):
        return {symbol: (int(address, 16), int(size, 16)) for address, size, symbol in re.findall(
            r"^([0-9a-fA-F]+) ([0-9a-fA-F]+) [TtRr] (\w+)$",
            run("llvm-nm", "-n", "-S", linked), re.M)}

    before, after = with_sizes(parent_elf), with_sizes(elf)
    parent_code = beta[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    for wrapper, offset, callee in (("beta_clean_boot_handoff", 0, None),
                                    ("beta_feature_status_hook", 0, None),
                                    ("beta_boot_notice_hook", 2, "beta_show_boot_notice"),
                                    ("beta_feature_out_hook", 0, "beta_feature_receive")):
        start, size = before[wrapper]
        require(after[wrapper] == before[wrapper], f"BOOT entry changed: {wrapper}")
        expected = bytearray(parent_code[start:start + size])
        if callee:
            pc = start + offset
            require(expected[offset:offset+4] == thumb_bl(pc, before[callee][0]), f"Unexpected BOOT call in {wrapper}")
            expected[offset:offset+4] = thumb_bl(pc, after[callee][0])
        require(code[start:start + size] == expected, f"Native BOOT wrapper changed: {wrapper}")
    at, old_size = before["firmware_version"]
    marker = name.encode("ascii") + b"\0"
    require(parent_code[at:at + old_size] == b"beta_0.0.132\0" and
            after["firmware_version"] == (at, len(marker)) and code[at:at + len(marker)] == marker,
            "Unexpected beta version slot")
    # A 17-byte label and a literal-pool load of 0x1501 cause normal Thumb
    # relocations. Verify the two objects with generated version fields before
    # relocation; every other input object, including BOOT, was compared in full.
    def changed_sections(filename):
        old = allocated_sections(parent_elf.parent / filename)
        new = allocated_sections(elf.parent / filename)
        return {key for key in old.keys() | new.keys() if old.get(key) != new.get(key)}

    validators = ("beta_lcd_assets_init", "beta_lcd_assets_recover_startup",
                  "beta_lcd_assets_request", "beta_lcd_assets_step")
    require(changed_sections("lcd_assets.o") == {".text." + fn for fn in validators} and
            changed_sections("version_screen.o") == {".rodata.firmware_version"},
            "Unexpected changes outside the revision, label and artwork CRC")
    require(before.keys() == after.keys(), "Unexpected change in linked function or data symbols")

    expected_resource = bytearray(beta[HEADER_BYTES + CODE_BYTES:])
    struct.pack_into("<I", expected_resource, 12, revision)
    expected_resource[32:0x1eb] = resources[32:0x1eb]
    struct.pack_into("<I", expected_resource, 20, zlib.crc32(expected_resource[32:]))
    require(resources == expected_resource, "Stable 1.5.1 changed another LCD resource")
    return {"version_literal_address": f"{at:#x}", "resource_validators": list(validators),
            "all_other_object_files_match_beta": True, "resource_geometry_matches_beta": True}


def verify_native_calculator_delta(image, changes, symbols, hint, game_host, game_tile):
    stable = (ROOT / "baseline/stable 1.0.md").read_bytes()[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    prior = (ROOT / "baseline/beta_0.0.83.md").read_bytes()[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    parent = extension_symbols(ROOT / "baseline/stable_1.0_stock_extension.elf")
    prefix = bytearray(image[:EXTENSION_START])
    hint_end = GAME_HINT_ADDRESS + len(hint)
    stable_game = (ROOT / "baseline/kd_stable 1.1.md").read_bytes()[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    require(prefix[GAME_HINT_ADDRESS:hint_end] == hint and
            stable_game[GAME_HINT_ADDRESS:hint_end] == stable[GAME_HINT_ADDRESS:hint_end] == b"\xff" * len(hint),
            "Game prompt must use the audited retired glyph region")
    prefix[GAME_HINT_ADDRESS:hint_end] = stable[GAME_HINT_ADDRESS:hint_end]
    game_host_end = GAME_HOST_START + len(game_host)
    require(prefix[GAME_HOST_START:game_host_end] == game_host and
            prefix[game_host_end:GAME_HINT_ADDRESS] == stable[game_host_end:GAME_HINT_ADDRESS],
            "Unexpected bytes in the game host region")
    prefix[GAME_HOST_START:game_host_end] = stable[GAME_HOST_START:game_host_end]
    game_tile_end = GAME_TILE_START + len(game_tile)
    require(prefix[GAME_TILE_START:game_tile_end] == game_tile and
            prefix[game_tile_end:GAME_HOST_START] == stable[game_tile_end:GAME_HOST_START],
            "Unexpected bytes in the tile compositor region")
    prefix[GAME_TILE_START:game_tile_end] = stable[GAME_TILE_START:game_tile_end]
    tile_parent = (ROOT / "evidence/before/beta_0.0.94.md").read_bytes()[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    relocated = {}
    boot_hooks = {0x19D4: "beta_feature_status_hook", 0x1AAC: "beta_feature_out_hook",
                  0x1A08: "beta_boot_notice_hook", 0x1A18: "beta_clean_boot_handoff"}
    for address, name in boot_hooks.items():
        require(prefix[address:address + 4] == prior[address:address + 4] == tile_parent[address:address + 4] ==
                stable[address:address + 4] == thumb_bl(address, symbols[name]) ==
                thumb_bl(address, parent[name]),
                f"BOOT hook changed at {address:#x}")
    require(prefix[0x14C:0x17C] == prior[0x14C:0x17C] == stable[0x14C:0x17C] == tile_parent[0x14C:0x17C] and
            struct.unpack_from("<I", prefix, 0x158)[0] == 0x1FFF0301,
            "Original SONiX ROM entry changed")
    for first, last, _ in changes:
        if last > EXTENSION_START or prefix[first:last] == stable[first:last]:
            continue
        if first == BCD_DEVICE_ADDRESS and last == first + 2:
            prefix[first:last] = stable[first:last]
            continue
        if first in RGB_USB_SLEEP_GATES:
            name, _, old = RGB_USB_SLEEP_GATES[first]
            require(last == first + 4 and stable[first:last] == old and
                    prefix[first:last] == thumb_bl(first, symbols[name]),
                    f"Unexpected LED sleep hook at {first:#x}")
        elif first == 0x58 and last == first + 4:
            name = "beta_lcd_frame_irq"
            require(prefix[first:last] == struct.pack("<I", symbols[name] | 1) and
                    stable[first:last] == struct.pack("<I", parent[name] | 1),
                    "SPI0 IRQ vector changed handler")
        else:
            require(last == first + 4, f"Unexpected native calculator change at {first:#x}")
            name = next((n for n in parent.keys() & symbols.keys()
                         if ((parent[n] | symbols[n]) & 1) == 0 and
                         stable[first:last] == thumb_bl(first, parent[n]) and
                         prefix[first:last] == thumb_bl(first, symbols[n])), None)
            require(name is not None, f"Native call changed target at {first:#x}")
        prefix[first:last] = stable[first:last]
        relocated[f"{first:#06x}"] = name
    require(prefix == stable[:EXTENSION_START], "Native prefix changed outside the proven relocations, USB revision and game regions")
    return {"stock_rom_entry": "0x1FFF0301",
            "boot_hooks": {f"{site:#06x}": name for site, name in boot_hooks.items()},
            "native_relocations": relocated}


def game_source_scope():
    parent = ROOT.parent / "kd_stable 1.1"
    expected = {path.relative_to(parent).as_posix(): sha256(path.read_bytes())
                for path in (*parent.glob("*.py"), *(parent / "source").rglob("*")) if path.is_file()}
    actual = {path.relative_to(ROOT).as_posix(): sha256(path.read_bytes())
              for path in (*ROOT.glob("*.py"), *(ROOT / "source").rglob("*")) if path.is_file()}
    beta = ROOT.parent / "GAM_beta_0.0.132"
    beta_sources = {p.relative_to(beta).as_posix(): sha256(p.read_bytes())
                    for p in (*beta.glob("*.py"), *(beta / "source").rglob("*")) if p.is_file()}
    require(actual.keys() == beta_sources.keys() and
            {key for key in actual if actual[key] != beta_sources[key]} ==
            {"build.py"},
            "Unexpected changes from GAM beta_0.0.132")
    actual = beta_sources
    previous = ROOT.parent / "GAM_beta_0.0.131"
    previous_sources = {path.relative_to(previous).as_posix(): sha256(path.read_bytes())
                        for path in (*previous.glob("*.py"), *(previous / "source").rglob("*")) if path.is_file()}
    optimization_scope = {"build.py", "build_rgb.py", "source/game_runtime.c", "source/game_tile.c",
                          "source/windows_lighting.c", "source/lamp_usb.c", "source/reactive_patterns.c"}
    require(actual.keys() == previous_sources.keys() and
            {key for key in actual if actual[key] != previous_sources[key]} == optimization_scope,
            "Unexpected changes from GAM beta_0.0.131")
    actual = previous_sources
    release_parent = ROOT.parent / "GAM_stable_1.5"
    parent_sources = {path.relative_to(release_parent).as_posix(): sha256(path.read_bytes())
                      for path in (*release_parent.glob("*.py"), *(release_parent / "source").rglob("*"))
                      if path.is_file()}
    scope = {"build.py", "build_rgb.py", "source/fn_bindings.h", "source/fn_wire.c", "source/key_remap.c",
             "source/rgb_engine.h", "source/rgb_engine.c", "source/windows_lighting.c",
             "source/reactive_patterns.c"}
    require(actual.keys() == parent_sources.keys() and
            {name for name in actual if actual[name] != parent_sources[name]} == scope,
            "Unexpected GAM optimization source scope")
    actual = parent_sources  # Historical checks below apply to the inherited inputs.
    version_parent = ROOT.parent / "GAM_beta_0.0.130"
    version_parent_sources = {path.relative_to(version_parent).as_posix(): sha256(path.read_bytes())
                              for path in (*version_parent.glob("*.py"), *(version_parent / "source").rglob("*"))
                              if path.is_file()}
    require(actual.keys() == version_parent_sources.keys() and
            {name for name in actual if actual[name] != version_parent_sources[name]} == {"build.py"},
            "Stable 1.5 promotion changed firmware sources")
    usb_parent = ROOT.parent / "GAM_beta_0.0.129"
    usb_parent_sources = {path.relative_to(usb_parent).as_posix(): sha256(path.read_bytes())
                          for path in (*usb_parent.glob("*.py"), *(usb_parent / "source").rglob("*"))
                          if path.is_file()}
    usb_scope = {"build.py", "source/rgb_engine.c", "source/stock_hooks.S", "source/stock_extension.ld"}
    require(actual.keys() == usb_parent_sources.keys() and
            {name for name in actual if actual[name] != usb_parent_sources[name]} == usb_scope,
            "GAM USB power change altered unrelated sources")
    actual.update({name: usb_parent_sources[name] for name in usb_scope if name != "build.py"})
    media_parent = ROOT.parent / "GAM_stable_1.4"
    media_parent_sources = {path.relative_to(media_parent).as_posix(): sha256(path.read_bytes())
                            for path in (*media_parent.glob("*.py"), *(media_parent / "source").rglob("*"))
                            if path.is_file()}
    media_scope = {"build.py", "source/fn_actions.c", "source/fn_bindings.h"}
    require(actual.keys() == media_parent_sources.keys() and
            {name for name in actual if actual[name] != media_parent_sources[name]} == media_scope,
            "GAM Fn media build changed unrelated sources")
    actual.update({name: media_parent_sources[name] for name in media_scope if name != "build.py"})
    beta = ROOT.parent / "GAM_beta_0.0.128_reactive"
    beta_sources = {path.relative_to(beta).as_posix(): sha256(path.read_bytes())
                    for path in (*beta.glob("*.py"), *(beta / "source").rglob("*")) if path.is_file()}
    require(actual.keys() == beta_sources.keys() and
            {name for name in actual if actual[name] != beta_sources[name]} == {"build.py"},
            "GAM stable promotion changed unrelated sources")
    stable = ROOT.parent / "GAM_stable_1.3"
    stable_sources = {path.relative_to(stable).as_posix(): sha256(path.read_bytes())
                      for path in (*stable.glob("*.py"), *(stable / "source").rglob("*")) if path.is_file()}
    reactive_scope = {"build.py", "build_rgb.py", "source/reactive_patterns.c", "source/stock_extension.ld"}
    require(actual.keys() == stable_sources.keys() and
            {name for name in actual if actual[name] != stable_sources[name]} == reactive_scope,
            "Reactive repair changed unrelated GAM sources")
    actual.update({name: stable_sources[name] for name in reactive_scope})
    block_scope = {"build.py", "source/game_runtime.c", "source/game_tile.c", "source/game_tile.h",
                   "source/lcd_frame.c", "source/lcd_frame.h", "source/stock_extension.ld"}
    tile_additions = {"source/game_tile.c", "source/game_tile.h"}
    prepared_scope = {"build.py", "source/game_runtime.c", "source/game_storage.c",
                      "source/game_storage.h", "source/nor_bus.c", "source/nor_bus.h",
                      "source/stock_extension.ld"} | tile_additions
    pipe_scope = {"build.py", "source/game_runtime.c", "source/game_storage.c",
                  "source/game_storage.h", "source/nor_bus.c", "source/external_layout.c",
                  "source/stock_extension.ld"}
    additions = {"source/game_storage.c", "source/game_storage.h",
                 "source/game_runtime.c", "source/game_runtime.h"} | tile_additions
    allowed = {"build.py", "source/version_screen.c", "source/fn_wire.c",
               "source/sram_layout.h", "source/lcd_frame.c", "source/lcd_frame.h",
               "source/rgb_control.c", "source/nor_bus.c", "source/nor_bus.h",
               "source/stock_extension.ld", "source/fn_actions.c", "source/key_remap.c",
               "source/key_remap.h", "source/stock_hooks.S", "source/fn_storage.c",
               "source/macro_kd.c", "source/macro_kd.h", "source/lcd_theme.c", "source/lcd_theme.h",
               "source/external_layout.c", "source/external_layout.h",
               "source/nor_task.c", "source/nor_task.h"}
    require(actual.keys() == expected.keys() | additions, "Unexpected game sources")
    changed = {name for name in expected if actual[name] != expected[name]}
    require(changed <= allowed, "Game changes unrelated code: " + str(sorted(changed - allowed)))
    for filename, digest in GAME_BASELINES.items():
        checkpoint = (ROOT / "baseline" / filename).read_bytes()
        require(sha256(checkpoint) == digest, f"Wrong game checkpoint: {filename}")
        require(checkpoint[HEADER_BYTES + GAME_HOST_START:HEADER_BYTES + OLD_GAME_HINT_ADDRESS] ==
                b"\xff" * (OLD_GAME_HINT_ADDRESS - GAME_HOST_START),
                f"Retired game host region is not erased in {filename}")
        require(checkpoint[HEADER_BYTES + GAME_TILE_START:HEADER_BYTES + GAME_HOST_START] ==
                b"\xff" * (GAME_HOST_START - GAME_TILE_START),
                f"Retired tile compositor region is not erased in {filename}")
    tile_checkpoint = (ROOT / "evidence/before/beta_0.0.94.md").read_bytes()
    require(sha256(tile_checkpoint) == GAME_TILE_PARENT_SHA256 and
            tile_checkpoint[HEADER_BYTES + GAME_TILE_START:HEADER_BYTES + GAME_HOST_START] ==
            b"\xff" * (GAME_HOST_START - GAME_TILE_START), "Wrong beta_0.0.94 game tile checkpoint")

    cleanup_scope = {"source/fn_wire.c", "source/rgb_control.c", "source/version_screen.c"}

    def changed_files(checkpoint):
        return {name for name, digest in actual.items()
                if not (checkpoint / name).is_file() or sha256((checkpoint / name).read_bytes()) != digest}

    gam_parent = ROOT.parent / "beta_0.0.126"
    overlay_scope = {"build.py", "source/version_screen.c", "source/stock_extension.ld"}
    require(changed_files(gam_parent) == overlay_scope, "GAM overlay port changed unrelated sources")
    # The earlier comparisons audit the 0.0.126 lineage. The new screen
    # dispatcher was checked against its immediate GAM parent above.
    actual["source/version_screen.c"] = sha256((gam_parent / "source/version_screen.c").read_bytes())

    display_scope = {"build.py", "source/game_runtime.c", "source/game_tile.c", "source/game_tile.h"}
    require(changed_files(ROOT.parent / "beta_0.0.118") == display_scope | {"source/stock_extension.ld"},
            "Dirty block batching changed unrelated source")
    require(changed_files(ROOT.parent / "beta_0.0.117") == display_scope | {"source/stock_extension.ld"},
            "Frame completion changed unrelated source")
    install_support = {"source/nor_task.c", "source/nor_task.h"}
    install_parent = ROOT.parent / "beta_0.0.116"
    require(changed_files(install_parent) ==
            install_support | display_scope | {"source/game_storage.c", "source/nor_bus.c", "source/nor_bus.h",
                               "source/stock_extension.ld"},
            "Game installation changed unrelated source")

    def changes_from(checkpoint):
        require(not any(sha256((checkpoint / name).read_bytes()) !=
                        sha256((install_parent / name).read_bytes()) for name in install_support),
                "Earlier game build changed the original NOR worker")
        return changed_files(checkpoint) - install_support

    recovery_scope = {"build.py", "source/game_runtime.c", "source/game_runtime.h",
                      "source/fn_wire.c", "source/macro_kd.c", "source/version_screen.c",
                      "source/lcd_theme.c", "source/lcd_theme.h", "source/stock_extension.ld"}
    game_parent = ROOT.parent / "beta_0.0.85"
    current_changes = changes_from(game_parent)
    spi_scope = {"build.py", "source/game_runtime.c", "source/game_storage.c",
                 "source/nor_bus.c", "source/nor_bus.h", "source/lcd_frame.c", "source/lcd_frame.h",
                 "source/external_layout.c", "source/external_layout.h", "source/stock_extension.ld"}
    bank_scope = spi_scope | {"source/game_storage.h"} | tile_additions
    require(current_changes <= recovery_scope | bank_scope | cleanup_scope,
            "Game changes exceed the approved scope since beta_0.0.85")
    require(sha256((ROOT / "baseline/beta_0.0.89.md").read_bytes()) == GAME_RECOVERY_SHA256,
            "Wrong game recovery checkpoint")
    latest = ROOT.parent / "beta_0.0.89"
    latest_changes = changes_from(latest)
    input_scope = {"source/stock_extension.ld", "source/macro_kd.c", "source/version_screen.c"}
    require(latest_changes <= bank_scope | input_scope | cleanup_scope,
            "Banked game changed unrelated source: " + str(sorted(latest_changes - bank_scope - input_scope - cleanup_scope)))
    transfer_parent = ROOT.parent / "beta_0.0.90"
    transfer_changes = changes_from(transfer_parent)
    require(transfer_changes <= {"build.py", "source/game_runtime.c", "source/game_storage.c",
                                 "source/game_storage.h", "source/lcd_frame.c", "source/lcd_frame.h",
                                 "source/stock_extension.ld", "source/macro_kd.c",
                                 "source/version_screen.c"} | spi_scope | tile_additions | cleanup_scope,
            "Game transfer changed an unrelated source")
    require(sha256((ROOT / "baseline/beta_0.0.90.md").read_bytes()) == GAME_TRANSFER_PARENT_SHA256,
            "Wrong game transfer checkpoint")
    tile_changes = changes_from(ROOT.parent / "beta_0.0.94")
    require(tile_changes == spi_scope | {"source/game_storage.h"} | tile_additions | cleanup_scope,
            "Tiled game changed unrelated source: " + str(sorted(tile_changes)))
    spi_changes = changes_from(ROOT.parent / "beta_0.0.95")
    require(spi_changes == spi_scope | prepared_scope | cleanup_scope, "Game SPI source scope changed: " + str(sorted(spi_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.95.md").read_bytes()) == GAME_SPI_PARENT_SHA256,
            "Wrong game SPI checkpoint")
    frame_scope = {"build.py", "source/game_runtime.c", "source/game_storage.c", "source/game_tile.c",
                   "source/lcd_frame.c", "source/lcd_frame.h", "source/game_tile.h",
                   "source/nor_bus.c", "source/stock_extension.ld"}
    frame_changes = changes_from(ROOT.parent / "beta_0.0.96")
    require(frame_changes == frame_scope | cleanup_scope | prepared_scope | pipe_scope, "Game frame source scope changed: " + str(sorted(frame_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.96.md").read_bytes()) == GAME_FRAME_PARENT_SHA256,
            "Wrong game frame checkpoint")
    pacing_changes = changes_from(ROOT.parent / "beta_0.0.97")
    output_scope = {"build.py", "source/game_runtime.c", "source/game_storage.c", "source/game_tile.c",
                    "source/game_tile.h", "source/lcd_frame.c", "source/lcd_frame.h", "source/stock_extension.ld"}
    require(pacing_changes == output_scope | cleanup_scope | prepared_scope | pipe_scope,
            "Game pacing changed unrelated source: " + str(sorted(pacing_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.97.md").read_bytes()) == GAME_PACING_PARENT_SHA256,
            "Wrong game pacing checkpoint")
    output_changes = changes_from(ROOT.parent / "beta_0.0.98")
    require(output_changes == output_scope | cleanup_scope | prepared_scope | pipe_scope, "Game output changed unrelated source: " + str(sorted(output_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.98.md").read_bytes()) == GAME_OUTPUT_PARENT_SHA256,
            "Wrong game output checkpoint")
    row_scope = {"build.py", "source/game_runtime.c", "source/game_tile.c", "source/game_tile.h"}
    scratch_scope = row_scope | {"source/game_storage.c"}
    row_changes = changes_from(ROOT.parent / "beta_0.0.99")
    stream_scope = row_scope | {"source/lcd_frame.c"}
    dense_scope = row_scope | {"source/nor_bus.c"}
    exit_scope = {"build.py", "source/game_runtime.c", "source/game_tile.c", "source/lcd_frame.c"}
    require(row_changes == scratch_scope | stream_scope | dense_scope | cleanup_scope | prepared_scope | pipe_scope | block_scope,
            "Whole-row rendering changed unrelated source: " + str(sorted(row_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.99.md").read_bytes()) == GAME_ROW_PARENT_SHA256,
            "Wrong whole-row rendering checkpoint")
    scratch_changes = changes_from(ROOT.parent / "beta_0.0.100")
    require(scratch_changes == scratch_scope | stream_scope | dense_scope | cleanup_scope | prepared_scope | pipe_scope | block_scope,
            "Game launch repair changed unrelated source: " + str(sorted(scratch_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.100.md").read_bytes()) == GAME_SCRATCH_PARENT_SHA256,
            "Wrong game scratch repair checkpoint")
    stream_changes = changes_from(ROOT.parent / "beta_0.0.101")
    require(stream_changes == stream_scope | dense_scope | cleanup_scope | prepared_scope | pipe_scope | block_scope, "LCD streaming changed unrelated code: " + str(sorted(stream_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.101.md").read_bytes()) == GAME_STREAM_PARENT_SHA256,
            "Wrong LCD streaming checkpoint")
    dense_changes = changes_from(ROOT.parent / "beta_0.0.103")
    require(dense_changes == dense_scope | exit_scope | cleanup_scope | prepared_scope | pipe_scope | block_scope, "Crowded scene optimization changed unrelated source: " +
            str(sorted(dense_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.103.md").read_bytes()) == GAME_DENSE_PARENT_SHA256,
            "Wrong crowded scene checkpoint")
    exit_changes = changes_from(ROOT.parent / "beta_0.0.104")
    require(exit_changes == exit_scope | cleanup_scope | prepared_scope | pipe_scope | block_scope, "Game exit and compositor changed unrelated source: " +
            str(sorted(exit_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.104.md").read_bytes()) == GAME_EXIT_PARENT_SHA256,
            "Wrong game exit checkpoint")
    pause_changes = changes_from(ROOT.parent / "beta_0.0.105")
    lcd_retry_scope = exit_scope | {"source/nor_bus.c", "source/game_storage.c"}
    require(pause_changes == lcd_retry_scope | cleanup_scope | prepared_scope | pipe_scope | block_scope,
            "Pause renderer changed unrelated source: " + str(sorted(pause_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.105.md").read_bytes()) == GAME_PAUSE_PARENT_SHA256,
            "Wrong pause renderer checkpoint")
    lcd_retry_changes = changes_from(ROOT.parent / "beta_0.0.106")
    require(lcd_retry_changes == lcd_retry_scope | cleanup_scope | prepared_scope | pipe_scope | block_scope,
            "Game display recovery changed unrelated source: " + str(sorted(lcd_retry_changes)))
    require(sha256((ROOT / "evidence/before/beta_0.0.106.md").read_bytes()) == GAME_LCD_RETRY_PARENT_SHA256,
            "Wrong game display recovery checkpoint")
    require(changes_from(ROOT.parent / "beta_0.0.107") == prepared_scope | pipe_scope | block_scope,
            "Game row reuse changed unrelated sources")
    require(sha256((ROOT / "evidence/before/beta_0.0.107.md").read_bytes()) == GAME_UNCHANGED_ROWS_PARENT_SHA256,
            "Wrong unchanged rows checkpoint")
    require(changes_from(ROOT.parent / "beta_0.0.108") == prepared_scope | pipe_scope | block_scope,
            "Scrolling renderer changed unrelated sources")
    require(sha256((ROOT / "evidence/before/beta_0.0.108.md").read_bytes()) == GAME_SCROLL_PARENT_SHA256,
            "Wrong scrolling renderer checkpoint")
    require(changes_from(ROOT.parent / "beta_0.0.109") == prepared_scope | pipe_scope | block_scope,
            "Prepared game background changed unrelated sources")
    require(sha256((ROOT / "evidence/before/beta_0.0.109.md").read_bytes()) == GAME_PREPARED_PARENT_SHA256,
            "Wrong prepared background checkpoint")
    storage_scope = {"source/game_storage.c", "source/nor_bus.c", "source/nor_bus.h"}
    require(changes_from(ROOT.parent / "beta_0.0.110") == pipe_scope | block_scope | storage_scope,
            "Pipe transition changed unrelated sources")
    require(sha256((ROOT / "evidence/before/beta_0.0.110.md").read_bytes()) == GAME_PIPE_PARENT_SHA256,
            "Wrong pipe transition checkpoint")
    require(changes_from(ROOT.parent / "beta_0.0.111") ==
            block_scope | storage_scope,
            "Display batching changed unrelated sources")
    require(sha256((ROOT / "evidence/before/beta_0.0.111.md").read_bytes()) == GAME_BATCH_PARENT_SHA256,
            "Wrong game display checkpoint")
    require(changes_from(ROOT.parent / "beta_0.0.112") ==
            block_scope | storage_scope,
            "Game level transition changed unrelated sources")
    require(sha256((ROOT / "evidence/before/beta_0.0.112.md").read_bytes()) == GAME_LEVEL_PARENT_SHA256,
            "Wrong game level checkpoint")
    require(changes_from(ROOT.parent / "beta_0.0.113") == block_scope | storage_scope,
            "Game block renderer changed unrelated sources")
    require(sha256((ROOT / "evidence/before/beta_0.0.113.md").read_bytes()) == GAME_BLOCK_PARENT_SHA256,
            "Wrong game block checkpoint")
    engine_scope = {"build.py", "source/game_runtime.c", "source/game_tile.c", "source/game_tile.h",
                    "source/stock_extension.ld"}
    require(changes_from(ROOT.parent / "kd_stable 1.2") == engine_scope | storage_scope,
            "Game engine changes exceed the approved source scope")
    cadence_scope = engine_scope | storage_scope
    require(changes_from(ROOT.parent / "beta_0.0.115") == cadence_scope,
            "Game timing changes exceed the approved source scope")
    return sorted(changed | additions)


def audit_scope():
    evidence = ROOT / "evidence/FINAL_AUDIT_0.0.82"
    checkpoint_bytes = (evidence / "CHECKPOINT.json").read_bytes()
    require(sha256(checkpoint_bytes) == "47f2ee5790dd51dd497a7dca687cb584880ab1ac7e4b4519c24875e841062a32",
            "Wrong KD81 audit checkpoint")
    checkpoint = json.loads(checkpoint_bytes.decode("utf-8-sig"))
    expected = {row["file"]: row["sha256"] for row in checkpoint["files"]
                if row["file"].startswith("source/") or row["file"].endswith(".py")}
    actual = {path.relative_to(ROOT).as_posix(): sha256(path.read_bytes())
              for path in (*ROOT.glob("*.py"), *(ROOT / "source").rglob("*")) if path.is_file()}
    require(actual.keys() == expected.keys(), "Audit added or removed a source file")
    require({name for name in expected if actual[name] != expected[name]} == AUDIT_SOURCE_SCOPE,
            "Audit source changes differ from the approved findings")
    require(sha256((ROOT / "baseline/beta_0.0.81.md").read_bytes()) == AUDIT_PARENT_SHA256,
            "Wrong released81 parent")
    reference = evidence / "reference/BUILD_81.json"
    require(sha256(reference.read_bytes()) == "bb44aea80fccc0d804d4fdd2469e1fe9c13c57636326a9c740547fa0f7e0bdd7",
            "Wrong parent81 build record")
    parent = json.loads(reference.read_text(encoding="utf-8"))
    for row in parent["rgb"]["engine_sources"]:
        source = ROOT.parents[2] / row["file"]
        require(sha256(source.read_bytes()) == row["sha256"], "RGB input drift since81: " + row["file"])
    shared = ROOT.parents[1] / "Общие компоненты/macro20"
    before = json.loads((evidence / "shared_macro20/CHECKPOINT.json").read_text(encoding="utf-8-sig"))
    changed = {row["name"] for row in before if sha256((shared / row["name"]).read_bytes()) != row["sha256"]}
    require(changed == {"macro20_player.c", "macro20_store.c", "macro20_trigger.c"},
            "Shared macro changes exceed the approved zero-initialization scope")
    freeze = json.loads((evidence / "KD_SOURCE_FREEZE.json").read_text(encoding="utf-8"))
    # The stable transition changes only this builder. Validate the inherited
    #82 builder bytes from its verified checkpoint for the historical guard.
    inherited = dict(actual)
    inherited["build.py"] = sha256((ROOT / "evidence/STABLE_1.0/before/build.py").read_bytes())
    require({row["file"]: row["sha256"] for row in freeze["files"]} == inherited,
            "Source drift after the final audit freeze")
    require({row["file"]: row["sha256"] for row in freeze["shared"]} ==
            {path.name: sha256(path.read_bytes()) for path in shared.glob("*.[ch]")},
            "Shared macro drift after the final audit freeze")


def allocated_sections(path):
    data = path.read_bytes()
    require(data[:6] == b"\x7fELF\x01\x01", "Expected ELF32 little-endian object")
    offset = struct.unpack_from("<I", data, 32)[0]
    width, count, names = struct.unpack_from("<HHH", data, 46)
    sections = [struct.unpack_from("<10I", data, offset + i * width) for i in range(count)]
    name_table = sections[names]
    strings = data[name_table[4]:name_table[4] + name_table[5]]
    result = {}
    for section in sections:
        if section[2] & 2:
            end = strings.index(0, section[0])
            name = strings[section[0]:end].decode("ascii")
            result[name] = (section[1], section[5],
                            b"" if section[1] == 8 else data[section[4]:section[4] + section[5]])
    return result


AUDITED_OBJECT_SECTIONS = {
    "windows_lighting.o": {"beta_windows_render", "beta_windows_get_report"},
    "lamp_usb.o": {"reply", "beta_lamp_class_request", "beta_lamp_standard_request"},
    "lifecycle.o": {"md_device_apply_settings", "md_device_tick", "md_device_key"},
    "effects.o": {"md_device_render", "scale"},
    "fn_storage.o": {"beta_fn_storage_load", "beta_fn_storage_submit"},
    "rgb_engine.o": {"beta_rgb_keep_awake", "beta_rgb_publish_windows", "publish_with_indicators", "beta_rgb_tick"},
    "stock_hooks.o": {"beta_rgb_idle_guard", "beta_rgb_suspend_guard"},
}


def audited_section_changes(allowed, names):
    # Compiler-generated constants can share the section of their function.
    return {name for name in names if any(
        name in {f".text.{fn}", f".ARM.exidx.text.{fn}"} or name.startswith(f".rodata.{fn}.")
        for fn in allowed)}


def prove_audit_objects(build):
    reference = ROOT / "evidence/FINAL_AUDIT_0.0.82/reference"
    record_bytes = (reference / "OBJECTS_81.json").read_bytes()
    require(sha256(record_bytes) == "511cc9d47e42b7499bf5c08cd3ed2572683c3bb47687b77f2ffaa078f86e201c",
            "Wrong parent object record")
    rows = json.loads(record_bytes.decode("utf-8-sig"))
    affected = {"fn_actions.o", "key_remap.o", "fn_wire.o", "rgb_engine.o", "lcd_assets.o", "lcd_theme.o",
                "nor_bus.o", "lcd_frame.o", "rgb_control.o",
                "macro_kd.o", "version_screen.o", "profile_playback.o", "nor_task.o",
                "reactive_patterns.o",
                "macro20_player.o", "macro20_store.o", "macro20_trigger.o"}
    exact = []
    for row in rows:
        old = reference / "objects" / row["file"]
        require(sha256(old.read_bytes()) == row["sha256"], "Parent object changed: " + row["file"])
        if row["file"] not in affected:
            current = allocated_sections(build / row["file"])
            if row["file"] == "external_layout.o":
                for name in (".text.beta_external_game_claim", ".ARM.exidx.text.beta_external_game_claim"):
                    current.pop(name, None)
            previous = allocated_sections(old)
            changed = {name for name in current.keys() | previous.keys() if current.get(name) != previous.get(name)}
            allowed = audited_section_changes(AUDITED_OBJECT_SECTIONS.get(row["file"], set()), changed)
            require(changed == allowed, "Unrelated allocated object changed: " + row["file"] + ":" + str(sorted(changed - allowed)))
            exact.append(row["file"])
    return exact


def prove_stable_objects(build):
    reference = ROOT / "evidence/STABLE_1.0/reference"
    record_bytes = (reference / "OBJECTS_82.json").read_bytes()
    require(sha256(record_bytes) == "bfe858e7def7c1f7177f26af1a23884f7ee69a3cdeedff5d957dee0d7f456967",
            "Wrong stable parent object record")
    calculator_objects = {"version_screen.o", "fn_wire.o", "nor_bus.o", "lcd_frame.o",
                          "rgb_control.o", "fn_actions.o", "key_remap.o", "macro_kd.o", "nor_task.o",
                          "reactive_patterns.o"}
    permitted = {
        "external_layout.o": {".text.beta_external_game_claim", ".ARM.exidx.text.beta_external_game_claim"},
        "lcd_theme.o": {".text.beta_theme_read_restore_row", ".ARM.exidx.text.beta_theme_read_restore_row"},
        # Only these functions contain expected resource revision/CRC words.
        # The parent compiler inlined its cold scan into assets_init.
        "lcd_assets.o": {".text.beta_lcd_assets_init", ".text.beta_lcd_assets_recover_startup",
                         ".text.beta_lcd_assets_request", ".text.beta_lcd_assets_step"},
    }
    result = []
    for row in json.loads(record_bytes.decode("utf-8-sig")):
        parent = reference / "objects82" / row["file"]
        require(sha256(parent.read_bytes()) == row["sha256"], "Stable parent object changed")
        old, new = allocated_sections(parent), allocated_sections(build / row["file"])
        changed = {name for name in old.keys() | new.keys() if old.get(name) != new.get(name)}
        allowed = permitted.get(row["file"], set()) | audited_section_changes(
            AUDITED_OBJECT_SECTIONS.get(row["file"], set()), changed)
        require(row["file"] in calculator_objects or changed <= allowed,
                "Calculator changed unrelated code/data: " + row["file"] + ":" + str(sorted(changed)))
        result.append({"object": row["file"], "changed_allocated_sections": sorted(changed)})
    return result


def macros_scope(stock):
    checkpoint = json.loads((ROOT / "evidence/MACROS_0.0.81/CHECKPOINT.json").read_text(encoding="utf-8"))
    expected = {row["file"]: row["sha256"] for row in checkpoint["files"]}
    actual = {path.relative_to(ROOT).as_posix(): sha256(path.read_bytes())
              for path in (*ROOT.glob("*.py"), *(ROOT / "source").rglob("*")) if path.is_file()}
    additions = {"source/macro_kd.c", "source/macro_kd.h"}
    allowed = {"build.py", "source/version_screen.c", "source/fn_wire.c", "source/sram_layout.h",
               "source/nor_bus.c", "source/nor_bus.h", "source/stock_extension.ld"}
    allowed |= AUDIT_SOURCE_SCOPE
    require(actual.keys() == expected.keys() | additions, "Unexpected macro source addition/removal")
    changed = {name for name in expected if actual[name] != expected[name]}
    require(changed <= allowed, "Macro implementation changed an unrelated source")
    parent = (ROOT / "baseline/beta_0.0.80.md").read_bytes()
    require(sha256(parent) == checkpoint["parent_sha256"], "Wrong released80 parent checkpoint")
    code = parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    for first, last in HARDWARE_SWITCH_INPUT_RANGES:
        require(stock[first:last] == code[first:last], "Native physical switch input differs from80")
    require(code[0x30000:CODE_BYTES] == b"\xff" * (CODE_BYTES-0x30000), "Macro extension is not blank in80")


def sum16(data):
    return sum(word for (word,) in struct.iter_unpack("<H", data)) & 0xFFFF


def mask_bytes(bitmap):
    width, height = bitmap.size
    pixels = bitmap.load()
    result = bytearray()
    for y in range(height):
        row = [sum((pixels[x + bit, y] >= 128) << bit for bit in range(8))
               for x in range(0, width, 8)]
        result.extend(row)
    return bytes(result)


def make_calculator_masks(output):
    width = 216
    gap = 3
    font = ImageFont.truetype(str(FONT_PATH), 19)
    rows = (
        ("prompt", ("Для активации", "калькулятора удерживай", "Fn + . в течение 3 сек.")),
        ("title", ("Калькулятор",)),
    )
    lines = [f"enum {{ BETA_CALC_MASK_WIDTH = {width} }};"]
    for name, text in rows:
        boxes = [font.getbbox(line) for line in text]
        height = sum(bottom - top for _, top, _, bottom in boxes) + gap * (len(text) - 1)
        require(height <= (20 if name == "title" else 82), "Calculator text exceeds its panel")
        image = Image.new("L", (width, height))
        draw = ImageDraw.Draw(image)
        y = 0
        for line, (left, top, right, bottom) in zip(text, boxes):
            require(right - left <= width, "Calculator line exceeds its panel")
            draw.text(((width - right + left) // 2 - left, y - top), line, font=font, fill=255)
            y += bottom - top + gap
        lines.append(f"enum {{ BETA_CALC_{name.upper()}_HEIGHT = {height} }};")
        pixels = mask_bytes(image)
        lines.append(f"static const uint8_t beta_calc_{name}_mask[] = {{")
        for first in range(0, len(pixels), 24):
            lines.append("    " + ", ".join(f"0x{byte:02x}" for byte in pixels[first:first + 24]) + ",")
        lines.append("};")
    glyphs = "0123456789-+×÷=,ErM"
    for name, size, cell, height in (("small", 18, 12, 21), ("large", 28, 14, 32)):
        font = ImageFont.truetype(str(FONT_PATH), size)
        stride = (cell + 7) // 8
        baseline = height - font.getmetrics()[1] - 2
        pixels = bytearray()
        for letter in glyphs:
            glyph_font = font
            left, _, right, _ = glyph_font.getbbox(letter, anchor="ls")
            glyph_size = size
            while right - left > cell:
                glyph_size -= 1
                glyph_font = ImageFont.truetype(str(FONT_PATH), glyph_size)
                left, _, right, _ = glyph_font.getbbox(letter, anchor="ls")
            image = Image.new("L", (stride * 8, height))
            ImageDraw.Draw(image).text(((cell - right + left) // 2 - left, baseline), letter,
                                      font=glyph_font, anchor="ls", fill=255)
            pixels.extend(mask_bytes(image))
        lines.append(f"enum {{ BETA_CALC_{name.upper()}_WIDTH = {cell}, "
                     f"BETA_CALC_{name.upper()}_HEIGHT = {height} }};")
        lines.append(f"static const uint8_t beta_calc_{name}_glyphs[] = {{")
        for first in range(0, len(pixels), 24):
            lines.append("    " + ", ".join(f"0x{byte:02x}" for byte in pixels[first:first + 24]) + ",")
        lines.append("};")
    output.write_text("\n".join(lines) + "\n", encoding="ascii")


def make_game_mask(output):
    font = ImageFont.truetype(str(FONT_PATH), 17)
    labels = ("Удерживайте 3 сек.", "для запуска игры")
    boxes = [font.getbbox(label) for label in labels]
    width = (max(right - left for left, _, right, _ in boxes) + 7) // 8 * 8
    height = sum(bottom - top for _, top, _, bottom in boxes) + 3
    require(width <= 240 and height <= 135, "Game hint exceeds the display")
    image = Image.new("L", (width, height))
    draw = ImageDraw.Draw(image)
    y = 0
    for label, (left, top, right, bottom) in zip(labels, boxes):
        draw.text(((width - right + left) // 2 - left, y - top), label, font=font, fill=255)
        y += bottom - top + 3
    pixels = mask_bytes(image)
    require(GAME_HINT_ADDRESS + len(pixels) <= GAME_HINT_REGION_END,
            "Game prompt exceeds the audited retired glyph region")
    output.write_text(
        f"enum {{ GAME_HINT_MASK_WIDTH = {width}, GAME_HINT_MASK_HEIGHT = {height} }};\n"
        f"#define game_hint_mask ((const uint8_t *)(uintptr_t){GAME_HINT_ADDRESS:#x}u)\n",
        encoding="ascii")
    return pixels


def make_overlay_masks(version, revision, output):
    size = TEXT_SIZE
    font = ImageFont.truetype(str(FONT_PATH), size)
    require(font.getname() == ("Times New Roman", "Regular"), "Expected Times New Roman Regular")
    left, top, right, bottom = font.getbbox(version)
    # Keep82's exact LCD mask canvas and following resource offsets. Only
    # the centered visible text changes, not the renderer's rectangle.
    width = 136
    while right - left > width and size > 12:
        size -= 1
        font = ImageFont.truetype(str(FONT_PATH), size)
        left, top, right, bottom = font.getbbox(version)
    require(right - left <= width, "Version text exceeds the existing LCD canvas")
    height = TEXT_SIZE
    require(bottom - top <= height, "Version text exceeds LCD strip")
    bitmap = Image.new("L", (width, height))
    ImageDraw.Draw(bitmap).text(((width - right + left) // 2 - left,
                                 (height - bottom + top) // 2 - top), version, font=font, fill=255)
    lines = [f"enum {{ VERSION_MASK_WIDTH = {width}, VERSION_MASK_HEIGHT = {height} }};"]
    version_pixels = mask_bytes(bitmap)

    if size != TEXT_SIZE:
        font = ImageFont.truetype(str(FONT_PATH), TEXT_SIZE)
    boxes = [font.getbbox(line) for line in RESET_PROMPT]
    gap = 4
    prompt_width = (max(right - left for left, _, right, _ in boxes) + 7) // 8 * 8
    prompt_height = sum(bottom - top for _, top, _, bottom in boxes) + gap
    require(prompt_width <= 240 and prompt_height <= 135, "Reset prompt exceeds the LCD")
    bitmap = Image.new("L", (prompt_width, prompt_height))
    draw = ImageDraw.Draw(bitmap)
    y = 0
    for line, (left, top, right, bottom) in zip(RESET_PROMPT, boxes):
        draw.text(((prompt_width - right + left) // 2 - left, y - top), line, font=font, fill=255)
        y += bottom - top + gap
    lines.append(f"enum {{ RESET_MASK_WIDTH = {prompt_width}, RESET_MASK_HEIGHT = {prompt_height} }};")
    reset_pixels = mask_bytes(bitmap)

    left, top, right, bottom = font.getbbox(LCD_NOTICE)
    notice_width, notice_height = right - left, bottom - top
    require(0 < notice_width <= 240 and 0 < notice_height <= 135, "Notice exceeds LCD")
    bitmap = Image.new("L", (240, notice_height))
    ImageDraw.Draw(bitmap).text(((240 - notice_width) // 2 - left, -top),
                               LCD_NOTICE, font=font, fill=255)
    lines.append(f"enum {{ NOTICE_MASK_HEIGHT = {notice_height} }};")
    notice_pixels = mask_bytes(bitmap)
    output.write_text("\n".join(lines) + "\n", encoding="ascii")
    pixels = version_pixels + reset_pixels + notice_pixels
    resource_header = struct.pack("<IHHIIIIII", 0x31524C4D, 1, 32, BOARD_ID,
                                  revision, len(pixels), zlib.crc32(pixels), 0, 0)
    resources = resource_header + pixels
    require(len(resources) <= 4056, "LCD resources do not fit the A/B sector")
    reference = ROOT / "evidence/STABLE_1.0/reference"
    require(output.read_bytes() == (reference / "version_mask.h").read_bytes(),
            "Stable packaging changed the LCD overlay geometry")
    previous = (reference / "lcd_resources.bin").read_bytes()
    require(len(resources) == len(previous) == 2411 and resources[0x1EB:] == previous[0x1EB:],
            "Stable packaging changed reset/notice pixels or resource offsets")
    (output.parent / "lcd_resources.bin").write_bytes(resources)
    constants = {
        "BETA_LCD_ASSET_BYTES": len(resources),
        "BETA_LCD_ASSET_CRC": zlib.crc32(resources),
        "BETA_LCD_ASSET_BOARD": BOARD_ID,
        "BETA_LCD_ASSET_REVISION": revision,
        "BETA_VERSION_MASK_OFFSET": 32,
        "BETA_RESET_MASK_OFFSET": 32 + len(version_pixels),
        "BETA_NOTICE_MASK_OFFSET": 32 + len(version_pixels) + len(reset_pixels),
    }
    (output.parent / "lcd_resources.h").write_text(
        "#ifndef BETA_LCD_RESOURCES_H\n#define BETA_LCD_RESOURCES_H\n" +
        "".join(f"#define {key} {value:#x}u\n" for key, value in constants.items()) +
        "#endif\n", encoding="ascii")
    return {"name": "Times New Roman Regular", "size_px": size, "width": width, "height": height,
            "notice_mask_bytes": 240 * notice_height // 8,
            "resource_bytes": len(resources), "resource_crc32": f"{zlib.crc32(resources):08x}",
            "mask_bytes": len(pixels),
            "font_sha256": sha256(FONT_PATH.read_bytes())}


def make_fn_map(stock, output):
    physical = stock[0x13390:0x13438]
    dense = [usage for usage in physical if usage]
    require(len(dense) == 88 and all(dense.count(usage) == 1 for usage in
                                     (0x29, 0x3A, 0x4C, 0xAF, 0x39, 0x49, 0xE3)),
            "Unexpected stock KD key map")
    slots = []
    index = 0
    for usage in physical:
        slots.append(index if usage else 255)
        index += bool(usage)
    lines = [
        "enum {",
        f"    FN_ESC_SLOT = {dense.index(0x29)}, FN_F1_SLOT = {dense.index(0x3A)},",
        f"    FN_DEL_SLOT = {dense.index(0x4C)}, FN_PHYSICAL_SLOT = {dense.index(0xAF)},",
        f"    RGB_CAPS_SLOT = {dense.index(0x39)}, RGB_INSERT_SLOT = {dense.index(0x49)},",
        f"    RGB_WIN_SLOT = {dense.index(0xE3)},",
        "};",
        "#ifdef FN_MATRIX_MAP_IMPLEMENTATION",
        f"const uint8_t fn_matrix_map[{len(slots)}] = {{",
    ]
    for start in range(0, len(slots), 16):
        lines.append("    " + ", ".join(map(str, slots[start:start + 16])) + ",")
    output.write_text("\n".join(lines + ["};", "#else",
                      f"extern const uint8_t fn_matrix_map[{len(slots)}];", "#endif",
                      "#ifdef FN_MATRIX_MAP_IMPLEMENTATION",
                      "const uint8_t beta_key_default_map[88] = {" + ", ".join(map(str, dense)) + "};",
                      "#else", "extern const uint8_t beta_key_default_map[88];", "#endif", ""]), encoding="ascii")


def make_game_bank_crc(output):
    table = [zlib.crc32(bytes([value]), 0xffffffff) ^ 0xffffffff for value in range(256)]
    slices = [table]
    for _ in range(3):
        slices.append([(value >> 8) ^ table[value & 255] for value in slices[-1]])
    rows = ["    {\n" + ",\n".join("        " + ", ".join(f"{value:#010x}u" for value in values[start:start + 8])
                                   for start in range(0, 256, 8)) + "\n    }"
            for values in slices]
    output.write_text("static const uint32_t game_bank_crc[4][256] = {\n" +
                      ",\n".join(rows) + "\n};\n", encoding="ascii")


def main():
    require(ROOT.name == "GAM_stable_1.5.1", "Wrong GAM stable build directory")
    parent_build = ROOT.parent / "GAM_beta_0.0.132"
    previous_package = (parent_build / "release/GAM_beta_0.0.132.md").read_bytes()
    previous_sha = "965bd4c91b1501f2660f90ae8f285de8320cb91c1c8d0609f722b69256530998"
    require(sha256(previous_package) == previous_sha, "Unexpected GAM beta_0.0.132 base")
    beta_path = ROOT / "baseline/GAM_beta_0.0.130/GAM_beta_0.0.130.md"
    beta_digest = "687523fd112b3e19a73dba0fb5bd375de7b99a8b24d3e8e847bcac5c75ecc349"
    beta = beta_path.read_bytes()
    require(sha256(beta) == beta_digest, "Wrong GAM beta_0.0.130 base for stable 1.5")
    parent_path = ROOT / "baseline/GAM_beta_0.0.129/GAM_beta_0.0.129.md"
    parent_digest = "2c4cc8905a1cb0294e5604a500b11290dcd24b30c7929adcc9a5a1ef9548dfd6"
    usb_parent = parent_path.read_bytes()
    require(sha256(usb_parent) == parent_digest, "Wrong GAM beta_0.0.129 checkpoint")
    base_digest = "ce026372430ddeef3e6db90862d97532c0bf73e8caa6dce3d703fe0cdc51a83f"
    base_image = (ROOT / "baseline/GAM_stable_1.3.md").read_bytes()
    require(sha256(base_image) == base_digest, "Wrong GAM stable 1.3 checkpoint")
    stable_parent_beta = (ROOT / "baseline/GAM_beta_0.0.128.md").read_bytes()
    require(sha256(stable_parent_beta) == GAM_BETA_128_SHA256, "Wrong GAM 0.0.128 checkpoint")
    gam_release_parent = (ROOT / "baseline/beta_0.0.127.md").read_bytes()
    require(sha256(gam_release_parent) == GAM_PARENT_SHA256, "Wrong 0.0.127 GAM checkpoint")
    overlay_parent = (ROOT / "evidence/GAM_OVERLAY_0.0.127/before/beta_0.0.126.md").read_bytes()
    require(sha256(overlay_parent) == "01345d5b32218ba14a44bbedf6f671133c58aaea3d8cd973139f3e6c4884428d",
            "Wrong 0.0.126 GAM dispatcher checkpoint")
    render_parent = (ROOT / "evidence/before/beta_0.0.119.md").read_bytes()
    require(sha256(render_parent) == "da5819575af9fdb8db7b9db60867a61d64fd8c3dcde737e3d3cf0d8c0870a509",
            "Wrong 0.0.119 GAM renderer checkpoint")
    blocks_parent = (ROOT / "evidence/before/beta_0.0.118.md").read_bytes()
    require(sha256(blocks_parent) ==
            "7780593156ca436ff4a673091e90530fbfd19831c7746d04b05d0da8a42fb6cd",
            "Wrong 0.0.118 frame completion checkpoint")
    display_parent = (ROOT / "evidence/before/beta_0.0.117.md").read_bytes()
    require(sha256(display_parent) ==
            "c26f26e0d5b5a95bafda799153783166199542da6957eeccec20865b1b1dbf5e",
            "Wrong 0.0.117 game display checkpoint")
    install_parent = (ROOT / "evidence/before/beta_0.0.116.md").read_bytes()
    require(sha256(install_parent) ==
            "d3b356bcb9dad671a0813239efaa838c06926451ea399fa3af9c709cabda2081",
            "Wrong 0.0.116 game installation checkpoint")
    cadence_parent = (ROOT / "evidence/before/beta_0.0.115.md").read_bytes()
    require(sha256(cadence_parent) ==
            "00641487db6ddbfe71f8cdabdd291ab5bc4cac7b87a5cb235133017d2d0653ac",
            "Wrong 0.0.115 game timing checkpoint")
    engine_parent = (ROOT / "evidence/before/kd_stable 1.2.md").read_bytes()
    require(sha256(engine_parent) == GAME_ENGINE_PARENT_SHA256, "Wrong stable 1.2 engine checkpoint")
    stable_parent = (ROOT / "evidence/before/beta_0.0.114.md").read_bytes()
    require(sha256(stable_parent) == STABLE_1_2_PARENT_SHA256, "Wrong stable promotion checkpoint")
    require(sha256((ROOT / "baseline" / "beta_0.0.91.md").read_bytes()) ==
            "ba583020410205d1d9f74d33eb6de310acee748942b94551fe2259ed4253ddf9",
            "Wrong span transfer checkpoint")
    require(sha256((ROOT / "baseline" / "beta_0.0.92.md").read_bytes()) ==
            "5e27b641a5faff3dc018ebe46e304a207008dc33987e05d7d598b41179960601",
            "Wrong game input checkpoint")
    require(sha256((ROOT / "baseline" / "beta_0.0.93.md").read_bytes()) ==
            "f4525af411d225e35ad0aef17ccaa315f2a8ed8c3d0521c5f98fb01e7a6e8481",
            "Wrong game state checkpoint")
    version = "stable 1.5.1"
    display_version = "GAM_stable_1.5.1"
    major, minor, patch = 1, 5, 1
    bcd_device = 0x1501
    firmware_literal = display_version

    stock = (ROOT / "baseline" / "KD_STOCK.bin").read_bytes()
    require(len(stock) == IMAGE_BYTES and sha256(stock) == STOCK_SHA256, "Wrong stock checkpoint")
    game_sources = game_source_scope()
    previous = (ROOT / "baseline" / "beta_0.0.26.md").read_bytes()
    require(sha256(previous) == PATCH_REFERENCE_SHA256,
            "Wrong pre-cleanup stock patch reference")
    parent = (ROOT / "baseline" / "beta_0.0.27.md").read_bytes()
    require(sha256(parent) == PREVIOUS_SHA256, "Wrong previous candidate checkpoint")
    ep3_parent = (ROOT / "baseline" / "beta_0.0.28.md").read_bytes()
    require(sha256(ep3_parent) == EP3_PARENT_SHA256, "Wrong EP3 parent candidate checkpoint")
    ep3_parent_code = ep3_parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    io_parent = (ROOT / "baseline" / "beta_0.0.29.md").read_bytes()
    require(sha256(io_parent) == RETIRED_IO_PARENT_SHA256, "Wrong retired I/O parent checkpoint")
    io_parent_code = io_parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    cleanup_parent = (ROOT / "baseline" / "beta_0.0.30.md").read_bytes()
    require(sha256(cleanup_parent) == MATRIX_CLEANUP_PARENT_SHA256, "Wrong matrix cleanup parent checkpoint")
    cleanup_parent_code = cleanup_parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    helper_parent = (ROOT / "baseline" / "beta_0.0.31.md").read_bytes()
    require(sha256(helper_parent) == HELPER_CLEANUP_PARENT_SHA256, "Wrong helper cleanup parent checkpoint")
    helper_parent_code = helper_parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    rtc_parent = (ROOT / "baseline" / "beta_0.0.32.md").read_bytes()
    require(sha256(rtc_parent) == RTC_CLEANUP_PARENT_SHA256, "Wrong RTC cleanup parent checkpoint")
    rtc_parent_code = rtc_parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    detached_parent = (ROOT / "baseline" / "beta_0.0.33.md").read_bytes()
    require(sha256(detached_parent) == DETACHED_STOCK_PARENT_SHA256, "Wrong detached stock checkpoint")
    detached_parent_code = detached_parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    theme_parent = (ROOT / "baseline" / "beta_0.0.34.md").read_bytes()
    require(sha256(theme_parent) == THEME_PARENT_SHA256, "Wrong theme parent checkpoint")
    theme_transport_parent = (ROOT / "baseline" / "beta_0.0.35.md").read_bytes()
    require(sha256(theme_transport_parent) == THEME_TRANSPORT_PARENT_SHA256,
            "Wrong theme transport parent checkpoint")
    indicator_parent = (ROOT / "baseline" / "beta_0.0.36.md").read_bytes()
    require(sha256(indicator_parent) == INDICATOR_PARENT_SHA256, "Wrong key indicators parent checkpoint")
    colon_parent = (ROOT / "baseline" / "beta_0.0.37.md").read_bytes()
    require(sha256(colon_parent) == COLON_PARENT_SHA256, "Wrong clock animation parent checkpoint")
    clock_refresh_parent = (ROOT / "baseline" / "beta_0.0.38.md").read_bytes()
    require(sha256(clock_refresh_parent) == CLOCK_REFRESH_PARENT_SHA256, "Wrong clock refresh parent checkpoint")
    colon_cadence_parent = (ROOT / "baseline" / "beta_0.0.39.md").read_bytes()
    require(sha256(colon_cadence_parent) == COLON_CADENCE_PARENT_SHA256, "Wrong colon cadence parent checkpoint")
    full_breath_parent = (ROOT / "baseline" / "beta_0.0.40.md").read_bytes()
    require(sha256(full_breath_parent) == FULL_BREATH_PARENT_SHA256, "Wrong full breathing parent checkpoint")
    bear_phase_parent = (ROOT / "baseline" / "beta_0.0.42.md").read_bytes()
    require(sha256(bear_phase_parent) == BEAR_PHASE_PARENT_SHA256, "Wrong Bear phase parent checkpoint")
    exact_bear_parent = (ROOT / "baseline" / "beta_0.0.43.md").read_bytes()
    require(sha256(exact_bear_parent) == EXACT_BEAR_PARENT_SHA256, "Wrong Bear animation parent checkpoint")
    fast_bear_parent = (ROOT / "baseline" / "beta_0.0.44.md").read_bytes()
    require(sha256(fast_bear_parent) == FAST_BEAR_PARENT_SHA256, "Wrong prepared Bear frame checkpoint")
    prepared_bear_parent = (ROOT / "baseline" / "beta_0.0.45.md").read_bytes()
    require(sha256(prepared_bear_parent) == PREPARED_BEAR_PARENT_SHA256, "Wrong fast Bear frame checkpoint")
    full_clean_parent = (ROOT / "baseline" / "beta_0.0.46.md").read_bytes()
    require(sha256(full_clean_parent) == FULL_CLEAN_PARENT_SHA256, "Wrong full clean parent checkpoint")
    clean_display_parent = (ROOT / "baseline" / "beta_0.0.47.md").read_bytes()
    require(sha256(clean_display_parent) == CLEAN_DISPLAY_PARENT_SHA256, "Wrong cleanup display parent checkpoint")
    base_colon_parent = (ROOT / "baseline" / "beta_0.0.48.md").read_bytes()
    require(sha256(base_colon_parent) == BASE_COLON_PARENT_SHA256, "Wrong Base colon parent checkpoint")
    volatile_clear_parent = (ROOT / "baseline" / "beta_0.0.49.md").read_bytes()
    require(sha256(volatile_clear_parent) == VOLATILE_CLEAR_PARENT_SHA256, "Wrong volatile clear parent checkpoint")
    clock_divider_parent = (ROOT / "baseline" / "beta_0.0.50.md").read_bytes()
    require(sha256(clock_divider_parent) == CLOCK_DIVIDER_PARENT_SHA256, "Wrong Clock divider parent checkpoint")
    theme_animation_parent = (ROOT / "baseline" / "beta_0.0.51.md").read_bytes()
    require(sha256(theme_animation_parent) == THEME_ANIMATION_PARENT_SHA256, "Wrong theme animation parent checkpoint")
    theme_motion_parent = (ROOT / "baseline" / "beta_0.0.52.md").read_bytes()
    require(sha256(theme_motion_parent) == THEME_MOTION_PARENT_SHA256, "Wrong theme motion parent checkpoint")
    fast_theme_parent = (ROOT / "baseline" / "beta_0.0.53.md").read_bytes()
    require(sha256(fast_theme_parent) == FAST_THEME_TRANSFER_PARENT_SHA256, "Wrong fast theme transfer parent checkpoint")
    profile_dma_parent = (ROOT / "baseline" / "beta_0.0.54.md").read_bytes()
    require(sha256(profile_dma_parent) == PROFILE_DMA_PARENT_SHA256, "Wrong profile DMA parent checkpoint")
    theme_window_parent = (ROOT / "baseline" / "beta_0.0.55.md").read_bytes()
    require(sha256(theme_window_parent) == THEME_WINDOW_PARENT_SHA256, "Wrong theme-window parent checkpoint")
    lcd_drain_parent = (ROOT / "baseline" / "beta_0.0.56.md").read_bytes()
    require(sha256(lcd_drain_parent) == LCD_DRAIN_PARENT_SHA256, "Wrong LCD drain parent checkpoint")
    color_stream_parent = (ROOT / "baseline" / "beta_0.0.57.md").read_bytes()
    require(sha256(color_stream_parent) == COLOR_STREAM_PARENT_SHA256, "Wrong color stream parent checkpoint")
    theme_receipt_parent = (ROOT / "baseline" / "beta_0.0.58.md").read_bytes()
    require(sha256(theme_receipt_parent) == THEME_RECEIPT_PARENT_SHA256, "Wrong theme receipt parent checkpoint")
    pixel_phase_parent = (ROOT / "baseline" / "beta_0.0.59.md").read_bytes()
    require(sha256(pixel_phase_parent) == PIXEL_PHASE_PARENT_SHA256, "Wrong pixel phase parent checkpoint")
    frame_rewrite_parent = (ROOT / "baseline" / "beta_0.0.60.md").read_bytes()
    require(sha256(frame_rewrite_parent) == FRAME_REWRITE_PARENT_SHA256, "Wrong frame rewrite parent checkpoint")
    receipt_lifetime_parent = (ROOT / "baseline" / "beta_0.0.61.md").read_bytes()
    require(sha256(receipt_lifetime_parent) == RECEIPT_LIFETIME_PARENT_SHA256,
            "Wrong receipt lifetime parent checkpoint")
    require(frame_rewrite_parent[HEADER_BYTES + 0x2A000:HEADER_BYTES + EXTENSION_END] ==
            b"\xff" * (EXTENSION_END - 0x2A000), "Frame rewrite extension overlaps parent")
    osd_parent = (ROOT / "baseline" / "beta_0.0.62.md").read_bytes()
    require(sha256(osd_parent) == OSD_PARENT_SHA256, "Wrong all-theme parent checkpoint")
    require(osd_parent[HEADER_BYTES + 0x2A400:HEADER_BYTES + EXTENSION_END] ==
            b"\xff" * (EXTENSION_END - 0x2A400), "Clock extension overlaps parent")
    for checkpoint in (theme_window_parent, lcd_drain_parent):
        require(checkpoint[HEADER_BYTES + 0x29800:HEADER_BYTES + EXTENSION_END] ==
                b"\xff" * (EXTENSION_END - 0x29800), "Extended code range overlaps previous firmware")
    speed_parent = (ROOT / "baseline" / "beta_0.0.63.md").read_bytes()
    require(sha256(speed_parent) == SPEED_PARENT_SHA256, "Wrong speed parent checkpoint")
    compact_parent = (ROOT / "baseline" / "beta_0.0.64.md").read_bytes()
    require(sha256(compact_parent) == COMPACT_PARENT_SHA256, "Wrong compact parent checkpoint")
    osd_update_parent = (ROOT / "baseline" / "beta_0.0.65.md").read_bytes()
    require(sha256(osd_update_parent) == OSD_UPDATE_PARENT_SHA256, "Wrong OSD update parent checkpoint")
    require(sha256((ROOT / "baseline" / "beta_0.0.66.md").read_bytes()) == GENERIC_PARENT_SHA256, "Wrong generic theme parent checkpoint")
    artifact_parent = (ROOT / "baseline" / "beta_0.0.71.md").read_bytes()
    require(sha256(artifact_parent) == ARTIFACT_PARENT_SHA256, "Wrong artifact-repair parent checkpoint")
    artifact_parent_code = artifact_parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    require(stock[-4:] == MARKER, "Wrong USER marker")
    require(stock[CODE_BYTES:-4] == b"\xff" * (IMAGE_BYTES - CODE_BYTES - 4),
            "The .md code region would omit stock bytes")
    require(stock[EXTENSION_START:EXTENSION_END] == b"\xff" * (EXTENSION_END - EXTENSION_START),
            "Chosen stock extension page is occupied")
    require(fast_bear_parent[HEADER_BYTES + 0x27400:HEADER_BYTES + EXTENSION_END] ==
            b"\xff" * (EXTENSION_END - 0x27400),
            "The new extension overlaps the previous candidate")
    require(theme_motion_parent[HEADER_BYTES + 0x27C00:HEADER_BYTES + EXTENSION_END] ==
            b"\xff" * (EXTENSION_END - 0x27C00),
            "The additional code pages are not blank in the verified parent")
    require(fast_theme_parent[HEADER_BYTES + 0x28C00:HEADER_BYTES + EXTENSION_END] ==
            b"\xff" * (EXTENSION_END - 0x28C00),
            "The fast transfer extension overlaps the verified theme motion parent")
    require(stock[0x3F400:0x3FC00] == b"\xff" * 0x800, "Fn storage overlaps stock data")
    require(stock[0x37C00:0x3CC00] == b"\xff" * 0x5000, "RGB storage overlaps stock data")
    require(stock[0x7FEC:0x7FEE] == b"\x12\x01" and
            stock[0x7FF4:0x7FFA] == bytes.fromhex("450c09800201"),
            "Unexpected stock USB identity or device revision")
    build = ROOT / "build"
    evidence = ROOT / "evidence"
    release = ROOT / "release"
    for directory in (build, evidence, release):
        directory.mkdir(exist_ok=True)
    hooks = build / "stock_hooks.o"
    elf = build / "stock_extension.elf"
    payload_path = build / "stock_extension.bin"
    game_host_path = build / "game_host.bin"
    game_tile_path = build / "game_tile.bin"
    font_record = make_overlay_masks(display_version, bcd_device, build / "version_mask.h")
    make_calculator_masks(build / "calculator_mask.h")
    make_game_bank_crc(build / "game_bank_crc.h")
    game_hint = make_game_mask(build / "game_hint_mask.h")
    make_fn_map(stock, build / "fn_matrix_map.h")
    make_rgb_bank_map(build / "rgb_bank_map.h")
    objects = []
    record_layouts = []
    sources = tuple(ROOT / "source" / (name + ".c") for name in (
        "version_screen", "macro_kd", "fn_actions", "fn_storage", "key_remap", "fn_wire", "rgb_control", "rgb_storage", "rgb_engine", "calculator",
        "game_runtime", "game_storage", "game_tile",
        "device_ram", "crc32", "nor_bus", "lcd_frame", "profile_playback", "animation_playback", "clock_frames", "nor_task", "nor_clear", "settings_journal", "external_layout", "lcd_assets", "lcd_theme",
        "windows_lighting", "lamp_usb", "lamp_descriptors",
    )) + tuple(ROOT.parents[1] / "Общие компоненты/macro20" / (name + ".c") for name in ("macro20_player", "macro20_store", "macro20_trigger", "macro20_reports")) + tuple(ROOT / "source" / name for name in ("matrix_fast.S", "rgb_publish.S", "lamp_hooks.S")) + prepare_rgb_sources(build)
    for source in sources:
        obj = build / (source.stem + ".o")
        flags = []
        if source.suffix == ".c":
            optimization = "-O2" if source.stem == "game_tile" else "-Oz"
            flags = [optimization, "-std=c11", "-ffreestanding", "-fno-builtin", "-fno-unwind-tables",
                     "-ffunction-sections", "-fdata-sections",
                     "-fno-asynchronous-unwind-tables", "-Wall", "-Wextra", "-Werror", "-fstack-usage",
                     "-Xclang", "-fdump-record-layouts", "-Xclang", "-fdump-record-layouts-simple",
                     f'-DFIRMWARE_VERSION="{firmware_literal}"', "-I", build, "-I", ROOT.parents[1] / "Общие компоненты/macro20"]
            for include in RGB_ENGINE_INCLUDES:
                flags.extend(("-I", include))
        compiler_output = run("clang", "--target=armv6m-none-eabi", "-mcpu=cortex-m0", "-mthumb",
                              *flags, "-c", source, "-o", obj)
        if source.suffix == ".c":
            record_layouts.append(f"=== {source.name} ===\n{compiler_output}")
        objects.append(obj)
    (evidence / "SRAM_RECORD_LAYOUTS.txt").write_text("\n".join(record_layouts), encoding="utf-8")
    run("clang", "--target=armv6m-none-eabi", "-mcpu=cortex-m0", "-mthumb", "-c",
        ROOT / "source" / "stock_hooks.S", "-o", hooks)
    unchanged_audit_objects = prove_audit_objects(build)
    stable_object_sections = prove_stable_objects(build)
    changed_usb_objects = prove_usb_rgb_objects(objects, hooks)
    run("clang", "--target=armv6m-none-eabi", "-mcpu=cortex-m0", "-mthumb", "-nostdlib", "-fuse-ld=lld",
        "-Wl,--no-undefined,--build-id=none,--gc-sections,--entry=beta_version_key",
        "-Wl,-T," + str(ROOT / "source" / "stock_extension.ld"),
        "-Wl,-Map," + str(build / "stock_extension.map"), hooks, *objects, "-o", elf)
    require(not run("llvm-nm", "-u", elf).strip(), "Unresolved stock extension symbols")
    linked = allocated_sections(elf)
    require(set(linked) == {".stock_extension", ".game_host", ".game_tile"},
            "Unexpected allocated sections in the KD image: " + str(sorted(linked)))
    symbols = extension_symbols(elf)
    run("llvm-objcopy", "-O", "binary", "--only-section=.stock_extension", elf, payload_path)
    run("llvm-objcopy", "-O", "binary", "--only-section=.game_host", elf, game_host_path)
    run("llvm-objcopy", "-O", "binary", "--only-section=.game_tile", elf, game_tile_path)
    payload = payload_path.read_bytes()
    game_host = game_host_path.read_bytes()
    game_tile = game_tile_path.read_bytes()
    require(0 < len(game_host) <= GAME_HINT_ADDRESS - GAME_HOST_START,
            "Unexpected linked game host size")
    require(0 < len(game_tile) <= GAME_HOST_START - GAME_TILE_START,
            "Unexpected linked tile compositor size")
    require(0 < len(payload) <= EXTENSION_END - EXTENSION_START and
            firmware_literal.encode("ascii") + b"\0" in payload, "Unexpected linked payload")
    require(EXTENSION_START + len(payload) <= 0x36000, "KD reactive repair exceeded its flash budget")
    disassembly = run("llvm-objdump", "-d", "--triple=thumbv6m-none-eabi", elf)
    (evidence / "STOCK_EXTENSION_DISASSEMBLY.txt").write_text(disassembly, encoding="utf-8")

    image = bytearray(stock)
    changes = []
    redirects = {}

    def replace(address, new, purpose):
        end = address + len(new)
        image[address:end] = new
        changes.append((address, end, purpose))

    for address, native_call, symbol, targets in (
        (0x03B12, 0x03978, "beta_version_key", {0x03978, 0x03B16, 0x03B9A, 0xFF10}),
        (0x101F4, 0x08F48, "beta_version_dispatch", {0x10022, 0xFF10}),
        (0x10D00, 0x08F48, "single_screen_dispatch", {0x1192A, 0x10E0C}),
        (0x00512, 0x10C98, "transport_event", {0x10C98, 0x00516}),
        (0x00480, 0x07A2C, "beta_rgb_stock_tick", {0x00484, 0x0B824, 0x12260, 0x122E2, 0xFF10}),
        (0x0409C, 0x03D88, "beta_rgb_stock_key", {0x040A0}),
        (0x00858, 0x00D62, "beta_kd_start", {0x00D62, 0x6D18, 0x6F78, 0x085C}),
        (0x00878, 0x0FED4, "single_screen_start", {0xEFE6, 0xF1B6, 0x087C}),
        (0x01048, 0x01414, "beta_usb_bus_reset", {0x01414, 0x0104C}),
        (0x01E4C, 0x01D84, "beta_feature_get_hook", {0x01D84, 0x01374, 0x012B6, 0x01E50}),
        (0x0B858, 0x0FED4, "single_screen_start", {0xEFE6, 0xF1B6, 0xB85C}),
        (0x01A08, 0x08D4E, "beta_boot_notice_hook", {0x08D4E, 0x01A0C, 0xF1B6}),
        (0x0190A, 0x0167E, "beta_lamp_descriptor_hook", {0x0167E, 0x0190E}),
        (0x01942, 0x012A4, "beta_lamp_setup_hook", {0x012A4, 0x01946}),
        (0x019A4, 0x018D8, "beta_lamp_standard_hook", {0x018D8, 0x019A8}),
        (0x019AA, 0x01E7A, "beta_lamp_class_hook", {0x01E7A, 0x019AE}),
        (0x01084, 0x01A64, "beta_lamp_out_hook", {0x01A64, 0x01088}),
    ):
        require(stock[address:address + 4] == thumb_bl(address, native_call),
                f"Stock call mismatch at {address:#x}")
        target = symbols[symbol]
        require(EXTENSION_START <= target < EXTENSION_START + len(payload), "Entry outside linked payload")
        replace(address, thumb_bl(address, target), symbol)
        redirects[address] = targets

    for site, keep_count in ((0x101F4, 8), (0x10EB6, 5)):
        table = site + 4
        count = stock[table]
        offsets = stock[table + 1:table + 1 + keep_count] + bytes([stock[table + 1 + count]])
        shortened = bytes([keep_count]) + offsets
        replace(table, shortened + b"\xff" * (count + 2 - len(shortened)), "One-screen switch table")
        redirects.setdefault(site, {0x8F48}).update(table + 2 * offset for offset in offsets)
    replace(0x10D04, b"\xff" * 19, "Delete 17-mode selector")

    def branch(address, target, purpose):
        displacement = target - address - 4
        require(displacement % 2 == 0 and -2048 <= displacement <= 2046, "Thumb branch out of range")
        replace(address, struct.pack("<H", 0xE000 | ((displacement >> 1) & 0x7FF)), purpose)
        redirects[address] = {target}

    require(stock[0x55E:0x562] == bytes.fromhex("37483749"), "Stock timeout continuation differs")
    replace(0x55E, thumb_bl(0x55E, symbols["beta_version_expire"]), "Existing LCD timeout posts restore job")
    redirects[0x55E] = {0x562, 0xFF10}
    branch(0x562, 0x580, "Return to stock periodic path after timeout")

    require(stock[0x740:0x748] == bytes.fromhex("d0480078d2280ed0"),
            "Stock factory-reset timeout dispatcher differs")
    replace(0x740, thumb_bl(0x740, symbols["beta_hold_expired"]),
            "Dispatch factory reset only for the armed Fn+Delete")
    redirects[0x740] = {0x744, 0xFF10}
    require(stock[0x1AAC:0x1AB0] == bytes.fromhex("0024a000"), "Stock Feature receive differs")
    replace(0x1AAC, thumb_bl(0x1AAC, symbols["beta_feature_out_hook"]),
            "Separate MEDVED Feature requests from the stock BOOT buffer")
    redirects[0x1AAC] = {0x1358, 0x1A9A, 0x1AC6}
    require(stock[0x19D4:0x19D8] == bytes.fromhex("68697449"), "Stock Feature status differs")
    replace(0x19D4, thumb_bl(0x19D4, symbols["beta_feature_status_hook"]),
            "Keep BOOT magic exclusive to stock Feature requests")
    redirects[0x19D4] = {0x19D8, 0x1A1C}

    require(stock[0x127DA:0x127DC] == bytes.fromhex("8de0"), "Stock FMC PWM path differs")
    branch(0x127DA, 0x12990, "Advance empty PWM slots without loading match values during Flash erase")

    require(stock[0x0886:0x088A] == thumb_bl(0x0886, 0x042A) and
            stock[0x0890:0x0894] == thumb_bl(0x0890, 0x40BE) and
            stock[0x08A2:0x08A6] == thumb_bl(0x08A2, 0x10CC8) and
            stock[0x08A6:0x08AA] == thumb_bl(0x08A6, 0x101A2) and
            stock[0x08BA:0x08BC] == bytes.fromhex("e3e7") and
            stock[0x08C0:0x08C2] == bytes.fromhex("e0e7"),
            "Stock foreground schedule differs")
    for site, target, purpose in (
        (0x0886, 0x40BE, "Consume the matrix before background work"),
        (0x088C, 0x042A, "Run periodic work after HID"),
        (0x0890, 0x10CC8, "Run the LCD event worker after HID"),
        (0x0894, 0x101A2, "Run the LCD transfer worker after HID"),
    ):
        replace(site, thumb_bl(site, target), purpose)
        redirects[site] = {target, site + 4}
    branch(0x088A, 0x08AA, "Send key reports before periodic and LCD work")
    branch(0x0898, 0x0884, "Return to watchdog and input")
    branch(0x08BA, 0x088C, "UART return to periodic and LCD work")
    branch(0x08C0, 0x088C, "USB return to periodic and LCD work")
    require(stock[0x0428:0x042A] == bytes.fromhex("70bd"), "Stock USB foreground return differs")
    branch(0x0428, 0x089A, "Send HID before the stock vendor service")
    replace(0x089A, thumb_bl(0x089A, symbols["beta_vendor_tail"]), "Stock USB vendor tail")
    redirects[0x089A] = {0x04DBE}
    replace(0x089E, bytes.fromhex("00bf") * 6, "Remove superseded main-loop calls")
    require(stock[0x8AA:0x8AE] == thumb_bl(0x8AA, 0x4F34) and
            stock[0x8AE:0x8B6] == bytes.fromhex("8a480078002802d0"), "Unexpected native USB/UART order")
    replace(0x8AA, bytes.fromhex("8b480078002804d0") + thumb_bl(0x8B2, 0x4F34),
            "Send wired HID before a legacy UART handshake can block")
    redirects[0x8AA] = {0x8B2, 0x8BC}
    redirects[0x8B2] = {0x4F34, 0x8B6}

    require(stock[0x6BF0:0x6BF4] == struct.pack("<I", 0x20001431), "Stock matrix buffer differs")
    replace(0x6BF0, struct.pack("<I", 0x20007E60), "Separate IRQ acquisition from foreground matrix snapshot")
    require(stock[0x40CA:0x40CE] == bytes.fromhex("0024ba4d"), "Stock matrix entry differs")
    replace(0x40CA, thumb_bl(0x40CA, symbols["beta_matrix_take_snapshot"]), "Release the scanner before debounce and HID")
    redirects[0x40CA] = {0x40CE}
    require(stock[0x4136:0x4138] == bytes.fromhex("7770"), "Stock matrix ready clear differs")
    replace(0x4136, bytes.fromhex("00bf"), "Keep the next snapshot published by IRQ")
    redirects[0x4136] = {0x4138}
    for site in (0x6B3A, 0x6B52):
        require(stock[site:site + 4] == bytes.fromhex("7d703470"), "Stock matrix wrap differs")
        replace(site, thumb_bl(site, symbols["beta_matrix_wrap"]), "End the IRQ scan at column seventeen")
        redirects[site] = {0x6B6E}

    require(stock[0x4272:0x427C] == bytes.fromhex("02f09afe544801684904") and
            previous[HEADER_BYTES + 0x4272:HEADER_BYTES + 0x4276] == stock[0x4272:0x4276] and
            previous[HEADER_BYTES + 0x427A:HEADER_BYTES + 0x427C] == bytes.fromhex("1de0") and
            stock[0x42B8:0x42BA] == bytes.fromhex("10bd"), "Unexpected stock matrix sample path")
    replace(0x4276, thumb_bl(0x4276, symbols["beta_matrix_sample_rows"]), "Sample each GPIO row port once")
    redirects[0x4276] = {0x427A}
    branch(0x427A, 0x42B8, "Retain the native matrix return")

    require(stock[0x6E24:0x6E30] == bytes.fromhex("307008223c490120f9f7b2fe") and
            previous[HEADER_BYTES + 0x6E28:HEADER_BYTES + 0x6E30] == bytes.fromhex("02e000bf00bf00bf"),
            "Unexpected native keyboard send during SPI wait")
    # Reproduce the sealed prefix for the earlier pruning passes. The
    # retired UART and its private SPI writer are erased in the final pass.
    image[0x6E24:0x6E28] = detached_parent_code[0x6E24:0x6E28]
    redirects[0x6E24] = {0x6E28, 0xB94}
    branch(0x6E28, 0x6E30, "Continue the stock SPI wait")
    replace(0x6E2A, bytes.fromhex("00bf") * 3, "Remove unconditional keyboard dirty clear path")

    # Same GPIO write-mask fix as the approved 1.4.11 image. BSET/BCLR are
    # write-only aliases, so their read values must not reach an OR/store.
    shared_gpio_sites = (
        (0x6A6E, 1, 0, 0x28), (0x6A84, 1, 0, 0x28),
        (0x6864, 0, 2, 0x24), (0x6884, 0, 2, 0x24), (0x68A4, 0, 2, 0x24),
        (0x68E6, 0, 1, 0x24), (0x6904, 1, 2, 0x24), (0x6924, 1, 2, 0x24),
        (0x6944, 0, 2, 0x24), (0x69A6, 1, 0, 0x24), (0x69EC, 0, 2, 0x24),
        (0x6A0C, 1, 2, 0x24), (0x6A2C, 0, 2, 0x24),
        (0x1272C, 1, 6, 0x28), (0x12742, 1, 2, 0x28),
        (0x127FE, 3, 2, 0x24), (0x1280E, 3, 2, 0x24), (0x1281E, 3, 2, 0x24),
        (0x1283C, 2, 6, 0x24), (0x1284A, 3, 2, 0x24), (0x1285A, 3, 2, 0x24),
        (0x1286A, 3, 2, 0x24), (0x12898, 2, 6, 0x24),
        (0x128BE, 3, 2, 0x24), (0x128CE, 3, 2, 0x24), (0x128DE, 3, 2, 0x24),
        (0xEF58, 1, 4, 0x28), (0xEF66, 0, 4, 0x24), (0xEFEE, 0, 4, 0x24),
        (0xF004, 0, 4, 0x28), (0xF010, 0, 4, 0x24),
    )
    for site, dest, base, offset in shared_gpio_sites:
        native = struct.pack("<H", 0x6800 | ((offset // 4) << 6) | (base << 3) | dest)
        mask_only = struct.pack("<H", 0x2000 | (dest << 8))
        require(stock[site:site + 2] == native and previous[HEADER_BYTES + site:HEADER_BYTES + site + 2] == mask_only,
                f"Unexpected write-only GPIO read at {site:#x}")
        replace(site, mask_only, "Write only the intended GPIO mask")

    require(stock[0x3992:0x3994] == bytes.fromhex("e179"), "Stock Fn selector differs")
    replace(0x3992, bytes.fromhex("0021"), "Preserve only normal stock key selection")
    redirects[0x3992] = {0x3994}
    branch(0x3A3A, 0x3A84, "Preserve only normal stock release selection")
    branch(0x3ADA, 0x3B12, "Remove stock Fn+Ctrl arrow combinations")
    branch(0x2D7C, 0x2DBA, "Retain base assignments, detach legacy Fn assignment page")
    require(stock[0x3B3C:0x3B40] == bytes.fromhex("e3282cd0"), "Stock Win lock differs")
    replace(0x3B3C, thumb_bl(0x3B3C, symbols["beta_win_lock"]),
            "Apply MEDVED Win lock to effective GUI usages")
    redirects[0x3B3C] = {0x3B48, 0x3B9A}
    for base, count in ((0x13438, 24), (0x13468, 24), (0x13498, 23), (0x134C6, 23)):
        for slot in range(count):
            replace(base + slot * 2 + 1, b"\xff", "Remove factory Fn binding")

    for address, target, purpose in (
        (0x07EE, 0x07FC, "Remove LCD diagnostic entry"),
        (0x22BC, 0x2250, "Remove input-switch scene"),
        (0x23DE, 0x2432, "Wheel volume up without LCD menu"),
        (0x2454, 0x24AC, "Wheel volume down without LCD menu"),
        (0x24D4, 0x24F8, "Release wheel consumer report directly"),
        (0x3362, 0x3288, "Consume legacy screen-cycle shortcut"),
        (0x3674, 0x369C, "Keep reset hold without LCD prompt"),
        (0x3696, 0x369C, "Legacy reset release without LCD redraw"),
        (0x36F8, 0x37A0, "Direct mute without LCD menu"),
        (0x4516, 0x4562, "Remove USB resource progress drawing"),
        (0x6620, 0x6640, "Remove UART resource percentage drawing"),
        (0x6680, 0x6640, "Remove UART resource progress drawing"),
        (0x7B9E, 0x7BA6, "RTC read independent of LCD scene"),
        (0x1AE6, 0x1A9A, "Detach direct legacy USB PWM writer"),
        (0x4A9C, 0x4AB8, "Reject legacy direct RGB command 20"),
        (0x4A16, 0x4AB8, "Reject legacy RGB record write 13"),
        (0x4A46, 0x4AB8, "Reject legacy configuration write 17"),
    ):
        branch(address, target, purpose)

    def remove_call(address, target, purpose):
        require(stock[address:address + 4] == thumb_bl(address, target), f"Unexpected call at {address:#x}")
        replace(address, bytes.fromhex("00bf00bf"), purpose)
        redirects[address] = {address + 4}

    require(stock[0x536:0x538] == bytes.fromhex("3f49") and
            stock[0x548:0x54C] == thumb_bl(0x548, 0xDFEE), "Unexpected native deferred LCD save")
    branch(0x536, 0x54C, "Bypass deferred internal Flash save for old LCD scenes")
    remove_call(0x548, 0xDFEE, "Detach the old LCD timer from internal Flash")
    for site in (0x4418, 0x44C4):
        require(stock[site:site + 2] == bytes.fromhex("a871"), "Unexpected native LCD save request")
        replace(site, bytes.fromhex("00bf"), "Remove old LCD Flash save request; retain RTC update")
        redirects[site] = {site + 2}
    remove_call(0xB834, 0xB02A, "Skip resetting the unused stock opacity frame")
    remove_call(0xB078, 0xB02A, "Skip the initial clear of the unused stock opacity frame")
    remove_call(0xB03E, 0xB02A, "Skip clearing stock opacity before overwriting the whole frame")
    remove_call(0x9D0, 0x6CE2, "Remove the disconnected stock indicator timer")
    remove_call(0x0A02, 0xE0A6, "Remove timers used only by the disabled stock RGB renderer")
    remove_call(0x0444, 0x8EA0, "Detach the stock LCD DMA timer before the inherited pruning proofs")
    for site in (0x057C, 0x334E, 0x3614, 0x3698, 0x4584, 0x643C, 0x6660, 0x119A8):
        remove_call(site, 0x10870, "Stop obsolete LCD refresh from clearing the shared notice queue")
    for site in (0x07A4, 0x22B2, 0x22B8):
        remove_call(site, 0xFF10, "Do not queue discarded stock LCD messages")
    require(stock[0x9BA:0x9C0] == bytes.fromhex("554801250570"), "Unexpected native GPIO serial tick")
    for site in (0x9BA, 0x9BE):
        replace(site, bytes.fromhex("00bf"), "Remove the unused stock GPIO serial tick")
        redirects[site] = {site + 2}

    uart_receive = 0x125AE
    require(stock[uart_receive:0x125B8] == bytes.fromhex("464d50782c54401c5070") and
            previous[HEADER_BYTES + uart_receive + 4:HEADER_BYTES + 0x125B8] == bytes.fromhex("00bf") * 3,
            "Unexpected UART receive append sequence")
    image[uart_receive:0x125B8] = detached_parent_code[uart_receive:0x125B8]
    redirects[uart_receive] = {0x125B8}

    # Reproduce the prior stock prefix for the inherited pruning proofs.
    # This Feature-write wrapper is erased in the final retired-I/O pass.
    require(stock[0x4710:0x4716] == bytes.fromhex("1021") + thumb_bl(0x4712, 0x20FE),
            "Unexpected stock Feature write size or call")
    for address, old, new in (
        (0x2100, "ffb0ffb082b0", "90b000bf00bf"),
        (0x2126, "7fb07fb002b0", "10b000bf00bf"),
    ):
        require(stock[address:address + 6] == bytes.fromhex(old) and
                previous[HEADER_BYTES + address:HEADER_BYTES + address + 6] == bytes.fromhex(new),
                f"Unexpected stack adjustment at {address:#x}")
        replace(address, bytes.fromhex(new), "Limit native Feature write scratch to 64 bytes")

    detached_calls = 0
    for target, callers in (
        (0x6C5C, (0x6CDC,)),
        (0x788E, (0x63F4, 0x6400, 0x7B2C, 0x7B46)),
        (0xDAF0, (0x3320, 0x3458, 0x46AC, 0x6314, 0xDC54)),
        (0x10C34, (0x064E, 0x3384, 0x3396, 0x441A)),
        (0x1206C, (0x3328, 0x3460, 0x3566, 0x358C, 0x35B2, 0x35D8, 0x36A8, 0x36B4, 0x36CC, 0x36D8)),
    ):
        previous_entry = b"\xff\xff" if target in (0x10C34, 0x1206C) else bytes.fromhex("7047")
        require(previous[HEADER_BYTES + target:HEADER_BYTES + target + 2] == previous_entry,
                f"Detached stock routine differs at {target:#x}")
        for address in callers:
            require(previous[HEADER_BYTES + address:HEADER_BYTES + address + 4] == bytes.fromhex("00bf00bf"),
                    f"Obsolete no-op call differs at {address:#x}")
            remove_call(address, target, "Remove call to a detached stock routine")
            detached_calls += 1

    remove_call(0x4DC, 0x121AA, "Remove retired animation producer before historical cleanup audits")
    remove_call(0x36A, 0x4DBE, "Run the stock vendor service after HID")
    for address, target, purpose in (
        (0x0860, 0x7800, "Remove UART effect startup"),
        (0x0864, 0xE2FE, "Remove stock extra effect startup"),
        (0x09C4, 0xDE2C, "Remove stock effect decay tick"),
        (0x09C8, 0xE08E, "Remove stock effect phase tick"),
        (0x09CC, 0xEF02, "Remove stock extra phase tick"),
        (0x0A06, 0xEF1C, "Remove stock extra effect scheduling"),
        (0xB854, 0xE2FE, "Remove stock effect restart after factory reset"),
    ):
        remove_call(address, target, purpose)
    for address, purpose in (
        (0x788E, "Detach legacy UART PWM writer"),
        (0xDAF0, "Detach legacy effect initializers"),
        (0x6C5C, "Detach stock reserved PWM indicator writer"),
    ):
        replace(address, bytes.fromhex("7047"), purpose)
        redirects[address] = set()
    for address in (0x6D4, 0x83A, 0x341C, 0x460E, 0x10872):
        remove_call(address, 0x7B9C, "Detach RTC from automatic scene and unrelated operations")

    detached = set()
    with (AUDIT / "tables/CALL_ARGUMENT_CONSTANTS.csv").open(encoding="utf-8-sig", newline="") as handle:
        for row in csv.DictReader(handle):
            target = int(row["callee"], 16)
            if target not in (0xFF10, 0x10C98):
                continue
            address = int(row["instruction"], 16)
            value = int(row["r0"], 16)
            if address in detached or (target == 0xFF10 and value < 8) or (
                target == 0x10C98 and value in (1, 2, 3, 4, 14)
            ):
                continue
            remove_call(address, target, f"Detach stock LCD producer {value}")
            detached.add(address)

    frame_writers = set()
    with (AUDIT / "tables/LCD_FRAME_ADDRESS_WRITERS.csv").open(encoding="utf-8-sig", newline="") as handle:
        for row in csv.DictReader(handle):
            address = int(row["instruction"], 16)
            if address in frame_writers:
                continue
            opcode = struct.unpack_from("<H", stock, address)[0]
            require(row["address"] == "0x200001fc" and row["operation"] == "str" and
                    row["width"] == "4" and (opcode & 0xF800) == 0x6000,
                    f"Unexpected LCD frame writer at {address:#x}")
            replace(address, bytes.fromhex("00bf"), "Detach old LCD frame address")
            redirects[address] = {address + 2}
            frame_writers.add(address)
    for address, purpose in ((0x064C, "Do not select the old animation scene"),
                             (0x069C, "Do not select the old clock scene"),
                             (0x06DA, "Do not select the old clock scene"),
                             (0x4486, "RTC update without changing screen"),
                             (0x4580, "USB resource completion always returns home"),
                             (0x665C, "UART resource completion always returns home")):
        replace(address, bytes.fromhex("00bf"), purpose)
        redirects[address] = {address + 2}
    for address, purpose in ((0x10C34, "Remove external animation loader"),
                             (0x1206C, "Remove secondary Fn display feedback")):
        replace(address, bytes.fromhex("7047"), purpose)
        redirects[address] = set()

    remove_call(0x086C, 0x6D18, "Initialize SPI1 before restoring external settings")
    for site, targets in (
        (0x6512, {0x6516, 0x6668, 0x8C62}),
        (0x655E, {0x6562, 0x6668, 0x4E80, 0x8C62}),
        (0x6618, {0x661C}),
    ):
        image[site:site + 4] = detached_parent_code[site:site + 4]
        redirects[site] = targets
    # Reconstruct the old prefix for the inherited pruning proofs. These
    # four sealed BLs are replaced or erased before the new image is emitted.
    for site, targets in (
        (0x4AA2, set()), (0x4AA6, set()),
        (0x44E2, {0x44E6, 0x459C, 0x8C62}), (0x4510, {0x4514}),
    ):
        image[site:site + 4] = ep3_parent_code[site:site + 4]
        redirects[site] = targets
    removed = prune_display(redirects, replace)
    obsolete = prune_obsolete(redirects, replace, image)
    parent_code = parent[HEADER_BYTES:HEADER_BYTES + CODE_BYTES]
    keyed = prune_keyed_glyphs(image, redirects, replace, parent_code)
    ascii_text = prune_ascii_text(image, redirects, replace, parent_code)
    leftovers = prune_stock_leftovers(image, redirects, replace, parent_code)
    # Control Center uses MVE2 for settings and the ROM for firmware writes.
    # These stock USER cases erase before validating the length. Keep the
    # existing validator's reject response, before any write can start.
    require(image[0x4AB8:0x4ABC] == bytes.fromhex("0020d7e7"), "Stock vendor reject path differs")
    for address, original, purpose in (
        (0x49F6, "252080020df0", "Reject obsolete USER Flash write 11 before erase"),
        (0x4A06, "2b2080020df0", "Reject obsolete USER Flash write 27 before erase"),
        (0x4A26, "272080020df0", "Reject obsolete USER Flash write 23 before erase"),
        (0x4A36, "052040030df0", "Reject obsolete USER Flash write 15 before erase"),
        (0x4A70, "09f0bdfa0020", "Reject obsolete USER Flash save F0"),
        (0x4A88, "7048fd230178", "Reject obsolete out-of-range PWM readback F5"),
    ):
        require(image[address:address + 6] == bytes.fromhex(original),
                f"Unexpected obsolete USER vendor handler at {address:#x}")
        branch(address, 0x4AB8, purpose)
    # SET and GET use the same stock scratch packet. Reject the execution
    # cases too, so a replaced packet cannot reach a retired state.
    require(image[0x4B80:0x4B86] == bytes.fromhex("e5710d706561"),
            "Stock vendor GET cleanup path differs")
    for address, original in (
        (0x4BBC, "0a700920"), (0x4BEC, "0a700920"),
        (0x4C26, "e5700a70"), (0x4C96, "e5700a70"),
        (0x4CC8, "0a703120"), (0x4CF8, "0a700120"),
        (0x4D10, "0a700220"), (0x4D1C, "26732571"),
    ):
        require(image[address:address + 4] == bytes.fromhex(original),
                f"Unexpected obsolete USER vendor GET entry at {address:#x}")
        branch(address, 0x4B80, "Close obsolete USER write or PWM path at GET dispatch")
    ep3 = prune_ep3(image, ep3_parent_code, require, replace, branch, redirects, thumb_bl)
    for site in (0x4AA2, 0x4AA6, 0x44E2, 0x4510):
        require(image[site:site + 4] != ep3_parent_code[site:site + 4], "Retained old EP3 hook")
    retired_io = prune_retired_io(image, io_parent_code, require, replace, branch, redirects, thumb_bl)
    # The raw column snapshot has six row bits. The upper two passes only
    # shifted zero, and the final row counter is used only for rows 0..5.
    column_loop = bytes.fromhex("e078401cc0b2e0700828ddd370bd")
    require(image[0x40B0:0x40BE] == cleanup_parent_code[0x40B0:0x40BE] == column_loop,
            "Stock matrix change loop differs")
    require(image[0x4120:0x4124] == thumb_bl(0x4120, 0x4070), "Stock matrix change caller differs")
    replace(0x40B8, bytes.fromhex("0628"), "Process only the six sampled rows of each changed column")
    gpio_serial = prune_gpio_serial(image, cleanup_parent_code, require, replace, redirects, sources, thumb_bl)
    inactive_helpers = prune_inactive_helpers(image, helper_parent_code, rtc_parent_code,
                                              require, replace, redirects, sources, thumb_bl)
    detached_stock = prune_detached_stock(image, detached_parent_code, require, replace,
                                          branch, redirects, sources)
    layout = (ROOT / "source" / "sram_layout.h").read_text(encoding="utf-8")
    snapshot = re.search(r"^#define BETA_MATRIX_SNAPSHOT_ADDRESS (0x[0-9A-Fa-f]+)$", layout, re.M)
    require(snapshot is not None, "Matrix snapshot address is missing from the SRAM map")
    snapshot_address = int(snapshot[1], 16)
    require(0x20007E58 <= snapshot_address <= 0x20007E80 - 17 and snapshot_address % 4 == 1,
            "Unaligned matrix snapshot or overlap with neighboring SRAM owners")
    require(image[0x6BF0:0x6BF4] == detached_parent_code[0x6BF0:0x6BF4] == struct.pack("<I", 0x20007E60),
            "Stock matrix capture base differs")
    replace(0x6BF0, struct.pack("<I", snapshot_address), "Align the scanner snapshot with the consumer buffer")
    # The snapshot hook restores r5 to the matrix-state base. The column loop
    # and its 4070 callee preserve it, so the literal need only be loaded once.
    require(image[0x43B8:0x43BC] == bytes.fromhex("20140020") and
            image[0x40CA:0x40CE] == thumb_bl(0x40CA, symbols["beta_matrix_take_snapshot"]) and
            image[0x4070:0x4072] == bytes.fromhex("70b5") and
            image[0x40BC:0x40BE] == bytes.fromhex("70bd"),
            "Unexpected matrix state base or column calling convention")
    for address, old, new in ((0x40CE, "ba48", "2846"), (0x40D0, "b94a", "2a46"), (0x410C, "aa48", "2846")):
        require(image[address:address + 2] == detached_parent_code[address:address + 2] == bytes.fromhex(old),
                f"Unexpected matrix-state literal load at {address:#x}")
        replace(address, bytes.fromhex(new), "Reuse the matrix-state base already held in r5")
    uart = prune_uart(image, detached_parent_code, require, replace, branch, redirects, thumb_bl)
    require(image[0x412C:0x4130] == stock[0x412C:0x4130] == thumb_bl(0x412C,0x2B9E),
            "Legacy pair runner call differs")
    replace(0x412C,b"\x00\xbf"*2,"Detach superseded unsafe pair-stream macro player")
    redirects[0x412C]={0x4130}
    # Keep inherited cleanup proofs byte-exact, then replace only the six
    # explicitly audited stock macro/send calls. FIFO implementation stays stock.
    for address, native_call, symbol, targets in (
        (0x04144, 0x027AA, "beta_macro_tick", {0x4148}),
        (0x0037A, 0x00B94, "beta_macro_keyboard", {0x37E}),
        (0x00392, 0x00B94, "beta_macro_nkro", {0x396}),
        (0x003D6, 0x00B94, "beta_macro_consumer", {0x3DA}),
        (0x003E8, 0x00B94, "beta_macro_system", {0x3EC}),
        (0x003FA, 0x00B94, "beta_macro_mouse", {0x3FE}),
    ):
        require(image[address:address+4] == stock[address:address+4] == thumb_bl(address,native_call),
                f"Native macro/send call differs at {address:#x}")
        replace(address,thumb_bl(address,symbols[symbol]),symbol)
        redirects[address]=targets

    # BSET/BCLR are write-only (SONiX 1.8, 5.3.10/11). Complete the old
    # mask-only fix for retained matrix, PWM, indicator, backlight and RTC
    # paths. In particular no port-0 reader may echo NOR CS into a mask.
    # Apply after the immutable historical pruning proofs, without changing
    # their input prefixes or any retired LCD DMA routine.
    retained_gpio_sites = (
        (0x4186, 0, 1, 0x24),
        (0x418E, 0, 1, 0x24),
        (0x4196, 1, 0, 0x24),
        (0x419E, 1, 0, 0x24),
        (0x41A6, 1, 0, 0x24),
        (0x41B0, 1, 0, 0x24),
        (0x41BA, 0, 1, 0x24),
        (0x41C4, 0, 1, 0x24),
        (0x41CE, 1, 0, 0x24),
        (0x41D6, 1, 0, 0x24),
        (0x41DE, 1, 0, 0x24),
        (0x41E8, 1, 0, 0x24),
        (0x41F2, 1, 0, 0x24),
        (0x41FE, 1, 0, 0x24),
        (0x420A, 1, 0, 0x24),
        (0x4216, 0, 1, 0x24),
        (0x421E, 0, 1, 0x24),
        (0x6824, 0, 6, 0x24),
        (0x6844, 1, 6, 0x24),
        (0x68C4, 0, 5, 0x24),
        (0x6964, 0, 5, 0x24),
        (0x6984, 1, 5, 0x24),
        (0x69C4, 0, 6, 0x24),
        (0x6A4C, 1, 5, 0x24),
        (0x6A64, 1, 0, 0x28),
        (0x6A78, 1, 0, 0x28),
        (0x7EBE, 1, 4, 0x24),
        (0x7ECA, 0, 4, 0x24),
        (0xB53A, 2, 0, 0x28),
        (0xB548, 2, 0, 0x28),
        (0xB558, 2, 0, 0x28),
        (0xF1C2, 2, 0, 0x24),
        (0xF1D6, 2, 0, 0x28),
        (0xF3A4, 1, 0, 0x28),
        (0xF3C8, 1, 0, 0x24),
        (0x12722, 1, 4, 0x28),
        (0x12736, 1, 3, 0x28),
        (0x127DE, 2, 4, 0x24),
        (0x127EE, 2, 4, 0x24),
        (0x1282E, 2, 3, 0x24),
        (0x1287A, 2, 3, 0x24),
        (0x1288A, 2, 3, 0x24),
        (0x128A6, 2, 4, 0x24),
        (0x128EE, 2, 3, 0x24),
        (0x129F6, 0, 4, 0x28),
        (0x12A02, 0, 4, 0x24),
        (0x12A10, 0, 4, 0x24),
        (0x12A24, 1, 4, 0x24),
        (0x12A3A, 0, 4, 0x24),
        (0x12A52, 0, 4, 0x28),
        (0x12A70, 0, 6, 0x28),
        (0x12A7A, 0, 6, 0x24),
        (0x12A86, 0, 6, 0x28),
        (0x12A96, 0, 6, 0x24),
        (0x12AAE, 0, 6, 0x28),
        (0x12ABA, 0, 4, 0x24),
        (0x12AD2, 0, 4, 0x24),
        (0x12ADE, 0, 4, 0x28),
        (0x12AEA, 0, 4, 0x28),
        (0x12BCC, 0, 4, 0x28),
        (0x12BD8, 0, 4, 0x24),
        (0x12BE6, 0, 4, 0x28),
        (0x12BEC, 0, 4, 0x24),
        (0x12C12, 0, 6, 0x28),
        (0x12C1E, 0, 6, 0x24),
        (0x12C3C, 0, 6, 0x28),
    )
    for site, dest, base, offset in retained_gpio_sites:
        native = struct.pack("<H", 0x6800 | ((offset // 4) << 6) | (base << 3) | dest)
        mask_only = struct.pack("<H", 0x2000 | (dest << 8))
        require(image[site:site + 2] == stock[site:site + 2] == native and
                artifact_parent_code[site:site + 2] == mask_only,
                f"Unexpected retained write-only GPIO read at {site:#x}")
        replace(site, mask_only, "Write the exact retained GPIO mask without reading a write-only alias")

    # Historical cleanup proofs first see their exact retired NOP prefix.
    # Restore the new live edge only AFTER all immutable parent audits.
    require(image[0x4DC:0x4E0] == b"\xff" * 4 and
            image[0x4D4:0x4D6] == bytes.fromhex("04e0") and
            image[0x4BA:0x4BC] == bytes.fromhex("11e0") and
            stock[0x4DC:0x4E0] == thumb_bl(0x4DC, 0x121AA),
            "Unexpected native animation slot before restoration")
    movie_tick = symbols["beta_theme_movie_tick"]
    require(EXTENSION_START <= movie_tick < EXTENSION_START + len(payload),
            "Movie deadline entry outside linked payload")
    # Both retained periodic routes previously skipped the erased tail. Rejoin
    # only the restored call, leaving retired transport producers unreachable.
    branch(0x4D4, 0x4DC, "Skip retired transport calls, enter restored movie deadline")
    branch(0x4BA, 0x4DC, "Restore the native alternate route to the movie deadline")
    replace(0x4DC, thumb_bl(0x4DC, movie_tick),
            "Reuse native 2ms periodic animation slot for one-shot movie deadlines")
    redirects[0x4DC] = {0x4E0, 0xFF10}
    require(image[0x1A18:0x1A1C] == stock[0x1A18:0x1A1C] == thumb_bl(0x1A18, 0x014C),
            "Unexpected stock ROM handoff")
    replace(0x1A18, thumb_bl(0x1A18, symbols["beta_clean_boot_handoff"]),
            "Clear volatile user data before the stock ROM handoff on a verified full clean")
    redirects[0x1A18] = {0x014C, 0x1A1C}
    for address, old, symbol, destinations in (
        (0x243E, bytes.fromhex("00218170"), "beta_wheel_up", {0x2442}),
        (0x24B8, bytes.fromhex("00218170"), "beta_wheel_down", {0x24BC}),
        (0x37AE, bytes.fromhex("e2204870"), "beta_wheel_mute", {0x37B2}),
    ):
        require(image[address:address + 4] == stock[address:address + 4] == old,
                f"Unexpected stock wheel/media code at {address:#x}")
        replace(address, thumb_bl(address, symbols[symbol]), "Queue the theme event and preserve the native media action")
        redirects[address] = destinations
    require(image[0x0444:0x0448] == bytes.fromhex("00bf00bf"), "Retired LCD timer is active")
    require(image[0x443E:0x4442] == stock[0x443E:0x4442] == thumb_bl(0x443E, 0x7D40),
            "Unexpected stock time writer call")
    replace(0x443E, thumb_bl(0x443E, symbols["beta_rtc_write_and_refresh"]),
            "Keep the stock RTC writer and request a theme clock refresh")
    redirects[0x443E] = {0x7D40, 0x4442}
    for address in (0x0266, 0x0348):
        require(image[address:address + 4] == stock[address:address + 4] == thumb_bl(address, 0xF384),
                f"Unexpected stock LCD sleep call at {address:#x}")
        replace(address, thumb_bl(address, symbols["beta_lcd_sleep"]),
                "Quiesce theme DMA before the stock LCD sleep routine")
        redirects[address] = {0xF384, address + 4}
    for site, (name, awake, old) in RGB_USB_SLEEP_GATES.items():
        require(image[site:site + 4] == stock[site:site + 4] == old,
                f"Unexpected native idle instructions at {site:#x}")
        replace(site, thumb_bl(site, symbols[name]),
                "Keep RGB scanning when lighting is enabled during native idle or USB suspend")
        redirects[site] = {site + 4, awake}
    replace(EXTENSION_START, payload, "MEDVED RGB, LCD, Fn and durable settings")
    replace(BCD_DEVICE_ADDRESS, struct.pack("<H", bcd_device), "USER USB bcdDevice")
    require(image[0x58:0x5C] == stock[0x58:0x5C] ==
            lcd_drain_parent[HEADER_BYTES + 0x58:HEADER_BYTES + 0x5C] == struct.pack("<I", 0x8E6B),
            "Stock SPI0 IRQ vector differs")
    replace(0x58, struct.pack("<I", symbols["beta_lcd_frame_irq"] | 1),
            "Close the theme display transfer only after SPI0 drains")
    for start, end in ((0x6D68, 0x6D92), (0x8E6A, 0x8EA0),
                       (0xF1DE, 0xF26C), (0xF2CE, 0xF384)):
        require(image[start:end] == stock[start:end] ==
                profile_dma_parent[HEADER_BYTES + start:HEADER_BYTES + end],
                f"Stock LCD DMA contract differs at {start:#x}")

    require(all(old == new or any(start <= i < end for start, end, _ in changes)
                for i, (old, new) in enumerate(zip(stock, image))), "Unexpected changed byte")
    for start, end in ((0, 0x58), (0x5C, 0xC0), (0x840, 0x858), (0x85C, 0x860), (0x868, 0x86C), (0x874, 0x878),
                       (0x87C, 0x886), (0x8BC, 0x8C0),
                       (0x1012, 0x1048), (0x104C, 0x1084),
                       (0x190E, 0x1942), (0x1946, 0x19A4), (0x19A8, 0x19AA), (0x19AE, 0x19D4),
                       (0x19D8, 0x1A08), (0x1A0C, 0x1A18), (0x1A1C, 0x1AAC),
                       (0x1AB0, 0x1AE6),
                       (0x1B3A, 0x1BC0), (0x1BD8, 0x1E38),
                       (0x3B16, 0x3B1E), (0x423E, 0x4276),
                       (0x13166, 0x132E8), (CODE_BYTES, IMAGE_BYTES)) + MATRIX_KEEP_RANGES + USB_FIFO_KEEP_RANGES + HARDWARE_SWITCH_INPUT_RANGES:
        require(image[start:end] == stock[start:end], f"Protected bytes changed at {start:#x}")

    require(image[GAME_TILE_START:GAME_HINT_REGION_END] ==
            b"\xff" * (GAME_HINT_REGION_END - GAME_TILE_START),
            "Retired stock glyph region is still in use")
    replace(GAME_TILE_START, game_tile, "Linked game compositor in the audited retired ASCII glyph region")
    replace(GAME_HOST_START, game_host, "Linked game storage code in the audited retired C04 glyph region")
    replace(GAME_HINT_ADDRESS, game_hint, "Read-only game prompt in the audited retired stock glyph region")
    boot_and_native = verify_native_calculator_delta(image, changes, symbols, game_hint, game_host, game_tile)
    old_product = STOCK_USB_PRODUCT.encode("utf-16le")
    new_product = GAM_USB_PRODUCT.encode("utf-16le")
    descriptor_length = len(old_product) + 2
    descriptor_end = USB_PRODUCT_ADDRESS + descriptor_length
    descriptor_header = bytes((descriptor_length, 3))
    require(len(old_product) == len(new_product) and image[0x7FEC + 15] == 2 and
            image[USB_PRODUCT_ADDRESS:descriptor_end] == descriptor_header + old_product,
            "Unexpected GAM USB product descriptor")
    for row, key in ((0x13258, b"\x03\x00\x02\x00"), (0x13264, b"\x03\x09\x02\x00")):
        require(image[row:row + 12] == key + struct.pack("<II", descriptor_length, USB_PRODUCT_ADDRESS),
                f"Unexpected GAM USB product lookup at {row:#x}")
    replace(USB_PRODUCT_ADDRESS, descriptor_header + new_product, "Identify KD87A GAM by USB iProduct")
    prove_native_prefix(previous_package, image, parent_build / "build/stock_extension.elf", elf, symbols, bcd_device)
    require(struct.unpack_from("<4H", image, 0x13504) == (0xB5, 0xB6, 0xB7, 0xCD),
            "Unexpected stock mappings for Next, Previous, Stop or Play/Pause")
    code = bytes(image[:CODE_BYTES])
    erased_tail = b"\xff" * (IMAGE_BYTES - CODE_BYTES)
    require(code + erased_tail[:-4] + MARKER == image, "ROM reconstruction would change the image")
    header = bytearray(HEADER_BYTES)
    header[:8] = b"MDVKD001"
    resources = (build / "lcd_resources.bin").read_bytes()
    version_proof = prove_stable_version(previous_package, code, resources,
                                         parent_build / "build/stock_extension.elf", elf, display_version, bcd_device)
    previous_resources = previous_package[HEADER_BYTES + CODE_BYTES:]
    require(resources[0x1eb:] == previous_resources[0x1eb:] and
            resources[:12] == previous_resources[:12] and resources[24:32] == previous_resources[24:32],
            "LCD resource geometry, BOOT notice or reset prompt changed")
    struct.pack_into("<HHIIIBBBBI", header, 8, 3, HEADER_BYTES, BOARD_ID, len(code), STOCK_LAYOUT,
                     major, minor, patch, 2, len(resources))
    header[32:64] = hashlib.sha256(code + resources).digest()
    header[64:96] = hashlib.sha256(header[:64]).digest()
    container = bytes(header) + code + resources
    filename = f"{display_version}.md"
    manifest = {
        "version": version,
        "status": "PRODUCTION_ARM_BUILT_STATIC_ONLY_HARDWARE_UNQUALIFIED",
        "stock_sha256": STOCK_SHA256,
        "previous_candidate_sha256": previous_sha,
        "patch_reference_sha256": PATCH_REFERENCE_SHA256,
        "font": font_record,
        "reset_prompt": {"lines": RESET_PROMPT, "size_px": TEXT_SIZE, "alignment": "center"},
        "lcd_notice": {"text": LCD_NOTICE, "size_px": TEXT_SIZE, "alignment": "center",
                       "background_rgb565": "0000", "text_rgb565": "FFFF",
                       "software_boot_hook": "0x1a08", "rom_entry_unchanged": "0x1fff0301"},
        "fn": {
            "status": "HARDWARE_UNQUALIFIED",
            "fixed": ["Fn+Esc", "Fn+Delete", "Fn+F1", "Fn+Win"],
            "assignable_commands": [1, 2, 3, 4, *range(6, 14), 15, 16, 17, 21],
            "removed_commands": [5, 14, 18],
            "map": "0x4b440002",
            "legacy_read_only_pages": ["0x3f400", "0x3f800"],
            "storage": "external common Fn journal 0xFF3000..0xFF5000",
            "control_center": "0.3.51",
        },
        "rgb": {"map": "0x4b520001", "effects": 9, "profiles": 3,
                "brightness_percent": [0, 20, 40, 60, 80, 100],
                "storage": ["0xFED000", "0xFF3000"], "driver": "stock PWM and matrix IRQ",
                "legacy_read_only_storage": ["0x37c00", "0x3cc00"],
                "contrast_indicators": ["Caps Lock", "Insert", "Fn Lock", "Win Lock"],
                "status_gpio": {"Caps Lock": "P1.0", "Scroll Lock": "P1.18", "Win Lock": "P3.15"},
                "engine_sources": [{"file": str(path.relative_to(ROOT.parents[2])),
                                    "sha256": sha256(path.read_bytes())}
                                   for path in RGB_ENGINE_SOURCES]},
        "input": {
            "foreground_order": ["matrix", "HID", "vendor", "periodic work", "LCD"],
            "snapshot_columns": 17,
            "sampled_rows": 6,
            "physical_keys": 87,
            "matrix_coordinates": 102,
            "changed_column_rows_processed": 6,
            "matrix_state_base_reused": True,
            "usb_receipt_retry_nominal_ms": 2000,
            "pwm_publish_accesses": {"word": 187, "halfword": 4},
        },
        "windows_lighting": {
            "interface": 4,
            "endpoint": "0x85",
            "lamps": 85,
            "reports_including_id_bytes": {"16": 23, "17": 3, "18": 30, "19": 51, "20": 10, "21": 2},
            "settings_protocol": [26, 27],
            "capability_bit": "0x400",
            "state_events_advertised": False,
            "preferred_source_bit_in_rgb_policy": "0x20",
            "usb_reset_preserves_preferred_source": True,
            "temporary_autonomous_release_preserves_preferred_source": True,
            "duplicate_windows_claim_preserves_explicit_medved_selection": True,
            "attribute_cursor_advanced_after_status_out": True,
            "padding_requires_zero": True,
            "shared_range_color_validated_once": True,
            "idle_catchup_of_medved_effects": False,
            "hardware_qualified": False,
        },
        "version_hold_nominal_ms": 1500,
        "direct_rgb_levels": {
            "operation": 36,
            "capability": "0x8000",
            "parameter_bytes": {"legacy": 4, "profile_controls": 12},
            "scope": "Independent brightness, speed and power for each of three MEDVED RGB profiles",
            "brightness_levels": [0, 1, 2, 3, 4, 5],
            "speed_levels": [1, 2, 3, 4, 5, 6],
            "apply": "Existing post-HID RGB callback",
            "completion": "RAM applied; existing background 12-byte policy journal owns durability",
            "brightness_apply": "Final PWM publication; preserves effect, key and layer configuration",
            "speed_phase": "Independent continuous clocks and fractional remainder for all three profiles; speed/4; no per-key rewrite",
            "windows_owner": "Windows RGBI brightness passes through without MEDVED master scaling; Windows retains host animation timing",
            "windows_brightness_ui": "Mirrors the existing per-device Windows Brightness value for the unique connected KD only",
            "windows_speed_ui": "Per-device Windows speed is available for Windows effects 1/2/4/5; disabled for 0/6",
            "profile_masters": "Packed in the existing external 12-byte RGB policy journal; legacy policy migrates to three equal sets",
            "windows_capture": "Pre-master foreground handoff; preserves early host partial transactions and zero-brightness colors",
            "windows_capture_per_frame_bank_copies": 0,
        },
        "profile_controls": {
            "capability": "0x10000", "query": 37, "event": "0xE1",
            "state_payload_bytes": 32, "bulk_apply": 38, "bulk_apply_body_bytes": 16,
            "late_request_protection": "Session epoch, selected profile and controls revision CAS",
            "event_transport": "Existing EP6 foreground service; subscription before snapshot; no polling",
            "fn": "Common assignments; separate20-slot macro library in external NOR",
            "durability": "RAM acknowledgement immediately; external background journal pending bit until durable",
        },
        "display_resources": {
            "capability": "0x40000", "operation": 39,
            "schema": "MLR1, schema1, 32-byte header; bound to code in MD schema3",
            "bytes": font_record["resource_bytes"], "crc32": font_record["resource_crc32"],
            "sram": ["0x20007C80", "0x20007D00"],
            "nor_slots": ["0xFEA000", "0xFEB000"],
            "slot_bytes": 4096, "slot_payload_capacity": 4056,
            "owner_seal_offset": 4088,
            "write_path": "Explicit host request; existing Fn transport work; bounded NOR task; no new main-loop handler",
            "read_path": "Foreground LCD row reads, at most 30 bytes each; no persistent bitmap SRAM cache",
            "unrecognized_interrupted_erase": "Refuse without erasing unknown data; preserve the other valid slot",
            "boot_irq": "No NOR reads or waits in USB IRQ; preserve the already drawn screen",
        },
        "store_theme": {
            "operation": 40, "capability": "0x100000", "schema": "MTH1",
            "indicator_schema": {"payload_version": 2, "footer_bytes": 24, "order": ["WIN", "CAPS", "FN", "INS"]},
            "indicator_events": {"operation": 41, "event": "0xE2", "capability": "0x400000"},
            "clock_colon": "Redraw only the colon rectangle through the existing LCD timer",
            "clock_colon_phase_ms": 1000,
            "base_colon": "Theme 2 alternates the hour and minute inks on the existing LCD timer",
            "clock_refresh": "Compose bounded LCD spans for changed digits and calendar fields only",
            "lcd_span_sram": ["0x20000480", "0x200004F8"],
            "payload_versions": [1, 2, 3, 4, 5, 6, 7, 8, 9],
            "recovery_capability": "0x200000",
            "feature_recovery": "Replays the exact EP0 receipt until the next full SET or session reset; never repeats the command",
            "display_status": "Optional INFO distinguishes durable storage from a complete LCD frame",
            "nor_slot": ["0xFCA000", "0xFEA000"], "owner_sector": "0xFC9000",
            "fast_transfer": {
                "capability": "0x08000000",
                "recovery_capability": "0x10000000",
                "compression_capability": "0x02000000",
                "command_replay_capability": "0x01000000",
                "window_discarded_status": 11,
                "wire": "MTF1 SET-only fragments; MVE2 op40 action5 raw or action6 losslessly packed with 16-bit backward references",
                "window_bytes": 768, "page_bytes": 256,
                "confirmed_progress": "Only after all window bytes are read back from NOR",
                "sram": ["0x20000600", "0x20000900"],
                "independent_rx_report_sram": ["0x20000940", "0x20000980"],
                "receipt_replay": "A byte-identical last theme command returns its correlated Feature receipt without execution",
                "decode_sram": ["0x20000A00", "0x20000D00"],
                "page_visits": "Issue after WEL check; poll and compare the full page once ready",
            },
            "profile_frame": {
                "format": 6, "capability": "0x00080000",
                "fallback_stock_irq": "0x8E6A",
                "start": "Unprimed READ header; source 8-bit; destination switches to 16-bit after LCD window commands",
                "pixels": "Prepared RGB565LE raw profile rectangles; CPU assets remain BE",
                "counter": "SDK sample: byte-count minus one, half at (byte-count minus one)/2",
                "completion": "TC then DMA-off, output TX empty and both shifters idle; restore TX8 before release",
                "sram": ["0x20000D00", "0x20000D40"],
                "playback_sram": ["0x20000900", "0x20000940"],
                "old_shared_dma_implementation": "removed",
                "legacy_format5_profiles": "disabled; reinstall format6 from Control Center 0.3.82",
                "clock_restore": "Dedicated LE full-panel base after black panel",
                "bear_base_restore": "Always transmit terminal authored crop before returning LCD ownership",
                "scheduling": "Existing LCD jobs and RGB callback; no new main-loop work",
                "hardware_verified": False,
            },
            "all_theme_frames": {
                "format": 7, "capability": "0x00800000",
                "raw_tracks": [0, 1, 2, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14],
                "sampling_ms": 33, "legacy_usb_tracks": [3, 4],
                "footer": "Separate clean/default/NUM RGB565LE strips after the physical payload boundary",
                "num": "All three themes; immediate op28 dispatch; whole footer then active NumLock square",
                "clock": "92 prepared patches; glyph/colon/weekday/date parts use the same asynchronous frame driver",
                "clock_metadata": "Two bytes: non-overlapping day/month mask split, then reserved zero",
                "clock_transfer_sram": ["0x20000D40", "0x20000D80"],
                "no_new_main_loop_handler": True,
                "no_periodic_nor_write": True,
                "hardware_verified": False,
            },
            "expanded_theme_storage": {
                "segments": [["0x300000", "0x900000"], ["0xFCA000", "0xFEA000"]],
                "total_bytes": 0x620000,
                "payload_bytes": 0x61EFE0,
                "ownership_sector": "0x300000",
                "status": "Live split storage for one theme. Previously unowned nonblank sectors require a scoped confirmation.",
            },
            "slots": 1, "invalidation_tokens": 4088,
            "commit": "Verified chunks and CRC; durable invalidation precedes erase; commit written last",
            "transfer": "Theme pages issue with checked WREN and compare in one visit after WIP clears",
            "factory_reset": "Fn+Delete invalidates the theme and restores the system notice",
        },
        "full_clean": {
            "operation": 32, "capability": "0x20000000", "receipt_schema": 2,
            "external_nor_jedec": "68 40 18",
            "external_nor": ["0x000000", "0x1000000"], "sectors_verified": 4096,
            "internal_user_flash": ["0x00000", "0x40000"], "rom_erase_pages": 256,
            "boot": "The captured ROM checks the USER marker at 0x3FFFC before jumping to USER on power-on",
            "sequence": "Verify blank external NOR, overwrite the LCD window, scrub volatile data on stock ROM handoff, erase all USER pages via ROM",
            "lcd_visible_window_pixels": [240, 135],
            "lcd_verification": "Completed stock SPI writes; panel readback unavailable",
            "main_sram": ["0x20000000", "0x20008000"], "usb_sram_bytes": 512,
            "normal_boot_unchanged": True,
            "cold_boot_hardware_verified": False,
        },
        "persistence": {
            "backend": "SPI1 NOR; Fn and RGB legacy internal records are read only",
            "max_spi_operations_per_storage_step": 3,
            "two_operation_step": "WREN and WEL status only; three wire bytes",
            "three_operation_step": "Theme data readiness, WREN and WEL status; five wire bytes",
            "program_payload_bytes_per_operation_max": 32,
            "erase_sector_bytes": 4096,
            "settings": ["0xFED000", "0xFF5000"],
            "rgb_profile_sectors": ["0xFED000", "0xFF3000"],
            "fn_and_rgb_policy_journal": ["0xFF3000", "0xFF5000"],
            "display_resource_sectors": ["0xFEA000", "0xFEC000"],
            "partition_ownership_sector": ["0xFEC000", "0xFED000"],
            "max_frames_second_legacy_asset_slot": 68,
            "erase_skipped_for_verified_empty_sector": True,
            "provision_blank_spi_after_startup": True,
            "lcd_mask_internal_bytes": 0,
            "lcd_mask_external_bytes": font_record["mask_bytes"],
            "lcd_resources": "Bound to code SHA in schema3 .md; explicit bounded op39 A/B upload; header commit last",
            "notice_external_copy_used_for_rendering": True,
            "fn_rgb_levels": "Apply selected profile masters on the existing post-HID callback; persist three packed sets in the 12-byte policy through the existing NOR worker",
            "fn_rgb_snapshot_reapplied_after_commit": False,
            "input_latency_50us_hardware_verified": False,
        },
        "jitter": {
            "completed_reaction_ages_not_rewritten": True,
            "derived_lifecycle_sha256": sha256((build / "lifecycle.c").read_bytes()),
            "speed_changes_do_not_force_extra_frames": True,
            "both_sources_share_successful_publication_cache": True,
            "static_medved_return_independent_of_nor_completion": True,
            "source_generation_checked_inside_pwm_publication": True,
            "unmodified_windows_frame_skipped": True,
            "source_persistence_uses_existing_foreground_worker": True,
            "matrix_row_gpio_reads_per_sample": 3,
            "matrix_snapshot_copy_bytes": 17,
            "rgb_publication_word_bursts": 33,
            "rgb_pwm_positions_visited": 85,
            "gpio_write_only_reads_removed": len(shared_gpio_sites) + len(retained_gpio_sites),
            "retained_gpio_mask_sites": [hex(site) for site, _, _, _ in retained_gpio_sites],
            "crc32": "same polynomial and wire format, two nibble-table steps per byte",
            "lcd_runtime_restore_rows_per_job": 4,
            "deferred_stock_lcd_flash_write_removed": True,
            "unused_stock_systick_jobs_removed": 2,
            "obsolete_lcd_enqueue_calls_removed": 11,
            "obsolete_lcd_dma_and_rgb_effect_timers_removed": 2,
        },
        "sram": {
            "base": "0x20000000", "end_exclusive": "0x20008000", "bytes": 32768,
            "stock_runtime_end_exclusive": "0x20002E28",
            "former_ep3_user_reserve": {
                "start": "0x20000284", "end_exclusive": "0x20001284", "bytes": 4096,
                "initialization": "Stock reset zero-fill",
                "owner": "Theme store, LCD renderer, full-clean state and fast theme window use bounded subranges",
                "scope": "USER only. Old EP3 upload path remains detached.",
                "adjacent_former_ep4_reply": ["0x20001284", "0x200012C4"],
                "next_live_object": "EP0 SETUP at 0x200012C4",
            },
            "windows_lamp_banks": ["0x20002E28", "0x200030F0"],
            "fn_held_routes": ["0x20007E00", "0x20007E58"],
            "matrix_snapshot": [f"{snapshot_address:#010x}", f"{snapshot_address + 17:#010x}"],
            "windows_policy": ["0x20007E80", "0x20007EF0"],
            "windows_usb": ["0x20007F10", "0x20007F80"],
            "direct_rgb_levels": ["0x20007F80", "0x20007FC0"],
            "direct_rgb_levels_used_bytes": 44,
            "profile_event_packet": "FnWire.completion shared by the foreground EP6 sender",
            "theme_animation_state": ["0x20007C40", "0x20007C80"],
            "display_resource_state": ["0x20007C80", "0x20007D00"],
            "fn_storage_state": ["0x200032C0", "0x200032D8"],
            "removed_calls_to_stock_noops": detached_calls,
            "rgb_device": ["0x200032F0", "0x200075F0"],
            "rgb_staging": ["0x20006D38", "0x20007538"],
            "kd_num_host_observation": ["0x200075F6", "0x200075F8"],
            "kd_device_ram": ["0x20007600", "0x20007700"],
            "fn_migration": ["0x20007700", "0x200077B8"],
            "rgb_storage_state": ["0x200077B8", "0x20007800"],
            "num_approved_device_ram": ["0x20000060", "0x200000A0"],
            "num_presence": "MVE2 operation 28, same-hub Windows events; not direct NUM64 exchange",
        },
        "deleted_lcd_ranges": removed,
        "deleted_obsolete_rgb_ranges": obsolete,
        "deleted_stock_keyed_glyphs": keyed,
        "deleted_stock_ascii_text": ascii_text,
        "deleted_stock_leftovers": leftovers,
        "deleted_legacy_ep3_upload": ep3,
        "deleted_retired_stock_io": retired_io,
        "deleted_dormant_gpio_serial": gpio_serial,
        "deleted_inactive_helpers": inactive_helpers,
        "deleted_detached_stock": detached_stock,
        "deleted_stock_uart": uart,
        "detached_lcd_producers": len(detached),
        "detached_lcd_frame_writers": len(frame_writers),
        "file": filename,
        "sha256": sha256(container),
        "bytes": len(container),
        "format": {"magic": "MDVKD001", "schema": 3, "layout": STOCK_LAYOUT,
                   "board": f"{BOARD_ID:#010x}", "code_bytes": CODE_BYTES, "graphics_bytes": len(resources)},
        "user": {"vid_pid": "0C45:8009", "interface": "MI_03", "bcd_device": f"{bcd_device:04X}",
                 "stack": "0x20002E28", "reset": "0x00007F89"},
        "rom_reconstruction": {"bytes": IMAGE_BYTES, "sha256": sha256(image),
                               "sum16_before_marker": f"{sum16(code + erased_tail):04X}",
                               "sum16_after_marker": f"{sum16(image):04X}"},
        "changed_bytes": sum(a != b for a, b in zip(stock, image)),
        "changes": [{"start": f"{start:#07x}", "end_exclusive": f"{end:#07x}", "purpose": purpose}
                    for start, end, purpose in sorted(changes)],
        "device_access": False,
        "tests_run": False,
    }
    manifest["common_speed_optimization"] = {'scope': 'All current and future theme packages use the same backend', 'owned_theme_erase_sizes': [4096, 65536], 'owned_preerase_blank_scan': False, 'erased_readback_bytes': 4096, 'fast_window_decode_output_max': 768, 'fast_window_history_reads_max': 6, 'fast_window_check_and_issue_same_visit': True, 'skip_program_of_verified_erased_FF_pages': True, 'old_owned_expansion_tail_erased': True, 'torn_theme_head_full_clear': True, 'full_clean_strategy': 'Scan all256blocks; erase dirty64KiB blocks or C7 when224or more dirty; fully verify erased data and all skipped blank blocks', 'full_clean_state_sram': ['0x20000500', '0x20000540'], 'full_clean_boot_scrub_offset': 13, 'program_tests_run': False, 'device_access': False, 'physical_speed_verified': False, 'datasheet_references': ['https://www.byte-semi.com/wp-content/uploads/BY25Q128AS.pdf', 'https://www.byte-semi.com/download/SPI_NOR_Flash/BY25Q128ES.pdf'], 'chip_variant_unconfirmed': True}
    manifest["lossless_dictionary_frames"] = {'format': 8, 'capability': '0x00020000 (with format7 whole-event capability)', 'compression': 'Lossless512-byteRGB565LEblockdictionary', 'fonts': 'Selectedclock/date/weekdayrasters only;nofontfiles', 'pool_footer_bytes': 16, 'pool_state_sram': ['0x20000D80', '0x20000D90'], 'frame_references_sram': ['0x20000E00', '0x20000F00'], 'maximum_references_bytes': 254, 'one_lcd_window_per_frame': True, 'cpu_pixel_decompression': False, 'runtime_nor_writes': False, 'new_main_loop_handler': False, 'frame_state_bytes': 44, 'lcd_irq_chain_bounded': True, 'physical_fps_cpu_jitter_verified': False, 'external_theme_capacity_bytes': 6418400, 'external_theme_partition_expanded': False, 'all_old_formats_1_to_7_retained': True}
    manifest["compact_clock_cache"] = {'status': 'PRODUCTION_BUILT_ASSET_DATA_AND_STATIC_REVIEW_HARDWARE_UNQUALIFIED', 'firmware': {'version': 'beta_0.0.65', 'sha256': '462a4e4c270e60ed76987c870e80a9d0a869d3307a1847df5c0c8a6d2e2456ab'}, 'application': {'version': '0.3.87', 'sha256': '0928dd83df71e212b4066709c5fe7472f19be398b2444b36387132e71414422b'}, 'theme_format': 9, 'selected_font_roles': ['clock', 'date', 'weekday'], 'font_catalog_in_KD': False, 'clock_cache_patches': 81, 'omitted_unreachable_digit_patterns': 11, 'pool_block_bytes': 512, 'capacity': 6418400, 'partition_expanded': False, 'RTC_driver_changed': False, 'pixel_cpu_decompression_added': False, 'new_main_loop_handler': False, 'animation_pixels_and_times_changed': False, 'animation_DMA_segments_increased': False, 'query_negotiation': {'operation': 40, 'body': [1, 0, 3, 0], 'reply_bytes': 24, 'max_format': 9, 'codec': 1, 'old_format1_status_fallback': True}, 'preflight_format_theme_connection_checked_before_mutation': True, 'asset_sizes': {'bear': 1713136, 'base': 1153520, 'clock': 2910704, 'clock-vorcas': 3768304}, 'target_similar_size_to_other_themes_reached': False, 'remaining_main_cost': 'ClockOSD25framespertrackand93to100pixelheight;Avatar14frames15to30pixelheight', 'program_test_suites_run': False, 'application_run': False, 'device_access': False, 'flashed': False, 'archives_created': False, 'physical_fps_jitter_input_latency_or_upload_seconds_verified': False}
    # The compact_clock_cache block above records the earlier65/87 asset audit.
    manifest["compact_clock_cache"]["historical_reference_only"] = True
    manifest["lossless_dictionary_frames"].update({
        "format": 10,
        "compression": "Lossless512-byteRGB565LEblockdictionary",
        "all_old_formats_1_to_9_retained": True,
    })
    manifest["candidate_68"] = {
        "application": "0.3.90",
        "status": "PRODUCTION_ARM_BUILT_STATIC_AND_ASSET_REVIEW_HARDWARE_UNQUALIFIED",
        "theme_format": 11, "codec": 2,
        "prepared_pixels": "RGB565BE in stock DIR0/TX8 DMA path; scalar metadata staysLE",
        "theme_content_in_firmware": False,
        "reapply_theme_required_for_new_wire_format": True,
        "new_main_loop_handler": False, "new_SRAM_buffer": False,
        "fn_command10": "Play/Pause; stockB3 maps to ConsumerCD; physicalPause13 unchanged",
        "interactive_modes": ["tap", "cross", "ripple"],
        "interactive_single_mode_per_device_profile": True,
        "normal_layer_mixing_unchanged": True,
        "reactive_capability": "0x20",
        "reactive_geometry_ROM_bytes": 3570,
        "reactive_pulse_ROM_bytes": 181,
        "program_test_suites_run": False, "device_access": False,
        "physical_artifacts_latency_FPS_jitter_qualified": False,
    }
    manifest["candidate_68"]["historical_reference_only"] = True
    manifest["candidate_68"]["status"] = "SUPERSEDED_AFTER_USER_REPORTED_LCD_PERSISTENCE_AND_ANIMATION_FAILURE"
    manifest["candidate_69"] = {
        "application": "0.3.92",
        "theme_format": 11,
        "DMA_contract": "Real stockKD DIR0: DMACNT=Nbytes, DMAHTCNT=Nbytes/2; wireBE/TX8",
        "completion": "Oneboundeddrain persegment; releaseNOR/LCDleasebeforeREADY; ownlease/generationguards",
        "previous_N_minus_1_inference": "Withdrawn;oppositeDIRSDKsamplewasnotKDcontract",
        "new_main_loop_handler": False, "new_SRAM_buffer": False,
        "program_test_suites_run": False, "device_access": False,
        "physical_artifacts_latency_FPS_jitter_qualified": False,
        "sealed_commit": {"bytes": 32, "verified_prefix_bytes": 28, "last_seal_bytes": 4,
                          "old_commit_full_CRC_fallback": True, "cold_NOR_writes": False,
                          "normal_fast_metadata_bytes": 284, "movie_max_metadata_bytes": 18480},
        "movie": {"state_bytes": 16, "all_frames_retained": True,
                  "timeline": "Cumulative authored delays; first/restore/longpause rebase",
                  "wake": "Existing2ms foreground periodic slot4DC, single queued deadline",
                  "restored_entry_branches": ["0x4BA->0x4DC", "0x4D4->0x4DC"],
                  "historical_cleanup_audits_before_explicit_hook_restoration": True,
                  "retired_padding_exception": ["0x4DC", "0x4E0"]},
        "RGB_speed": {"previous_factor": "speed/4", "factor": "speed/8",
                      "profiles": 3, "fraction_state_grew": False,
                      "Windows_raw_uptime_LCD_GIF_unchanged": True},
    }
    manifest["candidate_69"]["historical_reference_only"] = True
    manifest["candidate_69"]["status"] = "SUPERSEDED_AFTER_USER_REPORTED_FAILURES"
    manifest["candidate_70"] = {
        "application": "0.3.93",
        "status": "PRODUCTION_BUILD_STATIC_ONLY_HARDWARE_UNQUALIFIED",
        "theme_format": 10, "codec": 1,
        "pixel_path": "Paired RGB565LE/TX16/N-1 restore; LCD and NOR driver bytes from66",
        "prepared_animation_exporter": "CC89 format10 with all five themes retained",
        "installed_format11": "Rejected without BE-to-LE reinterpretation; reapply format10 once",
        "cold_memory_probe": "Early reads defer without stealing unfinished probe lease",
        "GPIO": {"additional_mask_sites": len(retained_gpio_sites),
                 "existing_mask_sites": len(shared_gpio_sites),
                 "write_only_register_readbacks_removed": True,
                 "runtime_instructions_added": 0},
        "CPU_LCD_ready": "Unavailable while a DMA frame still owns LCD, including drain",
        "new_main_loop_handler": False, "new_SRAM_buffer": False,
        "movie_timeline_and_wake_preserved": True,
        "RGB_half_speed_preserved": True,
        "theme_content_in_firmware": False,
        "program_test_suites_run": False, "application_run": False, "device_access": False,
        "physical_artifacts_latency_FPS_jitter_or_power_restore_verified": False,
    }
    manifest["candidate_70"]["historical_reference_only"] = True
    manifest["candidate_70"]["status"] = "USER_REPORTED_ARTIFACTS_REMAIN"
    manifest["candidate_71"] = {
        "scope": "Rewrite the output of every theme and animation on reference66 hardware parameters",
        "theme_format": 10, "codec": 1,
        "LCD_writer": "One owner for CPU BE spans and prepared LE565 whole-window DMA frames",
        "frame_completion": "Source overflow checked; exact submitted/completed/in-flight byte accounting; release before READY",
        "CPU_receipts": "Wait for actual RX receipt, not BUSY alone; exact logical span bytes; driver-owned continuation cursor",
        "cancel": "Generation invalidates source prefetch, CPU bytes and DMA continuation",
        "external_memory_recovery": "Existing recovery owner retains WIP/WEL lease before LCD claim",
        "players": "Explicit validate/submit/wait-full-frame/advance/restore, preserved mailbox and native wake APIs",
        "reference66_hardware": "RGB565LE, TX16 MSB-first, count=N-1, source0x03 + three address bytes",
        "new_main_loop_handler": False, "new_SRAM_buffer": False,
        "all_five_themes_and_functions_preserved_in_source": True,
        "application_rebuilt": False, "program_test_suites_run": False, "device_access": False,
        "physical_artifacts_FPS_jitter_or_input_latency_verified": False,
    }
    manifest["candidate_71"]["historical_reference_only"] = True
    manifest["candidate_71"]["user_hardware_confirmation"] = "2026-11-09: no artifacts"
    manifest["candidate_72"] = {
        "application": "0.3.94",
        "scope": "Visual brightness and wheel volume/mute indication in Animation only",
        "unchanged71_LCD_writer": True,
        "movie_media": {"header_legacy": 1, "header_optional": 3, "prepared_cards": 10,
                        "hold_ms": 1800, "resume_same_GIF_frame": True,
                        "prepared_pixels_in_external_theme": True,
                        "per_pixel_CPU_composition": False},
        "capability": "Read-only op40 info4; info3 unchanged; no firmware-version coupling",
        "wheel_or_Fn_bindings_changed": False,
        "new_main_loop_handler_or_timer": False, "new_SRAM_buffer": False,
        "program_test_suites_run": False, "device_access": False,
        "physical_display_and_input_latency_verified": False,
    }
    manifest["physical_rgb_switch"] = {
        "reference": "Approved1.4.11 and stock debounced0x2000017F blank gate",
        "native_input_ranges_unchanged": [[hex(first), hex(last)] for first, last in HARDWARE_SWITCH_INPUT_RANGES],
        "common_MEDVED_Windows_PWM_gate": "17F!=0 forces effective output brightness0 only",
        "redraw_cache": "Private bit5 in existing RGB_RENDERED_INDICATORS byte; public indicator flags unchanged",
        "F7_gate_added": False, "settings_or_owner_mutated": False,
        "new_main_handler_or_timer": False, "new_SRAM": False,
        "source_scope": ["build.py", "source/rgb_control.c", "source/rgb_engine.c"],
        "version_and_resources": "Generated from the current version directory; physical-switch sources unchanged from74",
        "hardware_qualification": "Not performed"
    }
    manifest["numlock_region_repair"] = {
        "parent": "beta_0.0.74", "parent_sha256": NUMLOCK_PARENT_SHA256,
        "source_scope": ["build.py", "source/version_screen.c"],
        "lock_only_maximum": "16x16; existing validated indicator rectangle",
        "layout_change": "Retained240x35 strip only for presence/layout changes",
        "latest_state": "Frozen square pixels; atomic metadata receipt; pending bits coalesce events",
        "clock_overlap": "Reapply square only after overlapping cached clock DMA DONE",
        "existing_SRAM_layout": "Unchanged; one unused bit in existing num_row",
        "LCD_writer_and_players": "Unchanged from74; CPU/DMA ownership contract71 retained",
        "new_main_handler_or_timer": False, "new_SRAM": False,
        "program_tests_run": False, "device_access": False,
        "physical_result": "Not checked",
    }
    manifest["numlock_region_repair"]["inherited_from"] = "beta_0.0.75"
    manifest["num_presence_text_repair"] = {
        "parent": "beta_0.0.75",
        "source_scope": ["source/version_screen.c"],
        "presence": "Compose strip rows intersecting live calendar/eyes first; unchanged frame writer transfers remaining rows by DMA",
        "clock_geometry": "Clock date rows87..110 are preserved; composed11rows100..110 and prepared24rows111..134",
        "labels": "Compose from selected default/NUM strip, retaining labels even when their chosen font extends above lamp squares",
        "receipt": "Metadata-only atomic cursor advance and presence receipt; coalesced events use existing queue/cursor",
        "cached_patches": "Invalidate every overlapped ordinary indicator square as well as NUM after a cached clock patch completes",
        "after_prepared_event": "All theme styles restore selected NUM labels after opaque scene/crop/footer tails, not only filled squares",
        "blank_calendar_then_CLOCK_ALL": False,
        "new_main_loop_handler_or_timer": False,
        "new_SRAM": False,
        "program_tests_run": False, "device_access": False,
        "temporal_text_corruption_root_cause_fully_proven": False,
        "physical_result": "Not checked",
    }
    manifest["normal_key_remapping"] = {
        "parent": "beta_0.0.76", "object_type": 3, "selector": "0x103",
        "object_bytes": 96, "dense_slots": 88, "physical_ui_slots": 85,
        "fixed_slots": [6, 10, 65, 69], "print_slot": 77,
        "preserved": ["physical Fn", "raw Fn+Esc/F1/Del/Win", "stock BOOT", "matrix/RGB GPIO", "LCD writer"],
        "targets": ["0x04..0x65", "0xE0..0xE7"], "input": "Existing accepted-key hook only; duplicate release suppression",
        "persistence": "Existing external NOR FF3000/FF4000 journal; third record kind and96-byte payload",
        "sram": {"journal": ["0x20000980", "0x20000A00"], "keymap": ["0x20000F00", "0x20000F80"]},
        "shared_KD_256_byte_ABI_changed": False, "new_main_loop_handler_or_timer": False,
        "program_tests_run": False, "device_access": False, "physical_result": "Not checked",
    }
    manifest["animation_profile_tracks"] = {
        "parent": "beta_0.0.75", "parent_sha256": MOVIE_PROFILES_PARENT_SHA256,
        "source_scope": sorted({"build.py", "source/version_screen.c", "source/animation_playback.c",
                                 "source/animation_playback.h", "source/lcd_theme.c", "source/lcd_theme.h"}),
        "wire": "Movie header7=7; header28=3x12B entries; canonical8Brecords/254Brefs; RGB565LE10",
        "profiles": "Events0..2; each2000ms/count1..62/repeat255; pixels prepared by PC",
        "compatibility": "Legacy movie1/3, GIF1..69frames/authored delays and10media retained",
        "memory": "Movie28B keeps exact offsets using8Bunion; Profile64 never runs while movie selected",
        "writer": "Existing75 frame/CPU owner unchanged; close exact frame before next request/restore",
        "capability": "Read-only op40 info5/24B/profilemask2; info3/4 unchanged",
        "new_main_handler_or_timer": False, "new_SRAM": False,
        "program_tests_run": False, "device_access": False, "physical_result": "Not checked",
    }
    manifest["num_presence_text_repair"]["after_prepared_event"] = (
        "Formats7+ restore the matching prepared footer inside the player before FINISHED; legacy CPU repair retained")
    manifest["display_repair_0.0.78"] = {
        "parent": "beta_0.0.77",
        "parent_sha256": "4eb5ae93b16ea448a9e8616506da6ab30d0213f0fe9296dcbf16d10c72b91537",
        "animation_rejection_cause": "accept_profile requested36bytes through beta_theme_read whose maximum is32, deterministically returning RANGE",
        "animation_fix": "Read immutable36-byte directory in32+4 bounded reads before mailbox validation/publication",
        "photo_geometry": "Four-label backing crossed by five-layout lamp rectangles; live presence and renderer geometry were separate footer selectors",
        "footer_fix": "One cached renderer layout selects both lamp coordinates and prepared footer; Clock body100 rows then footer35 rows before FINISHED",
        "avatar_final": "Footer-intersecting final crops and OSD restore selected footer before final ownership release",
        "queued_OSD_handoff": "Retain VISIBLE/CLEARED ownership until the queued request is accepted or stop restores its footer; no intermediate label flash",
        "ordinary_indicator_receipt": "Frozen pixel flags plus atomic snapshot receipt; changes during NOR/LCD work remain pending",
        "Clock_restore_pixel_bytes": 64800,
        "legacy_format6_preserved": True,
        "LCD_writer_GPIO_SPI_DMA_changed": False,
        "input_BOOT_keymap_RGB_changed": False,
        "new_SRAM_main_handler_or_timer": False,
        "program_tests_run": False, "device_commands_sent": False,
        "physical_result": "Not checked",
    }
    manifest["handler_audit_0.0.79"] = {
        "parent": "beta_0.0.78",
        "parent_sha256": "3154da3bc9e271c459609a8deba69f5a09031747ac69146b254eae8fcd6b71d5",
        "coverage": "All supported theme/movie events, legacy RLE/eyes/clock/Fn/NUM overlays, LCD/NOR bounds and ownership",
        "read_coverage": {"public_calls": 55, "internal_wrapper_calls": 19, "C_files": 12},
        "additional_read_limit_or_destination_defects": 0,
        "eye_fix": "Acknowledge the live Caps/eye target under the existing short metadata lock so USB callbacks cannot lose the next animation step",
        "timer_fix": "Atomically recheck pending work/overlays and publish existing countdown/counter state; do not overwrite a USB wake with a later sleep",
        "legacy_timer_arm_covered": True,
        "movement_curves_and_deadlines_changed": False,
        "pixel_NOR_transfer_inside_new_locks": False,
        "new_common_loop_handler_timer_or_SRAM": False,
        "BOOT_input_remap_RGB_frame_writer_changed": False,
        "program_tests_run": False, "device_commands_sent": False,
        "physical_result": "Not checked",
    }
    manifest["system_settings_0.0.80"] = {
        "parent": "beta_0.0.79",
        "parent_sha256": "522dc3b985e3ee1bb43fa145dc4d3198c259a6456a077a33e22ab9553349bb1a",
        "wire": "Existing op41, tx0: empty read and E2v1 unchanged; body4=[1,field0read1OS2Win,OS0/1,Win0/1], unused fields zero; reply8=[status,2,flags,effectiveOS,revisionLE32]",
        "OS": "Idempotent canonical Windows4C/4D0 or macOS4C/4D1; actual native Alt/GUI condition; idle/modifier guard before change; native WinLock clear and Mac49 clear; physical debounce untouched",
        "WinLock": "Idempotent effective per-native-input-layout bit; existing Fn6 toggle and heldGUI release reused",
        "snapshot": "Existing indicator observer outside short lock; flags and revision from one locked cache; unchanged flags return without work",
        "software": "Explicit UI action only; one readback after set; no stale PC preferences replayed",
        "native_GPIO_BOOT_input_LCD_RGB_unchanged": True,
        "new_NVM_SRAM_timer_or_common_loop_handler": False,
        "program_tests_run": False,
        "device_access": False,
        "physical_result": "Not checked"
    }
    manifest["macros_0.0.81"] = {
        "parent": "beta_0.0.80", "slots": 20, "recording_limit_ms": 10000,
        "storage": "KD external NOR only; two header-last banks900000..940000..980000",
        "bank_bytes": 262144, "maximum_payload_bytes": 262080,
        "wire": "MVE2 op43 mini MM20v1; remote NUM trigger through running Control Center",
        "native_event_format_retained": True,
        "old_player_call_replaced": "0x4144 BL27AA; no additional common-loop call or timer",
        "USB": "Compose virtual holds into copies at five native send sites; acknowledge exact report kind and generation",
        "physical_state_never_cleared_by_macro": True,
        "fixed_Fn_preserved": ["Esc", "F1", "Del", "Win"],
        "common_source_sha256": {p.name: sha256(p.read_bytes()) for p in (ROOT.parents[1]/"Общие компоненты/macro20").glob("*.[ch]")},
        "program_tests_run": False, "device_access": False, "archives_created": False,
        "physical_result": "UNQUALIFIED; user device check remains"
    }
    manifest["final_audit_0.0.82"] = {
        "parent": "beta_0.0.81", "parent_sha256": AUDIT_PARENT_SHA256,
        "source_scope": sorted(AUDIT_SOURCE_SCOPE),
        "unchanged_allocated_objects": unchanged_audit_objects,
        "changes": ["Fn/ordinary keyboard hold ownership at existing events",
                    "Atomic actual indicator snapshot/cache and metadata callbacks",
                    "Bounded32-byte foreground startup asset recovery using the existing worker",
                    "Destination zero-initialization without large aggregate temporaries",
                    "Removed unreferenced beta_profile_rect declaration/body"],
        "new_main_loop_call_timer_or_SRAM_allocation": False,
        "program_tests_run": False, "device_access": False,
        "physical_result": "Not checked",
    }
    manifest["calculator"] = {
        "parent": "beta_0.0.83", "parent_sha256": CALCULATOR_83_SHA256,
        "operation": 44, "hold_ms": 3000, "lease_ms": 1000,
        "sram": ["0x20007FC0", "0x20008000"],
        "arithmetic": "Signed fixed point, ten whole and three fractional digits; MC/MR/M+/M- in RAM",
        "display": "Transparent activation mask; full screen on entry, then repaint changed glyph cells only",
        "extension_probe_action": 6, "physical_fn_decimal_exits": True,
        "external_flash_writes": False, "new_timer_or_main_loop_job": False,
        "boot_and_native": boot_and_native,
        "object_section_comparison": stable_object_sections,
        "program_tests_run": False, "device_access": False,
        "physical_result": "Not run on a device",
    }
    manifest["game"] = {
        "source_scope": game_sources,
        "parent_sha256": GAME_RECOVERY_SHA256,
        "rgb_growth_flash": {"start": f"{max(0x35600, EXTENSION_START + len(payload)):#x}",
                             "end_exclusive": "0x37C00",
                             "bytes": EXTENSION_END - max(0x35600, EXTENSION_START + len(payload))},
        "game_nor": {"start": "0x980000", "end_exclusive": "0x981000", "operation": 45,
                     "save_end_exclusive": "0x982000", "save_slot_count": 1,
                     "assets_end_exclusive": "0x992000", "asset_capacity_bytes": 0xFFFF - 32 - 2048},
        "game_host_flash": {"start": f"{GAME_HOST_START:#x}",
                            "end_exclusive": f"{GAME_HOST_START + len(game_host):#x}",
                            "region_end_exclusive": f"{GAME_HINT_ADDRESS:#x}",
                            "bytes": len(game_host), "sha256": sha256(game_host),
                            "retired_stock_candidate": "C04",
                            "erased_baselines": list(GAME_BASELINES)},
        "hint_flash": {"start": f"{GAME_HINT_ADDRESS:#x}", "bytes": len(game_hint),
                       "sha256": sha256(game_hint)},
        "linked_internal_flash_end": f"{EXTENSION_START + len(payload):#x}",
        "session_fix": "Do not publish ACTIVE after cancellation. Reset game HID and frame flags on exit or native USB reset.",
        "theme_recovery": "Use the existing theme buffer and one 16-bit LCD row per native restore job.",
        "new_sram_or_main_loop_work": False,
        "banked_format": {"versions": [3, 4, 5], "code_and_local_work_bytes": 1752,
                          "host_metadata_bytes": 8, "shared_work_bytes": 224, "save_bytes": 64,
                          "old_row_buffer_bytes": 480, "lcd_viewport": [240, 135],
                          "legacy_lcd_viewport": [144, 135],
                          "full_width_rows_per_job": 2, "frame_target_hz": 30,
                          "input_press_latch": True, "nor_asset_fifo_burst": True},
        "hardware_verified": False,
    }
    manifest["game_transfer_0.0.94"] = {
        "parent": "beta_0.0.90", "parent_sha256": GAME_TRANSFER_PARENT_SHA256,
        "largest_output_span_bytes": 288, "existing_game_workspace_bytes": 480,
        "existing_game_row_tail_bytes": 192, "lcd_fifo_words_per_batch": 8,
        "game_package_formats_preserved": [1, 3, 4],
        "lcd_spans_per_frame": 270,
        "lcd_rx_overflow_is_error": True,
        "nor_game_rx_fifo_bytes": 8, "bank_nor_leases_before_and_after": [3, 1],
        "draw_nor_leases_per_full_frame": 68,
        "simulation_banks_per_job": 1, "render_faults_before_exit": 3,
        "native_keyboard_slot_count_reset": "0x20000046",
        "native_alt_state_reset": "0x2000004F", "fixed_fn_and_eye_latches_cleared": True,
        "bank_crc_verified_on_every_load": True, "normal_lcd_input_and_theme_path_changed": False,
        "sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_tile_0.0.95"] = {
        "parent": "beta_0.0.94", "parent_sha256": GAME_TILE_PARENT_SHA256,
        "format": 5, "probe": [1, 5], "probe_is_read_only": True, "draw_bank_max_bytes": 48,
        "texture_preload_limit_bytes": 1280, "preload_before_lcd_job": True,
        "bank_tail_bytes": 424, "frame_data_in_existing_row_scratch_bytes": 144,
        "flash": {"start": f"{GAME_TILE_START:#x}", "end_exclusive": f"{GAME_TILE_START + len(game_tile):#x}",
                  "bytes": len(game_tile), "sha256": sha256(game_tile),
                  "retired_stock_region": "ASCII glyph tables", "erased_baselines": [*GAME_BASELINES, "beta_0.0.94.md"]},
        "game_package_formats_preserved": [1, 3, 4],
        "rgb_reserve_bytes": EXTENSION_END - max(0x35600, EXTENSION_START + len(payload)),
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_spi_0.0.96"] = {
        "parent": "beta_0.0.95", "parent_sha256": GAME_SPI_PARENT_SHA256,
        "format_selected_before_lcd_cs": True, "fifo_reset_on_successful_continuation": False,
        "pixel_fifo_credits": 8, "max_rows_per_lcd_job": 2,
        "game_reads_reuse_verified_nor_status": True,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_frame_0.0.97"] = {
        "parent": "beta_0.0.96", "parent_sha256": GAME_FRAME_PARENT_SHA256,
        "full_frame_target_ms": 30, "nominal_lcd_wire_min_ms": 21.6,
        "simulation_hz": 30, "game_deadline": "USB SOF with existing soft-clock fallback",
        "crc32": "slicing-by-4, tables in internal Flash, same per-bank checksum",
        "sprite_and_background": "clip spans; decode each map cell once; optimized full tiles",
        "spi0_fifo_batch": 8, "spi1_game_fifo": "continuous READ header and payload",
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_pacing_0.0.98"] = {
        "parent": "beta_0.0.97", "parent_sha256": GAME_PACING_PARENT_SHA256,
        "formats": [4, 5], "preparation_lead_ms": 8, "simulation_hz": 30,
        "presentation_time_at_first_lcd_job": True, "lcd_rows_per_job": 2,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_output_0.0.99"] = {
        "parent": "beta_0.0.98", "parent_sha256": GAME_OUTPUT_PARENT_SHA256,
        "unchanged_solid_row_pairs": "verified format-5 bridge, cached in existing LCD DMA fields",
        "retry_same_game_bank_on_read_error": 2, "invalid_bank_index": "end game",
        "persistent_display_error": "drop frame and re-open LCD window",
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_rows_0.0.100"] = {
        "parent": "beta_0.0.99", "parent_sha256": GAME_ROW_PARENT_SHA256,
        "tile_bridge_checked_at_bank_preparation": True,
        "whole_row_pixels": 240, "maximum_draw_calls_per_frame": 135,
        "solid_pairs_classified_once": True,
        "simulation_interval_ms": [33, 33, 34],
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_scratch_0.0.101"] = {
        "parent": "beta_0.0.100", "parent_sha256": GAME_SCRATCH_PARENT_SHA256,
        "pixel_bytes": 480, "package_scratch_bytes": 192, "host_row_mask_bytes": 12,
        "retry_initial_read_error": 2, "uses_existing_display_buffer": True, "hardware_verified": False,
    }
    manifest["game_stream_0.0.103"] = {
        "parent": "beta_0.0.101", "parent_sha256": GAME_STREAM_PARENT_SHA256,
        "reserved_usb_revision": "0x0102 (factory KD)", "rx_words_per_refill": 4,
        "wait_with_interrupts_enabled": True, "game_restores_spi_threshold": True,
        "background_cells_cached_per_eight_row_band": 16, "reuse_solid_row_pixels": True,
        "pixel_bytes": 480, "package_scratch_bytes": 192, "host_display_scratch_bytes": 80,
        "uses_existing_display_buffer": True, "hardware_verified": False,
    }
    manifest["game_dense_0.0.104"] = {
        "parent": "beta_0.0.103", "parent_sha256": GAME_DENSE_PARENT_SHA256,
        "adjacent_identical_background_cell_reused": True,
        "sprite_rows_per_flash_read": 2, "cached_sprite_slots": 12,
        "spi1_asset_refill_bytes": 4, "spi1_asset_burst_min_bytes": 32,
        "spi1_stock_config_restored": True,
        "pixel_row_alignment_bytes": 4, "game_package_scratch_bytes": 192,
        "uses_existing_display_buffer": True, "hardware_verified": False,
    }
    manifest["game_exit_0.0.105"] = {
        "parent": "beta_0.0.104", "parent_sha256": GAME_EXIT_PARENT_SHA256,
        "spi0_idle_bits_after_cpu_pixels": 8, "restore_rows_use_fifo_refill": True,
        "retain_unsent_hid_releases": True, "aligned_background_pairs": True,
        "sprite_rotate_preserves_wide_patterns": True,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_pause_0.0.106"] = {
        "parent": "beta_0.0.105", "parent_sha256": GAME_PAUSE_PARENT_SHA256,
        "options_per_row": 2, "rows_of_options": 2, "pause_glyph_scale": 2,
        "gmd_asset_layout_changed": False, "fixed_sram_reservation_increased": False,
        "hardware_verified": False,
    }
    manifest["game_lcd_retry_0.0.107"] = {
        "parent": "beta_0.0.106", "parent_sha256": GAME_LCD_RETRY_PARENT_SHA256,
        "wait_for_final_rx_receipts": True, "single_receipt_fallback": True,
        "prepared_frame_rewinds": 2, "coalesce_unchanged_row_skips": True,
        "fn_queue_always_consumes_commands": True, "indicator_event_revision_checked": True,
        "theme_panel_property_reused": True, "reuse_verified_nor_status_at_game_launch_and_load": True,
        "background_cells_cached_for_16_rows": True, "duplicate_movie_hold_tick_removed": True, "theme_replay_compare_only_on_previous_theme_command": True,
        "hardware_verified": False,
    }
    manifest["game_unchanged_rows_0.0.108"] = {
        "parent": "beta_0.0.107", "parent_sha256": GAME_UNCHANGED_ROWS_PARENT_SHA256,
        "exact_map_and_atlas_comparison": True, "compare_locally_changed_metatile_rows": True,
        "reuse_requires_previous_complete_frame": True, "sprite_index_per_row_pair": True,
        "background_snapshot_reuses_inactive_theme_decode_buffer": True,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_scrolling_0.0.109"] = {
        "parent": "beta_0.0.108", "parent_sha256": GAME_SCROLL_PARENT_SHA256,
        "sprite_cache_lines": 6, "sprite_cache_line_bytes": 32,
        "cache_reuses_existing_game_history": True, "packed_background_palette_reuses_lcd_dictionary": True,
        "skip_nor_claim_when_rows_have_no_asset_reads": True,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_prepared_background_0.0.110"] = {
        "parent": "beta_0.0.109", "parent_sha256": GAME_PREPARED_PARENT_SHA256,
        "package_format": 6, "background_tile_bytes": 64, "visible_cache_slots": 16,
        "game_package_limit_bytes": 2095136, "game_io_retry_visits": 7,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_pipe_0.0.111"] = {
        "parent": "beta_0.0.110", "parent_sha256": GAME_PIPE_PARENT_SHA256,
        "shared_nor_lease_for_bank_reads": True, "reclaim_idle_nor_task": True,
        "recover_unowned_spi1_fifo": True, "retry_same_bank_or_row_pair": True,
        "retry_count_exit_removed": True, "fixed_sram_reservation_increased": False,
        "hardware_verified": False,
    }
    manifest["game_lcd_batches_0.0.112"] = {
        "parent": "beta_0.0.111", "parent_sha256": GAME_BATCH_PARENT_SHA256,
        "preferred_game": "Super Mario Bros 0.5.11.gmd",
        "max_rows_per_game_lcd_transaction": 8, "fixed_sram_reservation_increased": False,
        "hardware_verified": False,
    }
    manifest["game_level_transition_0.0.113"] = {
        "parent": "beta_0.0.112", "parent_sha256": GAME_LEVEL_PARENT_SHA256,
        "preferred_game": "Super Mario Bros 0.5.12.gmd",
        "format5_game_io_retries_resume_same_bank": True,
        "lcd_failed_batch_retry_rows": 2, "fixed_sram_reservation_increased": False,
        "hardware_verified": False,
    }
    manifest["game_dirty_blocks_0.0.114"] = {
        "parent": "beta_0.0.113", "parent_sha256": GAME_BLOCK_PARENT_SHA256,
        "preferred_game": "Super Mario Bros 0.5.12.gmd",
        "dirty_grid_pixels": [16, 8], "reuses_existing_game_buffers": True,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_engine_0.0.115"] = {
        "parent": "kd_stable 1.2", "parent_sha256": GAME_ENGINE_PARENT_SHA256,
        "lcd_version": version, "usb_bcd_device": f"{bcd_device:04X}",
        "package_format": 6, "resident_chr_marker": 0x4D,
        "step_banks_per_job_limit": 2, "wide_step_bank_chain_limit": 20,
        "validated_native_bridge_executes_directly": True,
        "bank_crc_checks_retained": True, "legacy_prepared_format6_retained": True,
        "external_game_assets": [0x982000, 0xB82000],
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_timing_0.0.116"] = {
        "parent": "beta_0.0.115", "parent_sha256": sha256(cadence_parent),
        "format6_simulation_period_ms": [33, 33, 34],
        "carry_unwritten_bands_at_lcd_job_boundary": True, "max_consecutive_skipped_draws": 1,
        "max_rows_per_format6_job": 12, "merge_identical_windows_across_tile_bands": True,
        "unowned_game_blank_scan_bytes_per_job": 512,
        "hardware_verified": False,
    }
    manifest["game_installation_0.0.117"] = {
        "parent": "beta_0.0.116", "parent_sha256": sha256(install_parent),
        "owned_game_sector_scan_removed": True, "game_sector_readback_bytes_per_step": 512,
        "game_payload_bounded_program_and_readback_coalesced": True,
        "read_only_preparation_progress_action": 6, "original_game_status_preserved": True,
        "hardware_verified": False,
    }
    manifest["game_frame_completion_0.0.118"] = {
        "parent": "beta_0.0.117", "parent_sha256": sha256(display_parent),
        "simulate_after_previous_lcd_jobs_complete": True,
        "format6_step_period_ms": [33, 33, 34],
        "reuse_stable_overrun_cadence": True,
        "max_rows_per_lcd_job": 12, "short_retry_rows": 2,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["game_dirty_runs_0.0.119"] = {
        "parent": "beta_0.0.118", "parent_sha256": sha256(blocks_parent),
        "dirty_grid_pixels": [16, 8], "max_windows_per_horizontal_band": 2,
        "minimum_clean_gap_pixels": 32, "reuse_classification_and_sprite_buffer": True,
        "visible_sprite_art_cache_priority": True,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["gam_game_dirty_runs_0.0.126"] = {
        "parent": "beta_0.0.119", "parent_sha256": sha256(render_parent),
        "split_on_longest_clean_run": True, "skip_empty_8_row_bands": True,
        "max_windows_per_horizontal_band": 2, "minimum_clean_gap_pixels": 32,
        "fixed_sram_reservation_increased": False, "hardware_verified": False,
    }
    manifest["gam_game_dispatch_0.0.127"] = {
        "parent": "beta_0.0.126", "parent_sha256": sha256(overlay_parent),
        "reference": "GMS beta_0.0.125", "screen_overlay_separated": True,
        "first_frame_native_lcd_queue": True, "hardware_verified": False,
    }
    manifest["gam_usb_identity_0.0.128"] = {
        "parent": "beta_0.0.127", "parent_sha256": GAM_PARENT_SHA256,
        "usb_product_string": GAM_USB_PRODUCT, "usb_iProduct": 2,
        "usb_product_address": f"{USB_PRODUCT_ADDRESS:#x}",
        "usb_product_descriptor_bytes": descriptor_length,
        "usb_vid_pid": "0C45:8009", "usb_bcd_device": "0128",
        "hardware_verified": False,
    }
    manifest["gam_stable_1.5.1"] = {
        "parent": parent_build.name, "parent_sha256": previous_sha,
        "description_ru": "Проведена полная оптимизация, улучшена работа клавиатуры.",
        "version_only_proof": version_proof,
        "lcd_version": display_version, "container_version": [major, minor, patch],
        "usb_bcd_device": f"{bcd_device:04X}", "hardware_verified": False,
        "changed_objects_from_parent": changed_usb_objects,
        "ordinary_held_group_reads_max": 11,
        "unused_windows_copy_removed": True,
        "indicator_samples_per_rgb_tick": 1,
        "op11_fn_command_mask": "0x01E3BFDF",
        "classify_row_pairs_per_frame": 68, "stage_rectangle_by_pixel_count": True,
        "hud_copy_when_unchanged": False, "lamp_fifo_words_per_30_byte_report": 8,
        "cross_target_table_bytes": 952, "cross_targets_per_origin_min_max": [13, 22],
        "native_rom_entry": boot_and_native["stock_rom_entry"], "boot_hooks": boot_and_native["boot_hooks"],
    }
    (release / filename).write_bytes(container)
    (release / filename).with_suffix(".txt").write_bytes(manifest["gam_stable_1.5.1"]["description_ru"].encode("utf-8"))
    (release / (filename + ".sha256")).write_text(f"{manifest['sha256']}  {filename}\n", encoding="ascii")
    (evidence / "BUILD.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"{filename}  {len(container)} bytes  SHA-256 {manifest['sha256']}")


if __name__ == "__main__":
    main()
