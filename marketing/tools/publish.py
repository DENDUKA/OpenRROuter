"""Публикация обезличенного агрегата Rawrter из доверенной выгрузки.

Запускается вне модели: сырая выгрузка остаётся в доверенной среде, агенты
получают только aggregate.json с скрытыми малыми группами.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
from typing import Any

from data import SCHEMA, ExportError, read_document, summarize
from paths import ensure_state


def publish(
    source: dict[str, Any],
    output: Path,
    minimum: int = 5,
    spend_rub: Any = None,
    as_of: Any = None,
    spend_source: str | None = None,
) -> dict[str, Any]:
    report = summarize(source, minimum=minimum, spend_rub=spend_rub, as_of=as_of)
    if spend_source:
        report["sources"]["ad_spend"] = {"status": spend_source}
    elif spend_rub is not None:
        report["sources"]["ad_spend"] = {"status": "provided_in_trusted_environment"}
    else:
        report["sources"]["ad_spend"] = {"status": "not_provided"}
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_suffix(output.suffix + ".tmp")
    temporary.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(output)
    return report


def main() -> int:
    parser = argparse.ArgumentParser(description="Опубликовать агрегат Rawrter для маркетинга")
    parser.add_argument("--input", required=True, help="доверенная выгрузка events JSON")
    parser.add_argument("--output", help="путь aggregate.json (по умолчанию в локальном состоянии)")
    parser.add_argument("--minimum", type=int, default=5)
    parser.add_argument("--spend-rub", help="рекламный расход за период в рублях")
    parser.add_argument("--as-of", help="дата расчёта удержания/возраста когорты")
    args = parser.parse_args()
    state = ensure_state()
    output = Path(args.output) if args.output else state / "aggregates" / "aggregate.json"
    try:
        source = read_document(args.input)
        report = publish(
            source,
            output,
            minimum=args.minimum,
            spend_rub=args.spend_rub,
            as_of=args.as_of,
        )
    except (ExportError, OSError, ValueError) as error:
        print(f"Не удалось опубликовать агрегат: {type(error).__name__}: {error}")
        return 2
    print(json.dumps({"output": str(output), "schema": report["schema"], "minimum_group": report["minimum_group"]}, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
