"""Импорт выгрузки Вордстата (до подключения платного API).

Поддерживаются XLSX, CSV и TSV. Ожидаемые колонки: «Фраза»/«Поисковый запрос»
и «Показы»/«Число показов». Регион и период передаются явно и сохраняются в
результате: без них выгрузка не интерпретируется.
"""
from __future__ import annotations

import argparse
import csv
import io
import json
import re
from pathlib import Path
from typing import Any

from openpyxl import load_workbook

HEADER_ALIASES = {
    "phrase": ("фраза", "поисковый запрос", "запрос", "query", "phrase"),
    "shows": ("показы", "число показов", "показов", "shows", "impressions"),
}


class WordstatError(ValueError):
    pass


def _normalize_header(value: Any) -> str:
    return re.sub(r"\s+", " ", str(value or "").strip().lower())


def _find_columns(header: list[Any]) -> tuple[int, int]:
    normalized = [_normalize_header(h) for h in header]
    phrase_index = next((i for i, h in enumerate(normalized) if h in HEADER_ALIASES["phrase"]), None)
    shows_index = next((i for i, h in enumerate(normalized) if h in HEADER_ALIASES["shows"]), None)
    if phrase_index is None or shows_index is None:
        raise WordstatError("не найдены колонки фразы и показов")
    return phrase_index, shows_index


def _read_rows(path: Path) -> list[list[Any]]:
    suffix = path.suffix.lower()
    if suffix in (".xlsx", ".xlsm"):
        workbook = load_workbook(path, read_only=True, data_only=True)
        try:
            sheet = workbook.active
            return [list(row) for row in sheet.iter_rows(values_only=True)]
        finally:
            workbook.close()
    if suffix in (".csv", ".tsv", ".txt"):
        raw = path.read_text(encoding="utf-8-sig")
        delimiter = "\t" if suffix in (".tsv", ".txt") else ","
        if suffix == ".csv":
            counts = {candidate: raw.count(candidate) for candidate in ("\t", ";", ",")}
            delimiter = max(counts, key=counts.get)
        return [row for row in csv.reader(io.StringIO(raw), delimiter=delimiter)]
    raise WordstatError("поддерживаются XLSX, CSV и TSV")


def parse_wordstat(path: Path, region: str, period: str) -> dict[str, Any]:
    if not region.strip() or not period.strip():
        raise WordstatError("нужно явно указать регион и период")
    rows = _read_rows(path)
    if not rows:
        raise WordstatError("пустая выгрузка")
    phrase_index, shows_index = _find_columns(rows[0])
    queries: list[dict[str, Any]] = []
    for line_number, row in enumerate(rows[1:], start=2):
        if not row or all(cell in (None, "") for cell in row):
            continue
        phrase = str(row[phrase_index] if phrase_index < len(row) else "").strip()
        if not phrase:
            continue
        raw_shows = row[shows_index] if shows_index < len(row) else None
        try:
            shows = int(str(raw_shows).replace(" ", "").replace("\u00a0", "").replace(",", ""))
        except (TypeError, ValueError):
            raise WordstatError(f"нечисловые показы в строке {line_number}") from None
        if shows < 0:
            raise WordstatError(f"отрицательные показы в строке {line_number}")
        queries.append({"phrase": phrase, "shows": shows})
    if not queries:
        raise WordstatError("нет строк с фразами")
    queries.sort(key=lambda item: (-item["shows"], item["phrase"]))
    total = sum(item["shows"] for item in queries)
    return {
        "schema": "rawrter.marketing.wordstat.v1",
        "source": "wordstat_export_import",
        "region": region,
        "period": period,
        "queries": queries,
        "total_shows": total,
        "note": "импорт выгрузки; это не запрос к платному API и не подтверждение квот",
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("file")
    parser.add_argument("--region", required=True)
    parser.add_argument("--period", required=True)
    parser.add_argument("--output")
    args = parser.parse_args()
    try:
        result = parse_wordstat(Path(args.file), args.region, args.period)
    except (WordstatError, OSError) as error:
        print(f"Не удалось разобрать выгрузку: {error}")
        return 2
    text = json.dumps(result, ensure_ascii=False, indent=2)
    if args.output:
        Path(args.output).write_text(text, encoding="utf-8")
    else:
        print(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
