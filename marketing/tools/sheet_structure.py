"""Структура листов Google Таблицы «Закупки / Расходы по месяцам / Сводка».

Готовит TSV для вставки в редакторской сессии владельца и проверяет резервную
копию книги. Скрипт не содержит секретов и не обращается к сети.
"""
from __future__ import annotations

import argparse
import json
from datetime import date
from pathlib import Path
from typing import Any

from openpyxl import load_workbook

EXPECTED_EXISTING = ["Доступы", "Лист5", "Биллинг", "Поставщики", "Модели", "Аккаунты"]
NEW_TABS = ["Закупки", "Расходы по месяцам", "Сводка"]

PURCHASE_HEADERS = [
    "Номер операции", "Дата операции", "Код поставщика", "Код подписки",
    "Период с", "Период по", "Вид расхода", "Тип операции", "Сумма",
    "Валюта", "Курс ₽/ед.", "Фактически списано ₽ с комиссией", "Комиссия ₽",
    "Источник / основание", "Проверка", "Примечание",
]

MONTHLY_HEADERS = [
    "Месяц", "Код поставщика", "Код подписки", "Вид расхода", "Номер операции",
    "Сумма ₽", "Дней в периоде", "Проверка",
]

SUMMARY_HEADERS = [
    "Месяц", "Подписки ₽", "Инфраструктура ₽", "Итого ₽",
    "Закупок", "Денег без курса", "Дубли", "Проверка полноты",
]


def purchase_check(row: int) -> str:
    # Разделитель аргументов в русской локали Google Таблиц — «;».
    return (
        f'=IF(A{row}="";"";'
        f'IF(COUNTIF($A$2:$A$2000;A{row})>1;"дубль номера";'
        f'IF(AND(G{row}="подписка";OR(E{row}="";F{row}=""));"нет периода";'
        f'IF(IFERROR(F{row}<E{row};FALSE);"конец раньше начала";'
        f'IF(AND(J{row}<>"RUB";OR(L{row}="";K{row}=""));"нет курса/рублей";'
        f'IF(OR(A{row}="";B{row}="";C{row}="";I{row}="");"не заполнено";'
        f'IF(AND(G{row}<>"подписка";G{row}<>"инфраструктура");"вид расхода";'
        f'IF(AND(H{row}<>"покупка";H{row}<>"возврат");"тип операции";"ok"))))))))'
    )


def monthly_check(row: int) -> str:
    return (
        f'=IF(A{row}="";"";IF(COUNTIF($A$2:$A$5000;$A{row}&"|"&$E{row}&"|"&$B{row})>1;'
        f'"дубль строки";IF(AND(D{row}<>"подписка";D{row}<>"инфраструктура");"вид расхода";"ok")))'
    )


def build_purchases(rows: int = 200) -> str:
    lines = ["\t".join(PURCHASE_HEADERS)]
    for row in range(2, rows + 2):
        values = [""] * len(PURCHASE_HEADERS)
        values[14] = purchase_check(row)
        lines.append("\t".join(values))
    return "\n".join(lines)


def build_monthly(rows: int = 200) -> str:
    lines = ["\t".join(MONTHLY_HEADERS)]
    for row in range(2, rows + 2):
        values = [""] * len(MONTHLY_HEADERS)
        values[7] = monthly_check(row)
        lines.append("\t".join(values))
    return "\n".join(lines)


def _month_list(start_year: int = 2026, start_month: int = 1, count: int = 36) -> list[str]:
    result = []
    year, month = start_year, start_month
    for _ in range(count):
        result.append(f"{year:04d}-{month:02d}")
        month += 1
        if month == 13:
            year += 1
            month = 1
    return result


