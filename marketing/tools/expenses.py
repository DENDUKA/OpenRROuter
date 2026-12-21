"""Фактические закупки и распределение расходов по месяцам.

Одна строка «Закупок» — одна оплата или возврат. Подписка распределяется по
дням периода действия; инфраструктура относится на месяц операции отдельно.
Все суммы считаются в копейках, чтобы распределение в точности сходилось с
фактической закупкой. Отсутствие данных не превращается в ноль.
"""
from __future__ import annotations

from collections import defaultdict
from dataclasses import dataclass, field
from datetime import date, timedelta
from decimal import Decimal, InvalidOperation
from typing import Any, Iterable

DIRECT_KINDS = {"subscription"}
INFRA_KINDS = {"infrastructure"}
OPERATION_TYPES = {"purchase", "refund"}


class ExpenseError(ValueError):
    pass


@dataclass
class PurchaseRow:
    operation_id: str
    operation_date: date
    supplier: str
    subscription: str
    period_start: date | None
    period_end: date | None
    kind: str
    operation_type: str
    amount: Decimal
    currency: str
    actual_rub: Decimal | None
    fx_rate: Decimal | None = None
    commission_rub: Decimal | None = None
    note: str = ""
    checks: list[str] = field(default_factory=list)


def _parse_date(value: Any, field_name: str, required: bool = True) -> date | None:
    if value in (None, ""):
        if required:
            raise ExpenseError(f"{field_name} is required")
        return None
    if isinstance(value, date):
        return value
    try:
        return date.fromisoformat(str(value)[:10])
    except ValueError:
        raise ExpenseError(f"invalid date in {field_name}") from None


def _parse_money(value: Any, field_name: str, required: bool = False) -> Decimal | None:
    if value in (None, ""):
        if required:
            raise ExpenseError(f"{field_name} is required")
        return None
    try:
        amount = Decimal(str(value).replace(" ", "").replace(",", "."))
    except (InvalidOperation, ValueError):
        raise ExpenseError(f"invalid amount in {field_name}") from None
    if not amount.is_finite():
        raise ExpenseError(f"invalid amount in {field_name}")
    return amount


def parse_row(raw: dict[str, Any]) -> PurchaseRow:
    allowed = {
        "operation_id", "operation_date", "supplier", "subscription",
        "period_start", "period_end", "kind", "operation_type",
        "amount", "currency", "fx_rate", "commission_rub", "actual_rub", "note",
    }
    extra = set(raw) - allowed
    if extra:
        raise ExpenseError(f"unknown purchase fields: {', '.join(sorted(extra))}")
    operation_id = str(raw.get("operation_id", "")).strip()
    if not operation_id:
        raise ExpenseError("operation_id is required")
    operation_date = _parse_date(raw.get("operation_date"), "operation_date")
    supplier = str(raw.get("supplier", "")).strip()
    if not supplier:
        raise ExpenseError("supplier is required")
    subscription = str(raw.get("subscription", "")).strip()
    kind = str(raw.get("kind", "subscription")).strip()
    if kind not in DIRECT_KINDS | INFRA_KINDS:
        raise ExpenseError("kind must be subscription or infrastructure")
    operation_type = str(raw.get("operation_type", "purchase")).strip()
    if operation_type not in OPERATION_TYPES:
        raise ExpenseError("operation_type must be purchase or refund")
    currency = str(raw.get("currency", "RUB")).strip().upper()
    if not currency or len(currency) > 8:
        raise ExpenseError("invalid currency")
    amount = _parse_money(raw.get("amount"), "amount", required=True)
    if amount <= 0:
        raise ExpenseError("amount must be positive")
    period_start = _parse_date(raw.get("period_start"), "period_start", required=False)
    period_end = _parse_date(raw.get("period_end"), "period_end", required=False)
    fx_rate = _parse_money(raw.get("fx_rate"), "fx_rate", required=False)
    commission = _parse_money(raw.get("commission_rub"), "commission_rub", required=False)
    actual_rub = _parse_money(raw.get("actual_rub"), "actual_rub", required=False)
    row = PurchaseRow(
        operation_id=operation_id,
        operation_date=operation_date,
        supplier=supplier,
        subscription=subscription,
        period_start=period_start,
        period_end=period_end,
        kind=kind,
        operation_type=operation_type,
        amount=amount,
        currency=currency,
        actual_rub=actual_rub,
        fx_rate=fx_rate,
        commission_rub=commission,
        note=str(raw.get("note", "")),
    )
    if kind == "subscription":
        if period_start is None or period_end is None:
            row.checks.append("subscription_without_service_period")
        elif period_end < period_start:
            raise ExpenseError("period_end before period_start")
    if row.actual_rub is None:
        if currency == "RUB":
            row.actual_rub = amount + (commission or Decimal(0))
        elif fx_rate is not None:
            row.actual_rub = (amount * fx_rate).quantize(Decimal("0.01")) + (commission or Decimal(0))
        else:
            row.checks.append("missing_rub_amount_or_fx_rate")
    if operation_type == "refund":
        row.actual_rub = -abs(row.actual_rub) if row.actual_rub is not None else None
    return row


