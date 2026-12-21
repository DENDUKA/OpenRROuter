"""Обезличенные агрегаты Rawrter для маркетинговой команды.

Модуль работает только с доверенной выгрузкой без персональных данных:
псевдоним актора, тип события, идентификатор события, время и (для платежей)
сумма в рублях. Контакты, ключи, тексты запросов и ClientID сюда не попадают.
Все малые группы скрываются: отсутствие значения не означает ноль.
"""
from __future__ import annotations

from collections import Counter, defaultdict
from datetime import date, datetime, timedelta, timezone
from decimal import Decimal, InvalidOperation
from pathlib import Path
from typing import Any, Iterable
import json
import re

SCHEMA = "rawrter.marketing.aggregate.v1"
EXPORT_SCHEMA = "rawrter.marketing.export.v1"

ALLOWED_KINDS = {
    "signup",
    "api_key_created",
    "api_request",
    "ad_click",
    "payment",
    "refund",
    "company_payment",
    "company_refund",
    "b2b_lead",
    "b2b_invoice",
}

EVENT_KEYS = {"actor", "kind", "event_id", "at", "campaign", "rub"}
ACTOR_RE = re.compile(r"^[A-Za-z0-9_.:\-]{3,64}$")
DATE_EVENT_KINDS = {"payment", "refund", "company_payment", "company_refund"}


class ExportError(ValueError):
    """Доверенная выгрузка не прошла проверку контракта."""


def _decimal(value: Any, field: str) -> Decimal:
    try:
        amount = Decimal(str(value))
    except (InvalidOperation, TypeError, ValueError):
        raise ExportError(f"invalid decimal in {field}") from None
    if not amount.is_finite():
        raise ExportError(f"invalid decimal in {field}")
    return amount


def _parse_dt(value: Any, field: str) -> datetime:
    if not isinstance(value, str) or not value.strip():
        raise ExportError(f"missing timestamp in {field}")
    try:
        parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        raise ExportError(f"invalid timestamp in {field}") from None
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=timezone.utc)
    return parsed.astimezone(timezone.utc)


def _period_bounds(period: dict[str, Any]) -> tuple[date, date]:
    if not isinstance(period, dict) or set(period) - {"from", "to"} or {"from", "to"} - set(period):
        raise ExportError("period must be {from: YYYY-MM-DD, to: YYYY-MM-DD}")
    try:
        start = date.fromisoformat(period["from"])
        end = date.fromisoformat(period["to"])
    except (TypeError, ValueError):
        raise ExportError("invalid period dates") from None
    if end < start:
        raise ExportError("period end before start")
    if (end - start).days > 731:
        raise ExportError("period is too long")
    return start, end


def validate_export(source: dict[str, Any]) -> list[dict[str, Any]]:
    """Проверяет выгрузку и возвращает нормализованные события.

    Строго запрещает лишние поля события: email, телефон, имя, токен, текст
    запроса, IP, ClientID не могут просочиться в агрегат случайно.
    """
    if not isinstance(source, dict) or source.get("schema") != EXPORT_SCHEMA:
        raise ExportError("unexpected export schema")
    if set(source) - {"schema", "period", "generated_at", "sources", "events", "spend_rub", "actual_costs_rub", "usage_revenue_rub"}:
        raise ExportError("unexpected top-level fields")
    _period_bounds(source.get("period"))
    events = source.get("events")
    if not isinstance(events, list):
        raise ExportError("events must be a list")
    normalized: list[dict[str, Any]] = []
    for index, raw in enumerate(events):
        if not isinstance(raw, dict):
            raise ExportError(f"event {index} is not an object")
        extra = set(raw) - EVENT_KEYS
        if extra:
            raise ExportError(f"event {index} has forbidden fields: {', '.join(sorted(extra))}")
        actor = raw.get("actor")
        if not isinstance(actor, str) or not ACTOR_RE.match(actor) or "@" in actor:
            raise ExportError(f"event {index} has invalid actor pseudonym")
        kind = raw.get("kind")
        if kind not in ALLOWED_KINDS:
            raise ExportError(f"event {index} has unknown kind")
        event_id = raw.get("event_id")
        if not isinstance(event_id, str) or not 1 <= len(event_id) <= 80:
            raise ExportError(f"event {index} has invalid event_id")
        occurred = _parse_dt(raw.get("at"), f"event {index}.at")
        event: dict[str, Any] = {
            "actor": actor,
            "kind": kind,
            "event_id": event_id,
            "at": occurred,
        }
        if kind == "ad_click":
            campaign = raw.get("campaign")
            if not isinstance(campaign, str) or not 1 <= len(campaign) <= 128:
                raise ExportError(f"event {index} has invalid campaign")
            event["campaign"] = campaign
        elif raw.get("campaign") is not None:
            raise ExportError(f"event {index} campaign is allowed only for ad_click")
        if kind in ("payment", "refund", "company_payment", "company_refund"):
            if "rub" not in raw:
                raise ExportError(f"event {index} missing rub amount")
            amount = _decimal(raw.get("rub"), f"event {index}.rub")
            if amount == 0:
                raise ExportError(f"event {index} has zero amount")
            if kind in ("payment", "company_payment") and amount < 0:
                raise ExportError(f"event {index} payment must be positive")
            if kind in ("refund", "company_refund") and amount > 0:
                raise ExportError(f"event {index} refund must be negative or zero")
            event["rub"] = amount
        elif raw.get("rub") is not None:
            raise ExportError(f"event {index} rub is allowed only for money events")
        normalized.append(event)
    return normalized


