"""Локальный учёт расходов Wordstat API и правило бюджета владельца.

Правило (2026-12-21):
* не более **500 ₽ собственных (реальных) денег в календарный месяц** (МСК);
* стартовый грант Yandex Cloud **4 000 ₽** можно расходовать до **19.02.2027**
  (конец дня по Москве); сначала расходуется грант, затем реальные деньги.

Стоимость (Yandex Search API на 2026-12-21): `GetTop`/`GetDynamics` — 20 ₽,
`GetRegionsDistribution` — 50 ₽, `GetRegionsTree` — бесплатно. Адаптер вызывает
только `topRequests` (20 ₽).

Лимит защищает от случайного перерасхода: вызов резервирует стоимость до
запроса; успешный запрос списывается, явный отказ API (4xx) освобождает
резерв, неопределённый сетевой результат остаётся в резерве до сверки.
Учёт локальный и считает только Wordstat: если другие сервисы расходуют тот же
грант, остаток нужно сверять в Yandex Cloud Billing.
"""
from __future__ import annotations

import sqlite3
from contextlib import contextmanager
from datetime import date, datetime, time, timezone
from decimal import Decimal, InvalidOperation
from typing import Any, Iterator

from paths import MOSCOW, ensure_state, load_settings, state_dir

DEFAULT_REAL_MONTHLY_LIMIT_RUB = Decimal("500.00")
DEFAULT_GRANT_TOTAL_RUB = Decimal("4000.00")
DEFAULT_GRANT_EXPIRES = "2027-02-19T23:59:59+03:00"

PRICES_RUB = {
    "top_requests": Decimal("20.00"),
    "dynamics": Decimal("20.00"),
    "regions_distribution": Decimal("50.00"),
    "regions_tree": Decimal("0.00"),
}


class WordstatBudgetError(ValueError):
    """Месячный лимит Wordstat или условие бюджета нарушены."""


def _money(value: Decimal) -> str:
    return format(value.quantize(Decimal("0.01")), "f")


def _decimal(value: Any, default: Decimal, field: str) -> Decimal:
    if value in (None, ""):
        return default
    try:
        result = Decimal(str(value))
    except (InvalidOperation, ValueError):
        raise WordstatBudgetError(f"некорректное значение {field}") from None
    if result < 0 or not result.is_finite():
        raise WordstatBudgetError(f"некорректное значение {field}")
    return result


def _policy() -> dict[str, Any]:
    settings = load_settings()
    section = settings.get("wordstat") if isinstance(settings.get("wordstat"), dict) else {}
    grant = section.get("grant") if isinstance(section.get("grant"), dict) else {}
    limit = _decimal(section.get("monthly_real_money_limit_rub"), DEFAULT_REAL_MONTHLY_LIMIT_RUB, "monthly_real_money_limit_rub")
    grant_total = _decimal(grant.get("total_rub"), DEFAULT_GRANT_TOTAL_RUB, "grant.total_rub")
    expires_value = grant.get("expires_at") or DEFAULT_GRANT_EXPIRES
    try:
        expires_at = datetime.fromisoformat(str(expires_value).replace("Z", "+00:00"))
    except ValueError:
        raise WordstatBudgetError("некорректная дата окончания гранта") from None
    if expires_at.tzinfo is None:
        expires_at = expires_at.replace(tzinfo=MOSCOW)
    return {
        "real_monthly_limit_rub": limit,
        "grant_total_rub": grant_total,
        "grant_expires_at": expires_at.astimezone(MOSCOW),
        "window_start": section.get("grant", {}).get("starts_at") if isinstance(section.get("grant"), dict) else None,
    }


def _connect() -> sqlite3.Connection:
    ensure_state()
    db = sqlite3.connect(state_dir() / "wordstat_budget.sqlite3", timeout=15, isolation_level=None)
    db.row_factory = sqlite3.Row
    db.execute("PRAGMA busy_timeout=15000")
    db.execute("PRAGMA journal_mode=WAL")
    db.executescript("""
        CREATE TABLE IF NOT EXISTS wordstat_spend (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            month TEXT NOT NULL,
            operation TEXT NOT NULL,
            amount_rub TEXT NOT NULL,
            grant_rub TEXT NOT NULL DEFAULT '0',
            real_rub TEXT NOT NULL DEFAULT '0',
            status TEXT NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            detail TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS ix_wordstat_spend_month ON wordstat_spend(month, status);
    """)
    columns = {row["name"] for row in db.execute("PRAGMA table_info(wordstat_spend)").fetchall()}
    for column in ("grant_rub", "real_rub"):
        if column not in columns:
            db.execute(f"ALTER TABLE wordstat_spend ADD COLUMN {column} TEXT NOT NULL DEFAULT '0'")
    return db


@contextmanager
def _tx(db: sqlite3.Connection) -> Iterator[sqlite3.Connection]:
    db.execute("BEGIN IMMEDIATE")
    try:
        yield db
    except BaseException:
        db.execute("ROLLBACK")
        raise
    else:
        db.execute("COMMIT")


def _active_rows(db: sqlite3.Connection) -> list[sqlite3.Row]:
    return db.execute(
        "SELECT * FROM wordstat_spend WHERE status IN ('reserved','charged','unknown') ORDER BY id"
    ).fetchall()


