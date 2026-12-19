"""Render a static Rawrter Telegram card from a UTF-8 JSON brief."""

import argparse
import json
import os
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont


SIZE = 1080
MARGIN = 88
TEXT_WIDTH = SIZE - 2 * MARGIN
TITLE_AREA_START = 212
TITLE_AREA_END = 974
BACKGROUND = "#111113"
FOREGROUND = "#f5f5f5"
SECONDARY = "#a1a1aa"


def load_font(size: int, bold: bool = False) -> ImageFont.FreeTypeFont:
    windows_fonts = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts"
    segoe = windows_fonts / ("segoeuib.ttf" if bold else "segoeui.ttf")
    dejavu = "DejaVuSans-Bold.ttf" if bold else "DejaVuSans.ttf"
    return ImageFont.truetype(segoe if segoe.is_file() else dejavu, size)


def wrap_text(draw: ImageDraw.ImageDraw, text: str, font: ImageFont.FreeTypeFont) -> str:
    lines = []
    for paragraph in text.splitlines():
        line = ""
        for word in paragraph.split():
            if draw.textlength(word, font=font) > TEXT_WIDTH:
                raise ValueError("A word is too wide for the card.")
            candidate = f"{line} {word}" if line else word
            if draw.textlength(candidate, font=font) > TEXT_WIDTH:
                lines.append(line)
                line = word
            else:
                line = candidate
        lines.append(line)
    return "\n".join(lines)


def render_card(title: str, body: str, output: Path) -> None:
    image = Image.new("RGB", (SIZE, SIZE), BACKGROUND)
    draw = ImageDraw.Draw(image)
    title_font = load_font(84, bold=True)
    body_font = load_font(44)
    title_text = wrap_text(draw, title, title_font)
    body_text = wrap_text(draw, body, body_font)
    spacing = 12
    title_box = draw.multiline_textbbox((0, 0), title_text, font=title_font, spacing=spacing)
    body_box = draw.multiline_textbbox((0, 0), body_text, font=body_font, spacing=spacing)
    title_height = title_box[3] - title_box[1]
    body_height = body_box[3] - body_box[1]
    gap = 42 if body_text else 0
    total_height = title_height + gap + body_height
    available_height = TITLE_AREA_END - TITLE_AREA_START
    if total_height > available_height:
        raise ValueError("Text is too tall for the card. Shorten it or move a detail to the caption.")

    top = TITLE_AREA_START + (available_height - total_height) // 2
    draw.text((MARGIN, 83), "Rawrter", font=load_font(42, bold=True), fill=FOREGROUND)
    draw.line((MARGIN, 174, SIZE - MARGIN, 174), fill="#3f3f46", width=2)
    draw.multiline_text(
        (MARGIN, top - title_box[1]), title_text, font=title_font, fill=FOREGROUND, spacing=spacing
    )
    if body_text:
        body_top = top + title_height + gap
        draw.multiline_text(
            (MARGIN, body_top - body_box[1]), body_text, font=body_font, fill=SECONDARY, spacing=spacing
        )
    image.save(output, format="PNG")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("brief", type=Path, help="JSON with title and optional body")
    parser.add_argument("output", type=Path, help="Destination PNG")
    args = parser.parse_args()
    try:
        brief = json.loads(args.brief.read_text(encoding="utf-8-sig"))
        if not isinstance(brief, dict):
            raise ValueError("The brief must be a JSON object.")
        title = brief.get("title")
        body = brief.get("body", "")
        if not isinstance(title, str) or not title.strip() or not isinstance(body, str):
            raise ValueError("Use a nonempty string for title and an optional string for body.")
        render_card(title.strip(), body.strip(), args.output)
    except (OSError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