def summary_rows(start_year: int = 2026, count: int = 36) -> list[list[str]]:
    rows: list[list[str]] = []
    for month in _month_list(start_year, 1, count):
        year, mon = int(month[:4]), int(month[5:7])
        start = f'DATE({year};{mon};1)'
        end = f'EOMONTH(DATE({year};{mon};1);0)'
        r = len(rows) + 2
        rows.append([
            month,
            f"=SUMIFS('Расходы по месяцам'!$F$2:$F$5000;'Расходы по месяцам'!$A$2:$A$5000;$A{r};'Расходы по месяцам'!$D$2:$D$5000;\"подписка\")",
            f"=SUMIFS('Расходы по месяцам'!$F$2:$F$5000;'Расходы по месяцам'!$A$2:$A$5000;$A{r};'Расходы по месяцам'!$D$2:$D$5000;\"инфраструктура\")",
            f"=B{r}+C{r}",
            f"=COUNTIFS('Закупки'!$B$2:$B$2000;\">=\"&{start};'Закупки'!$B$2:$B$2000;\"<=\"&{end})",
            f"=COUNTIFS('Закупки'!$B$2:$B$2000;\">=\"&{start};'Закупки'!$B$2:$B$2000;\"<=\"&{end};'Закупки'!$O$2:$O$2000;\"нет курса/рублей\")",
            f"=COUNTIFS('Закупки'!$B$2:$B$2000;\">=\"&{start};'Закупки'!$B$2:$B$2000;\"<=\"&{end};'Закупки'!$O$2:$O$2000;\"дубль номера\")",
            f'=IF(AND(E{r}=0;D{r}=0);"нет данных за месяц";IF(OR(F{r}>0;G{r}>0);"есть ошибки";"ok"))',
        ])
    return rows


def build_summary() -> str:
    # Правый блок: итоги по поставщикам (динамический список из «Закупок»).
    header = list(SUMMARY_HEADERS) + [""] + ["Поставщик", "Итого ₽", "Операций"]
    lines = ["\t".join(header)]
    rows = summary_rows()
    rows = [list(row) for row in rows]
    for row in rows:
        # Ведущий апостроф сохраняет месяц как текст YYYY-MM, чтобы SUMIFS совпадал
        # с колонкой A листа «Расходы по месяцам» (а не превращался в дату).
        row[0] = "'" + row[0]
    for index, row in enumerate(rows):
        values = list(row)
        excel_row = index + 2
        if index < 20:
            supplier_cell = (
                "=IFERROR(SORT(UNIQUE(FILTER('Закупки'!$C$2:$C$2000;'Закупки'!$C$2:$C$2000<>\"\")));\"\")"
                if index == 0 else ""
            )
            values += [
                "",
                supplier_cell,
                f"=IF(J{excel_row}=\"\";\"\";SUMIF('Закупки'!$C$2:$C$2000;J{excel_row};'Закупки'!$L$2:$L$2000))",
                f"=IF(J{excel_row}=\"\";\"\";COUNTIF('Закупки'!$C$2:$C$2000;J{excel_row}))",
            ]
        lines.append("\t".join(values))
    lines.append("")
    lines.append("Примечание:\tПустой месяц означает отсутствие данных, а не ноль. Строки «Расходы по месяцам» формируются скриптом marketing/tools/expenses.py из «Закупок»; инфраструктура показывается отдельно от подписок.")
    return "\n".join(lines)


def write_tsv(directory: Path) -> dict[str, str]:
    directory.mkdir(parents=True, exist_ok=True)
    texts = {
        "Закупки": build_purchases(),
        "Расходы по месяцам": build_monthly(),
        "Сводка": build_summary(),
    }
    paths = {}
    for name, text in texts.items():
        path = directory / (name.replace(" ", "_") + ".tsv")
        path.write_text(text, encoding="utf-8")
        paths[name] = str(path)
    return paths


def verify_backup(path: Path) -> dict[str, Any]:
    workbook = load_workbook(path, data_only=False)
    try:
        sheets = workbook.sheetnames
        formulas = {}
        for name in EXPECTED_EXISTING:
            if name in workbook.sheetnames:
                worksheet = workbook[name]
                count = sum(
                    1 for row in worksheet.iter_rows()
                    for cell in row
                    if isinstance(cell.value, str) and cell.value.startswith("=")
                )
                formulas[name] = count
        return {
            "sheets": sheets,
            "original_sheets_present": all(name in sheets for name in EXPECTED_EXISTING),
            "formula_counts_original": formulas,
        }
    finally:
        workbook.close()


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", required=True)
    parser.add_argument("--verify-backup")
    args = parser.parse_args()
    result: dict[str, Any] = {"tsv": write_tsv(Path(args.out))}
    if args.verify_backup:
        result["backup"] = verify_backup(Path(args.verify_backup))
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