def _moment(now: datetime | None) -> datetime:
    moment = now or datetime.now(MOSCOW)
    if moment.tzinfo is None:
        moment = moment.replace(tzinfo=timezone.utc)
    return moment.astimezone(MOSCOW)


def month_key(now: datetime | None = None) -> str:
    return _moment(now).strftime("%Y-%m")


def _now_iso() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _split_cost(db: sqlite3.Connection, cost: Decimal, now: datetime, policy: dict[str, Any]) -> tuple[Decimal, Decimal]:
    """Делит стоимость на грант и собственные деньги с учётом срока гранта."""
    grant_remaining = Decimal("0")
    if now <= policy["grant_expires_at"]:
        grant_used = sum((Decimal(row["grant_rub"]) for row in _active_rows(db)), Decimal("0"))
        grant_remaining = max(Decimal("0"), policy["grant_total_rub"] - grant_used)
    grant_part = min(cost, grant_remaining)
    return grant_part, cost - grant_part


def budget_status(now: datetime | None = None) -> dict[str, Any]:
    moment = _moment(now)
    month = moment.strftime("%Y-%m")
    policy = _policy()
    db = _connect()
    try:
        rows = _active_rows(db)
        grant_used = sum((Decimal(row["grant_rub"]) for row in rows), Decimal("0"))
        real_spent = sum((Decimal(row["real_rub"]) for row in rows if row["month"] == month), Decimal("0"))
        list_spent = sum((Decimal(row["amount_rub"]) for row in rows if row["month"] == month), Decimal("0"))
        grant_active = moment <= policy["grant_expires_at"]
        grant_remaining = max(Decimal("0"), policy["grant_total_rub"] - grant_used) if grant_active else Decimal("0")
        real_remaining = max(Decimal("0"), policy["real_monthly_limit_rub"] - real_spent)
        possible = grant_remaining + real_remaining
        return {
            "month": month,
            "currency": "RUB",
            "monthly_real_limit_rub": _money(policy["real_monthly_limit_rub"]),
            "real_spent_rub": _money(real_spent),
            "real_remaining_rub": _money(real_remaining),
            "month_list_spent_rub": _money(list_spent),
            "grant_total_rub": _money(policy["grant_total_rub"]),
            "grant_used_rub": _money(grant_used),
            "grant_remaining_rub": _money(grant_remaining),
            "grant_expires_at": policy["grant_expires_at"].isoformat(),
            "top_requests_left": int(possible // PRICES_RUB["top_requests"]),
            "note": "лимит 500 ₽/мес собственных денег; сначала расходуется грант 4000 ₽ до 19.02.2027; локальный учёт только Wordstat",
        }
    finally:
        db.close()


def reserve(operation: str, now: datetime | None = None) -> int:
    if operation not in PRICES_RUB:
        raise WordstatBudgetError("неизвестная операция Wordstat")
    moment = _moment(now)
    month = moment.strftime("%Y-%m")
    cost = PRICES_RUB[operation]
    policy = _policy()
    db = _connect()
    try:
        with _tx(db):
            grant_part, real_part = _split_cost(db, cost, moment, policy)
            real_spent = sum(
                (Decimal(row["real_rub"]) for row in _active_rows(db) if row["month"] == month),
                Decimal("0"),
            )
            if real_spent + real_part > policy["real_monthly_limit_rub"]:
                grant_remaining = _split_cost(db, cost, moment, policy)[0]
                raise WordstatBudgetError(
                    f"месячный лимит Wordstat {policy['real_monthly_limit_rub']} ₽ собственных денег исчерпан: "
                    f"потрачено {real_spent} ₽, грант остаток {grant_remaining} ₽; дождитесь следующего месяца"
                )
            timestamp = _now_iso()
            cursor = db.execute(
                "INSERT INTO wordstat_spend(month, operation, amount_rub, grant_rub, real_rub, status, created_at, updated_at)"
                " VALUES(?,?,?,?,?,?,?,?)",
                (
                    month, operation, _money(cost), _money(grant_part), _money(real_part),
                    "reserved", timestamp, timestamp,
                ),
            )
            return int(cursor.lastrowid)
    finally:
        db.close()


def settle(reservation_id: int, status: str, detail: str = "") -> None:
    if status not in ("charged", "released", "unknown"):
        raise WordstatBudgetError("недопустимый статус расхода")
    db = _connect()
    try:
        with _tx(db):
            result = db.execute(
                "UPDATE wordstat_spend SET status=?, updated_at=?, detail=? WHERE id=? AND status='reserved'",
                (status, _now_iso(), detail[:300], reservation_id),
            )
            if result.rowcount != 1:
                raise WordstatBudgetError("резерв Wordstat не найден или уже закрыт")
    finally:
        db.close()


def history(limit: int = 50, now: datetime | None = None) -> list[dict[str, Any]]:
    month = month_key(now)
    db = _connect()
    try:
        rows = db.execute(
            "SELECT * FROM wordstat_spend WHERE month=? ORDER BY id DESC LIMIT ?", (month, limit)
        ).fetchall()
        return [{key: row[key] for key in row.keys()} for row in rows]
    finally:
        db.close()
