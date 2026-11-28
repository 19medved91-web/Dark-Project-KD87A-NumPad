"""Render the KD87A labels, prompts and calculator glyphs using an installed font."""
import argparse
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


def require(condition, message):
    if not condition:
        raise ValueError(message)


def mask_bytes(bitmap):
    width, height = bitmap.size
    pixels = bitmap.load()
    result = bytearray()
    for y in range(height):
        row = [sum((pixels[x + bit, y] >= 128) << bit for bit in range(8))
               for x in range(0, width, 8)]
        result.extend(row)
    return bytes(result)


def make_calculator_masks(output, font_path):
    width = 216
    gap = 3
    font = ImageFont.truetype(str(font_path), 19)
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
        font = ImageFont.truetype(str(font_path), size)
        stride = (cell + 7) // 8
        baseline = height - font.getmetrics()[1] - 2
        pixels = bytearray()
        for letter in glyphs:
            glyph_font = font
            left, _, right, _ = glyph_font.getbbox(letter, anchor="ls")
            glyph_size = size
            while right - left > cell:
                glyph_size -= 1
                glyph_font = ImageFont.truetype(str(font_path), glyph_size)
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
    with output.open("w", encoding="ascii", newline="\n") as file:
        file.write("\n".join(lines) + "\n")


def render_lines(labels, font, width=None, height=None, gap=0):
    boxes = [font.getbbox(label) for label in labels]
    widest = max(right - left for left, _, right, _ in boxes)
    ink_height = sum(bottom - top for _, top, _, bottom in boxes) + gap * (len(labels) - 1)
    width = width if width is not None else (widest + 7) // 8 * 8
    height = height if height is not None else ink_height
    require(widest <= width <= 240 and ink_height <= height <= 135, "Label exceeds the LCD area")
    image = Image.new("L", (width, height))
    draw = ImageDraw.Draw(image)
    y = (height - ink_height) // 2
    for label, (left, top, right, bottom) in zip(labels, boxes):
        draw.text(((width - right + left) // 2 - left, y - top), label, font=font, fill=255)
        y += bottom - top + gap
    return image


def save_pbm(path, image):
    width, height = image.size
    pixels = image.load()
    rows = [" ".join("1" if pixels[x, y] >= 128 else "0" for x in range(width)) for y in range(height)]
    with path.open("w", encoding="ascii", newline="\n") as file:
        file.write(f"P1\n{width} {height}\n" + "\n".join(rows) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--font", required=True, type=Path, help="Times New Roman Regular .ttf")
    parser.add_argument("--out", required=True, type=Path, help="Directory for assets/ and src/tables/")
    parser.add_argument("--label", default="GMS_stable_1.5.1", help="Text on the Fn+F1 screen")
    args = parser.parse_args()
    assets = args.out / "assets"
    tables = args.out / "src" / "tables"
    assets.mkdir(parents=True, exist_ok=True)
    tables.mkdir(parents=True, exist_ok=True)

    font = ImageFont.truetype(str(args.font), 27)
    require(font.getname() == ("Times New Roman", "Regular"), "Expected Times New Roman Regular")
    for size in range(27, 0, -1):
        label_font = font.font_variant(size=size)
        left, _, right, _ = label_font.getbbox(args.label)
        if right - left <= 136:
            break
    save_pbm(assets / "version.pbm", render_lines([args.label], label_font, 136, 27))
    save_pbm(assets / "reset.pbm", render_lines(["Fn+Del", "3 сек. для сброса"], font, gap=4))
    save_pbm(assets / "notice.pbm", render_lines(["Используй ПО"], font, width=240))
    save_pbm(assets / "game_hint.pbm",
             render_lines(["Удерживайте 3 сек.", "для запуска игры"], font.font_variant(size=17), gap=3))
    make_calculator_masks(tables / "calculator_mask.h", args.font)


if __name__ == "__main__":
    main()