def _unique_events(events: Iterable[dict[str, Any]]) -> dict[str, dict[tuple[str, str], dict[str, Any]]]:
    by_actor: dict[str, dict[tuple[str, str], dict[str, Any]]] = defaultdict(dict)
    for event in events:
        key = (event["kind"], event["event_id"])
        bucket = by_actor[event["actor"]]
        if key in bucket:
            previous = bucket[key]
            if previous != event:
                raise ExportError("conflicting duplicate event")
            continue
        bucket[key] = event
    return by_actor


def _suppress(value: Any, enough: bool) -> Any:
    return value if enough else None


def _money(value: Decimal) -> str:
    return format(value.quantize(Decimal("0.01")), "f")


def summarize(
    source: dict[str, Any],
    minimum: int = 5,
    spend_rub: Any = None,
    as_of: Any = None,
) -> dict[str, Any]:
    """Строит агрегат. Никакие персональные данные не возвращаются."""
    if not isinstance(minimum, int) or not 1 <= minimum <= 100:
        raise ExportError("minimum must be between 1 and 100")
    events = validate_export(source)
    period_start, period_end = _period_bounds(source["period"])
    by_actor = _unique_events(events)
    if as_of is None:
        as_of_dt = datetime.now(timezone.utc)
    elif isinstance(as_of, datetime):
        as_of_dt = as_of.astimezone(timezone.utc)
    else:
        as_of_dt = datetime.combine(date.fromisoformat(str(as_of)), datetime.max.time(), tzinfo=timezone.utc)

    counts: Counter[str] = Counter()
    attribution: dict[str, dict[tuple[str, str], dict[str, Any]]] = {
        "first": defaultdict(lambda: {"actors": set(), "amount": Decimal(0), "payments": 0}),
        "last": defaultdict(lambda: {"actors": set(), "amount": Decimal(0), "payments": 0}),
        "assist": defaultdict(lambda: {"actors": set(), "amount": Decimal(0), "payments": 0}),
    }
    unattributed: dict[str, dict[str, Any]] = defaultdict(lambda: {"actors": set(), "amount": Decimal(0), "payments": 0})
    net: dict[str, Decimal] = {"payment": Decimal(0), "company_payment": Decimal(0)}
    first_times: list[datetime] = []
    first_payment_time: dict[str, datetime] = {}
    retention_pairs: dict[str, list[datetime]] = defaultdict(list)
    payer_net: dict[str, Decimal] = defaultdict(Decimal)

    for actor, unique in by_actor.items():
        ordered = sorted(unique.values(), key=lambda e: (e["at"], e["event_id"]))
        kinds = {event["kind"] for event in ordered}
        counts.update(kinds & {"signup", "api_key_created", "api_request", "b2b_lead", "b2b_invoice"})
        first_payment_at: dict[str, datetime] = {}
        for kind in ("payment", "company_payment"):
            money_events = [e for e in ordered if e["kind"] == kind]
            refunds = [e for e in ordered if e["kind"] == ("refund" if kind == "payment" else "company_refund")]
            if not money_events:
                # Возврат без платежа — отдельная ошибка данных, не приписываем кампании.
                if refunds:
                    net[kind] += sum((e["rub"] for e in refunds), Decimal(0))
                continue
            ordered_money = [e for e in money_events if e["kind"] == kind]
            counts[f"first_{kind}"] += 1
            counts[f"repeat_{kind}"] += int(len(ordered_money) > 1)
            first_at = ordered_money[0]["at"]
            first_payment_at[kind] = first_at
            first_times.append(first_at)
            money_total = sum((e["rub"] for e in ordered_money), Decimal(0)) + sum((e["rub"] for e in refunds), Decimal(0))
            net[kind] += money_total
            if kind == "payment":
                first_payment_time[actor] = first_at
                payer_net[actor] += money_total
                api_after = [e["at"] for e in ordered if e["kind"] == "api_request" and e["at"] >= first_at]
                retention_pairs[actor] = api_after
            window_start = first_at - timedelta(days=30)
            clicks = [e for e in ordered if e["kind"] == "ad_click" and window_start <= e["at"] <= first_at]
            if not clicks:
                group = unattributed[kind]
                group["actors"].add(actor)
                group["payments"] += len(ordered_money)
                group["amount"] += money_total
                continue
            first_campaign = clicks[0]["campaign"]
            last_campaign = clicks[-1]["campaign"]
            for model, campaign in (("first", first_campaign), ("last", last_campaign)):
                group = attribution[model][(kind, campaign)]
                group["actors"].add(actor)
                group["payments"] += len(ordered_money)
                group["amount"] += money_total
            for campaign in sorted({c["campaign"] for c in clicks[:-1]} - {last_campaign}):
                group = attribution["assist"][(kind, campaign)]
                group["actors"].add(actor)
                group["payments"] += len(ordered_money)
                group["amount"] += money_total

    actors_by_event: dict[str, int | None] = {}
    for name, value in sorted(counts.items()):
        actors_by_event[name] = value if value >= minimum else None

    def _attribution_rows(model: str) -> list[dict[str, Any]]:
        rows = []
        for (kind, campaign), group in sorted(attribution[model].items()):
            size = len(group["actors"])
            if size < minimum:
                continue
            rows.append({
                "kind": kind,
                "campaign": campaign,
                "actors": size,
                "payments": group["payments"],
                "amount_rub": _money(group["amount"]),
            })
        return rows

    def _unattributed() -> dict[str, Any]:
        result: dict[str, Any] = {}
        for kind, group in sorted(unattributed.items()):
            size = len(group["actors"])
            if size >= minimum:
                result[kind] = {"actors": size, "payments": group["payments"], "amount_rub": _money(group["amount"])}
        return result

    first_payers = counts["first_payment"]
    company_payers = counts["first_company_payment"]
    net_deposits = _money(net["payment"]) if first_payers >= minimum else None
    net_company = _money(net["company_payment"]) if company_payers >= minimum else None

    # CAC: только при подтверждённых первых оплатах и известном расходе.
    spend = None if spend_rub is None else _decimal(spend_rub, "spend_rub")
    if spend is not None and spend < 0:
        raise ExportError("spend_rub must not be negative")
    if spend is None or first_payers < minimum or first_payers == 0:
        cac = None
        cac_reason = (
            "no_spend" if spend is None
            else "no_payers" if counts["first_payment"] == 0
            else "insufficient_group"
        )
    else:
        cac = _money(spend / Decimal(first_payers))
        cac_reason = None

    actual_costs = None
    if source.get("actual_costs_rub") is not None:
        actual_costs = _decimal(source["actual_costs_rub"], "actual_costs_rub")
    usage_revenue = None
    if source.get("usage_revenue_rub") is not None:
        usage_revenue = _decimal(source["usage_revenue_rub"], "usage_revenue_rub")

    ltv = None
    if first_payers >= minimum and payer_net:
        ltv = _money(sum(payer_net.values(), Decimal(0)) / Decimal(len(payer_net)))

    retention: dict[str, Any] = {}
    for days, label in ((1, "d1"), (7, "d7"), (30, "d30")):
        cutoff = as_of_dt - timedelta(days=days)
        eligible = [actor for actor, at in first_payment_time.items() if at <= cutoff]
        retained = [
            actor for actor in eligible
            if any(0 <= (moment - first_payment_time[actor]).total_seconds() <= days * 86400
                   for moment in retention_pairs[actor])
        ]
        if len(eligible) >= minimum:
            retention[label] = {
                "days": days,
                "eligible_actors": len(eligible),
                "retained_actors": len(retained),
                "rate": round(len(retained) / len(eligible), 4),
                "note": "among payers with a completed observation window",
            }
        else:
            retention[label] = {
                "days": days,
                "eligible_actors": None,
                "retained_actors": None,
                "rate": None,
                "note": "completed observation window too small or missing",
            }

    sources = source.get("sources") if isinstance(source.get("sources"), dict) else {}
    b2b_status = sources.get("b2b") if isinstance(sources.get("b2b"), dict) else {"status": "not_connected"}
    cost_status = "actual" if actual_costs is not None else "unavailable: supplier_actual_costs_not_loaded"
    revenue_status = "usage_revenue" if usage_revenue is not None else "unavailable: topups_are_not_service_revenue"

    profit = None
    profit_reason = None
    if actual_costs is not None and usage_revenue is not None and first_payers >= minimum:
        profit = _money(usage_revenue - actual_costs)
    else:
        profit_reason = "actual supplier costs or service revenue unavailable"

    notes = [
        "empty and suppressed groups do not imply zero",
        "payments and refunds are counted once in net deposits; attribution rows are overlapping views",
        "top-ups are balance cash, not recognized service revenue",
        "attribution window: 30 days before first payment of each actor",
    ]
    if first_payers < minimum:
        notes.append("payment cohort smaller than minimum group")
    if b2b_status.get("status") != "connected":
        notes.append("corporate sales source is not connected")

    return {
        "schema": SCHEMA,
        "period": {"from": source["period"]["from"], "to": source["period"]["to"]},
        "minimum_group": minimum,
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "as_of": as_of_dt.isoformat(),
        "sources": {
            "trusted_export": {"schema": EXPORT_SCHEMA, "events": len(events)},
            "b2b": b2b_status,
            "costs": {"status": cost_status},
            "revenue": {"status": revenue_status},
        },
        "summary": {
            "actors_total": _suppress(len(by_actor), len(by_actor) >= minimum),
            "actors_by_event": actors_by_event,
            "net_deposits_rub": net_deposits,
            "net_company_deposits_rub": net_company,
            "refunds_note": "refunds subtract from net deposits of the same kind",
            "attribution": {
                "first": _attribution_rows("first"),
                "last": _attribution_rows("last"),
                "assist": _attribution_rows("assist"),
                "unattributed": _unattributed(),
                "note": "model rows overlap; do not sum them; net_deposits_rub is the single financial total",
            },
            "cac_rub": cac,
            "cac_reason": cac_reason,
            "ltv_observed_rub": ltv,
            "ltv_basis": "average net deposits over the observed period; not a lifetime forecast",
            "retention": retention,
            "actual_costs_rub": _money(actual_costs) if actual_costs is not None and first_payers >= minimum else None,
            "service_revenue_rub": _money(usage_revenue) if usage_revenue is not None and first_payers >= minimum else None,
            "profit_rub": profit,
            "profit_reason": profit_reason,
            "b2b_sales": b2b_status if b2b_status.get("status") == "connected" else {"status": "not_connected", "data": None},
            "coverage_notes": notes,
        },
    }


def read_document(path: Path | str) -> dict[str, Any]:
    return json.loads(Path(path).read_text(encoding="utf-8-sig"), parse_float=Decimal)


def published_report(path: Path | str) -> dict[str, Any]:
    """Читает опубликованный агрегат; MCP никогда не открывает сырую выгрузку."""
    doc = read_document(path)
    if not isinstance(doc, dict) or doc.get("schema") != SCHEMA or not isinstance(doc.get("summary"), dict):
        raise ValueError("unexpected aggregate schema")
    # Повторная проверка, что в опубликованном документе нет явных персональных полей.
    banned = {"email", "phone", "name", "token", "api_key", "client_id", "ym_uid", "ip", "query", "text"}
    def _walk(node: Any) -> None:
        if isinstance(node, dict):
            for key, value in node.items():
                if str(key).lower() in banned:
                    raise ValueError("aggregate contains forbidden personal field")
                _walk(value)
        elif isinstance(node, list):
            for value in node:
                _walk(value)
    _walk(doc)
    return doc
