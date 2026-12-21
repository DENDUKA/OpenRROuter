#!/usr/bin/env python3
"""Локальная сборка баннера 1200×628 из SVG-шаблона (fallback без генератора изображений).

Правило `creative`: если общий генератор изображений недоступен, баннер собирается
локально из редактируемого шаблона `marketing/templates/banner.svg`. Скрипт не
обращается к сети и не требует дополнительных библиотек; результат — SVG-исходник,
который можно передать дизайнеру или конвертировать в PNG в браузере/инструменте.
"""
from __future__ import annotations

import argparse
import html
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TEMPLATE = ROOT / "templates" / "banner.svg"
WIDTH = 1200
HEIGHT = 628
TITLE_LIMIT = 27


def _clean(value: str, limit: int, field: str) -> str:
    text = re.sub(r"\s+", " ", (value or "").strip())
    if len(text) > limit:
        raise ValueError(f"{field}: максимум {limit} символов")
    return text


def _wrap_two_lines(title: str) -> tuple[str, str]:
    words = title.split()
    if not words:
        raise ValueError("title: нужен непустой заголовок")
    lines: list[str] = []
    current = ""
    for word in words:
        candidate = f"{current} {word}".strip()
        if len(candidate) <= TITLE_LIMIT:
            current = candidate
            continue
        if current:
            lines.append(current)
            current = word
        else:
            raise ValueError(f"title: слово длиннее {TITLE_LIMIT} символов")
    if current:
        lines.append(current)
    if len(lines) > 2:
        raise ValueError("title: не помещается в две строки шаблона")
    return lines[0], (lines[1] if len(lines) > 1 else "")


def render(
    title: str,
    subtitle: str = "",
    badge: str = "RAWRTER",
    footer: str = "",
    width: int = WIDTH,
    height: int = HEIGHT,
) -> str:
    if (width, height) != (WIDTH, HEIGHT):
        raise ValueError(f"шаблон поддерживает размер {WIDTH}×{HEIGHT}; для другого размера поправьте templates/banner.svg")
    title = _clean(title, 70, "title")
    subtitle = _clean(subtitle, 90, "subtitle")
    badge = _clean(badge, 24, "badge") or "RAWRTER"
    footer = _clean(footer, 60, "footer")
    line1, line2 = _wrap_two_lines(title)
    badge_width = max(120, 48 + len(badge) * 14)
    template = TEMPLATE.read_text(encoding="utf-8")
    values = {
        "WIDTH": str(width),
        "HEIGHT": str(height),
        "BADGE_WIDTH": str(badge_width),
        "BADGE": html.escape(badge, quote=True),
        "TITLE_LINE_1": html.escape(line1, quote=True),
        "TITLE_LINE_2": html.escape(line2, quote=True),
        "SUBTITLE": html.escape(subtitle, quote=True),
        "FOOTER": html.escape(footer, quote=True),
        "ARIA_LABEL": html.escape(" ".join(part for part in (badge, title, subtitle) if part), quote=True),
    }
    result = template
    for key, value in values.items():
        result = result.replace("{{" + key + "}}", value)
    if re.search(r"\{\{[A-Z0-9_]+\}\}", result):
        raise ValueError("в шаблоне остались незаполненные плейсхолдеры")
    return result


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Собрать SVG-баннер 1200×628 из локального шаблона")
    parser.add_argument("--title", required=True)
    parser.add_argument("--subtitle", default="")
    parser.add_argument("--badge", default="RAWRTER")
    parser.add_argument("--footer", default="")
    parser.add_argument("--width", type=int, default=WIDTH)
    parser.add_argument("--height", type=int, default=HEIGHT)
    parser.add_argument("--output", required=True)
    args = parser.parse_args(argv)
    try:
        svg = render(args.title, args.subtitle, args.badge, args.footer, args.width, args.height)
    except ValueError as error:
        print(f"Ошибка баннера: {error}", file=sys.stderr)
        return 2
    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(svg, encoding="utf-8")
    print(f"Баннер сохранён: {output} ({args.width}×{args.height})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