def allocate_cents(amount_cents: int, start: date, end: date) -> list[tuple[str, int]]:
    """Делит сумму по дням [start, end] и группирует по месяцам.

    Остаток от деления добавляется к последнему месяцу: сумма частей всегда
    равна исходной сумме. Отрицательные суммы (возвраты) делится по модулю.
    """
    if end < start:
        raise ExpenseError("period_end before period_start")
    total_days = (end - start).days + 1
    if total_days <= 0:
        raise ExpenseError("zero service period")
    days_by_month: dict[str, int] = defaultdict(int)
    cursor = start
    while cursor <= end:
        days_by_month[cursor.strftime("%Y-%m")] += 1
        cursor += timedelta(days=1)
    sign = -1 if amount_cents < 0 else 1
    absolute = abs(amount_cents)
    months = sorted(days_by_month)
    result: list[tuple[str, int]] = []
    allocated = 0
    for index, month in enumerate(months):
        if index == len(months) - 1:
            part = absolute - allocated
        else:
            part = absolute * days_by_month[month] // total_days
            allocated += part
        result.append((month, sign * part))
    return result


def allocate_row(row: PurchaseRow) -> list[tuple[str, int]]:
    if row.actual_rub is None:
        return []
    cents = int((row.actual_rub * 100).to_integral_value())
    if row.kind == "infrastructure":
        return [(row.operation_date.strftime("%Y-%m"), cents)]
    if row.period_start is None or row.period_end is None:
        return []
    return allocate_cents(cents, row.period_start, row.period_end)


def build_report(raw_rows: Iterable[dict[str, Any]]) -> dict[str, Any]:
    rows: list[PurchaseRow] = []
    duplicate_ids: list[str] = []
    seen: set[str] = set()
    for raw in raw_rows:
        row = parse_row(raw)
        if row.operation_id in seen:
            duplicate_ids.append(row.operation_id)
            continue
        seen.add(row.operation_id)
        rows.append(row)

    by_month: dict[str, list[dict[str, Any]]] = defaultdict(list)
    by_supplier_month: dict[tuple[str, str], int] = defaultdict(int)
    totals: dict[str, int] = defaultdict(int)
    by_month_kind: dict[tuple[str, str], int] = defaultdict(int)
    problems: list[dict[str, Any]] = []
    for row in rows:
        for check in row.checks:
            problems.append({"operation_id": row.operation_id, "check": check})
        allocation = allocate_row(row)
        if not allocation and row.actual_rub is not None:
            problems.append({"operation_id": row.operation_id, "check": "not_allocated"})
        for month, cents in allocation:
            by_month[month].append({
                "operation_id": row.operation_id,
                "supplier": row.supplier,
                "subscription": row.subscription,
                "kind": row.kind,
                "operation_type": row.operation_type,
                "amount_rub": format(Decimal(cents) / 100, "f"),
                "days": (row.period_end - row.period_start).days + 1
                if row.period_start and row.period_end and row.kind == "subscription" else 1,
            })
            by_supplier_month[(row.supplier, month)] += cents
            by_month_kind[(month, row.kind)] += cents
            totals[row.kind] += cents

    def _money(cents: int) -> str:
        return format((Decimal(cents) / 100).quantize(Decimal("0.01")), "f")

    months = sorted(by_month)
    return {
        "schema": "rawrter.marketing.expenses.v1",
        "rows": len(rows),
        "duplicates": sorted(set(duplicate_ids)),
        "problems": problems,
        "months": {
            month: {
                "subscription_rub": _money(by_month_kind.get((month, "subscription"), 0)),
                "infrastructure_rub": _money(by_month_kind.get((month, "infrastructure"), 0)),
                "total_rub": _money(sum(cents for (m, _k), cents in by_month_kind.items() if m == month)),
                "allocations": by_month[month],
            }
            for month in months
        },
        "suppliers": {
            supplier: {
                month: _money(cents)
                for (s, month), cents in sorted(by_supplier_month.items())
                if s == supplier
            }
            for supplier in sorted({s for s, _ in by_supplier_month})
        },
        "totals": {kind: _money(value) for kind, value in sorted(totals.items())},
        "checks": {
            "all_purchases_allocated": not any(p["check"] == "not_allocated" for p in problems),
            "no_duplicates": not duplicate_ids,
            "no_missing_fx": not any(p["check"] == "missing_rub_amount_or_fx_rate" for p in problems),
            "no_period_gaps": not any(p["check"] == "subscription_without_service_period" for p in problems),
            "months_with_data": months,
            "zero_or_absent_is_not_zero": True,
        },
        "notes": [
            "subscription cost is spread over service days; remainder stays in the last month",
            "infrastructure is reported separately from direct purchases",
            "missing data is flagged, never treated as zero",
        ],
    }


# Структура листов Google Таблицы: заголовки и допустимые значения.
SHEETS = {
    "Закупки": {
        "headers": [
            "Номер операции", "Дата операции", "Код поставщика", "Код подписки",
            "Период с", "Период по", "Вид расхода", "Тип операции", "Сумма",
            "Валюта", "Курс ₽/ед.", "Фактически списано ₽ с комиссией", "Комиссия ₽",
            "Источник / основание", "Проверка", "Примечание",
        ],
        "validations": {
            "G": ["подписка", "инфраструктура"],
            "H": ["покупка", "возврат"],
            "J": ["RUB", "USD", "EUR", "CNY", "KZT"],
        },
    },
    "Расходы по месяцам": {
        "headers": [
            "Месяц", "Код поставщика", "Код подписки", "Вид расхода", "Номер операции",
            "Сумма ₽", "Дней в периоде", "Проверка",
        ],
        "validations": {"D": ["подписка", "инфраструктура"]},
    },
    "Сводка": {
        "headers": [
            "Месяц", "Подписки ₽", "Инфраструктура ₽", "Итого ₽",
            "Закупок", "Денег без курса", "Дубли", "Проверка полноты",
        ],
        "validations": {},
    },
}
