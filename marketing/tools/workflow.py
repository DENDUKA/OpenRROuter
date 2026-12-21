"""Общий журнал задач, запусков, отчётов и доставки для Codex и DSH.

Состояние живёт в SQLite вне Git (LOCALAPPDATA/Rawrter/Marketing). Оба клиента
работают с одной карточкой задачи, одной историей запусков и одним статусом
отправки. Для каждого задания и периода хранится один результат; повторный
запуск не создаёт дубль отчёта и не отправляет событие повторно.
"""
from __future__ import annotations

import argparse
import contextlib
import hashlib
import json
import os
import re
import socket
import sqlite3
import urllib.error
import urllib.parse
import urllib.request
from datetime import date, datetime, timedelta, timezone
from pathlib import Path
from typing import Any, Callable, Iterator
from zoneinfo import ZoneInfo

from paths import MOSCOW, ensure_state, state_dir

JOB_RE = re.compile(r"^[a-z0-9_\-]{1,40}$")
PERIOD_RE = re.compile(r"^\d{4}-(0[1-9]|1[0-2])(-(0[1-9]|[12]\d|3[01]))?$")
OWNER_RE = re.compile(r"^[A-Za-z][A-Za-z0-9_\-]{0,40}$")
EMAIL_RE = re.compile(r"\S+@\S+\.\S+")
TOKENISH_RE = re.compile(r"[A-Za-z0-9_\-]{32,}")
REPORT_TYPES = ("health", "daily_summary", "spend_check", "weekly_review", "monthly_economics", "alert")
SEVERITIES = ("info", "warning", "critical")
TASK_STATUSES = ("open", "in_progress", "blocked", "done")
SUM_TYPES = ("direct", "metrika", "sheet", "analytics", "other")


class WorkflowError(ValueError):
    pass


# --------------------------------------------------------------------------- db

def _now() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _moscow_today() -> date:
    return datetime.now(MOSCOW).date()


def _parse_day(value: str | None) -> date:
    if value is None:
        return _moscow_today()
    try:
        return date.fromisoformat(value)
    except ValueError:
        raise WorkflowError("expected YYYY-MM-DD") from None


@contextlib.contextmanager
def _transaction(db: sqlite3.Connection) -> Iterator[sqlite3.Connection]:
    db.execute("BEGIN IMMEDIATE")
    try:
        yield db
    except BaseException:
        db.execute("ROLLBACK")
        raise
    else:
        db.execute("COMMIT")


_SCHEMA = """
CREATE TABLE IF NOT EXISTS tasks (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    title TEXT NOT NULL,
    goal TEXT NOT NULL,
    owner TEXT NOT NULL,
    stage TEXT NOT NULL DEFAULT 'intake',
    status TEXT NOT NULL DEFAULT 'open',
    version INTEGER NOT NULL DEFAULT 1,
    expected_decision TEXT NOT NULL DEFAULT '',
    artifacts TEXT NOT NULL DEFAULT '[]',
    decisions TEXT NOT NULL DEFAULT '[]',
    next_step TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS task_history (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    task_id INTEGER NOT NULL,
    version INTEGER NOT NULL,
    at TEXT NOT NULL,
    actor TEXT NOT NULL,
    action TEXT NOT NULL,
    payload TEXT NOT NULL DEFAULT '{}'
);
CREATE TABLE IF NOT EXISTS journal (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    at TEXT NOT NULL,
    actor TEXT NOT NULL,
    kind TEXT NOT NULL,
    task_id INTEGER NULL,
    message TEXT NOT NULL,
    refs TEXT NOT NULL DEFAULT '{}'
);
CREATE TABLE IF NOT EXISTS runs (
    job TEXT NOT NULL,
    period TEXT NOT NULL,
    status TEXT NOT NULL,
    attempts INTEGER NOT NULL DEFAULT 0,
    started_at TEXT NULL,
    finished_at TEXT NULL,
    lease_until TEXT NULL,
    report_path TEXT NULL,
    sha256 TEXT NULL,
    summary TEXT NULL,
    error TEXT NULL,
    late INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (job, period)
);
CREATE TABLE IF NOT EXISTS sends (
    event_id TEXT PRIMARY KEY,
    kind TEXT NOT NULL,
    period TEXT NOT NULL,
    status TEXT NOT NULL,
    attempts INTEGER NOT NULL DEFAULT 0,
    first_at TEXT NOT NULL,
    last_at TEXT NOT NULL,
    summary_sha256 TEXT NULL,
    detail TEXT NULL
);
"""


def _connect() -> sqlite3.Connection:
    state = ensure_state()
    db = sqlite3.connect(state / "workflow.sqlite3", timeout=15, isolation_level=None)
    db.row_factory = sqlite3.Row
    db.execute("PRAGMA busy_timeout=15000")
    db.execute("PRAGMA journal_mode=WAL")
    db.executescript(_SCHEMA)
    return db


def _init_state() -> None:
    ensure_state()


# ----------------------------------------------------------------------- helpers

def _atomic_write(path: Path, payload: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(path)


def _sha256_file(path: Path) -> str | None:
    try:
        return hashlib.sha256(path.read_bytes()).hexdigest()
    except OSError:
        return None


def _row(row: sqlite3.Row) -> dict[str, Any]:
    return {key: row[key] for key in row.keys()}


def _validate_actor(actor: str) -> str:
    if not isinstance(actor, str) or not OWNER_RE.match(actor):
        raise WorkflowError("invalid actor name")
    return actor


# ------------------------------------------------------------------------- tasks

def create_task(
    title: str,
    goal: str,
    owner: str = "unassigned",
    stage: str = "intake",
    expected_decision: str = "",
    actor: str = "captain",
) -> dict[str, Any]:
    if not isinstance(title, str) or not title.strip() or len(title) > 200:
        raise WorkflowError("title is required (<=200)")
    if not isinstance(goal, str) or not goal.strip() or len(goal) > 4000:
        raise WorkflowError("goal is required (<=4000)")
    _validate_actor(owner)
    _validate_actor(actor)
    if not OWNER_RE.match(stage):
        raise WorkflowError("invalid stage")
    now = _now()
    db = _connect()
    try:
        with _transaction(db):
            cursor = db.execute(
                "INSERT INTO tasks(title, goal, owner, stage, status, version, expected_decision, created_at, updated_at)"
                " VALUES(?,?,?,?,?,?,?,?,?)",
                (title.strip(), goal.strip(), owner, stage, "open", 1, expected_decision.strip(), now, now),
            )
            task_id = cursor.lastrowid
            db.execute(
                "INSERT INTO task_history(task_id, version, at, actor, action, payload) VALUES(?,?,?,?,?,?)",
                (task_id, 1, now, actor, "created", json.dumps({"owner": owner, "stage": stage}, ensure_ascii=False)),
            )
        return get_task(task_id)
    finally:
        db.close()


def _task_from_row(row: sqlite3.Row) -> dict[str, Any]:
    task = _row(row)
    task["artifacts"] = json.loads(task["artifacts"] or "[]")
    task["decisions"] = json.loads(task["decisions"] or "[]")
    return task


def get_task(task_id: int) -> dict[str, Any]:
    db = _connect()
    try:
        row = db.execute("SELECT * FROM tasks WHERE id=?", (task_id,)).fetchone()
        if row is None:
            raise WorkflowError("task not found")
        task = _task_from_row(row)
        history = db.execute(
            "SELECT version, at, actor, action, payload FROM task_history WHERE task_id=? ORDER BY id", (task_id,)
        ).fetchall()
        task["history"] = [_row(item) for item in history]
        return task
    finally:
        db.close()


def list_tasks(owner: str | None = None, status: str | None = None, limit: int = 100) -> list[dict[str, Any]]:
    db = _connect()
    try:
        query = "SELECT * FROM tasks"
        conditions: list[str] = []
        params: list[Any] = []
        if owner:
            conditions.append("owner=?")
            params.append(owner)
        if status:
            conditions.append("status=?")
            params.append(status)
        if conditions:
            query += " WHERE " + " AND ".join(conditions)
        query += " ORDER BY id DESC LIMIT ?"
        params.append(max(1, min(limit, 500)))
        return [_task_from_row(row) for row in db.execute(query, params).fetchall()]
    finally:
        db.close()


def update_task(
    task_id: int,
    version: int,
    actor: str,
    *,
    stage: str | None = None,
    status: str | None = None,
    next_step: str | None = None,
    expected_decision: str | None = None,
    add_artifact: str | None = None,
    decision: str | None = None,
) -> dict[str, Any]:
    _validate_actor(actor)
    if status is not None and status not in TASK_STATUSES:
        raise WorkflowError("invalid task status")
    now = _now()
    db = _connect()
    try:
        with _transaction(db):
            row = db.execute("SELECT * FROM tasks WHERE id=?", (task_id,)).fetchone()
            if row is None:
                raise WorkflowError("task not found")
            if row["owner"] != actor:
                raise WorkflowError(f"task is owned by {row['owner']}; transfer it first")
            if row["version"] != version:
                raise WorkflowError("task version is stale; read the task again")
            artifacts = json.loads(row["artifacts"] or "[]")
            decisions = json.loads(row["decisions"] or "[]")
            if add_artifact:
                artifacts.append(add_artifact)
            if decision:
                decisions.append({"at": now, "actor": actor, "text": decision})
            changes = {
                "stage": row["stage"] if stage is None else stage,
                "status": row["status"] if status is None else status,
                "next_step": row["next_step"] if next_step is None else next_step,
                "expected_decision": row["expected_decision"] if expected_decision is None else expected_decision,
                "artifacts": json.dumps(artifacts, ensure_ascii=False),
                "decisions": json.dumps(decisions, ensure_ascii=False),
            }
            result = db.execute(
                "UPDATE tasks SET stage=?, status=?, next_step=?, expected_decision=?, artifacts=?, decisions=?,"
                " version=version+1, updated_at=? WHERE id=? AND version=? AND owner=?",
                (
                    changes["stage"], changes["status"], changes["next_step"], changes["expected_decision"],
                    changes["artifacts"], changes["decisions"], now, task_id, version, actor,
                ),
            )
            if result.rowcount != 1:
                raise WorkflowError("task changed concurrently; read it again")
            db.execute(
                "INSERT INTO task_history(task_id, version, at, actor, action, payload) VALUES(?,?,?,?,?,?)",
                (
                    task_id, version + 1, now, actor, "updated",
                    json.dumps({
                        "stage": changes["stage"], "status": changes["status"],
                        "next_step": changes["next_step"], "expected_decision": changes["expected_decision"],
                    }, ensure_ascii=False),
                ),
            )
        return get_task(task_id)
    finally:
        db.close()


def transfer_task(
    task_id: int,
    version: int,
    from_owner: str,
    to_owner: str,
    note: str,
    actor: str | None = None,
) -> dict[str, Any]:
    _validate_actor(from_owner)
    _validate_actor(to_owner)
    actor = actor or from_owner
    _validate_actor(actor)
    if from_owner == to_owner:
        raise WorkflowError("source and target owner must differ")
    if not isinstance(note, str) or not note.strip():
        raise WorkflowError("transfer note is required")
    now = _now()
    db = _connect()
    try:
        with _transaction(db):
            row = db.execute("SELECT * FROM tasks WHERE id=?", (task_id,)).fetchone()
            if row is None:
                raise WorkflowError("task not found")
            if row["owner"] != from_owner:
                raise WorkflowError(f"task is owned by {row['owner']}")
            if row["version"] != version:
                raise WorkflowError("task version is stale; read the task again")
            if actor not in (from_owner, "captain"):
                raise WorkflowError("only the current owner or captain can transfer the task")
            decisions = json.loads(row["decisions"] or "[]")
            decisions.append({"at": now, "actor": actor, "text": f"передано {from_owner} -> {to_owner}: {note.strip()}"})
            result = db.execute(
                "UPDATE tasks SET owner=?, version=version+1, decisions=?, updated_at=? WHERE id=? AND version=? AND owner=?",
                (to_owner, json.dumps(decisions, ensure_ascii=False), now, task_id, version, from_owner),
            )
            if result.rowcount != 1:
                raise WorkflowError("task changed concurrently; read it again")
            db.execute(
                "INSERT INTO task_history(task_id, version, at, actor, action, payload) VALUES(?,?,?,?,?,?)",
                (task_id, version + 1, now, actor, "transferred", json.dumps({"from": from_owner, "to": to_owner, "note": note.strip()}, ensure_ascii=False)),
            )
        return get_task(task_id)
    finally:
        db.close()


# ----------------------------------------------------------------------- journal

def append_journal(
    actor: str,
    kind: str,
    message: str,
    task_id: int | None = None,
    refs: dict[str, Any] | None = None,
) -> int:
    _validate_actor(actor)
    if not isinstance(kind, str) or not kind.strip() or len(kind) > 40:
        raise WorkflowError("invalid journal kind")
    if not isinstance(message, str) or not message.strip() or len(message) > 8000:
        raise WorkflowError("journal message is required (<=8000)")
    db = _connect()
    try:
        cursor = db.execute(
            "INSERT INTO journal(at, actor, kind, task_id, message, refs) VALUES(?,?,?,?,?,?)",
            (_now(), actor, kind, task_id, message.strip(), json.dumps(refs or {}, ensure_ascii=False)),
        )
        return cursor.lastrowid
    finally:
        db.close()


def list_journal(limit: int = 50, task_id: int | None = None) -> list[dict[str, Any]]:
    db = _connect()
    try:
        if task_id is not None:
            rows = db.execute("SELECT * FROM journal WHERE task_id=? ORDER BY id DESC LIMIT ?", (task_id, limit)).fetchall()
        else:
            rows = db.execute("SELECT * FROM journal ORDER BY id DESC LIMIT ?", (limit,)).fetchall()
        result = []
        for row in rows:
            item = _row(row)
            item["refs"] = json.loads(item["refs"] or "{}")
            result.append(item)
        return result
    finally:
        db.close()


# -------------------------------------------------------------------------- runs

def report_path(job: str, period: str) -> Path:
    if not JOB_RE.match(job):
        raise WorkflowError("invalid job name")
    if not re.match(r"^\d{4}-(0[1-9]|1[0-2])(-(0[1-9]|[12]\d|3[01]))?$", period):
        raise WorkflowError("invalid period")
    return state_dir() / "reports" / period / f"{job}.json"


def read_report(job: str, period: str) -> dict[str, Any]:
    path = report_path(job, period)
    if not path.exists():
        raise WorkflowError("report not found")
    return json.loads(path.read_text(encoding="utf-8"))


def job_claim(job: str, period: str, lease_seconds: int = 1800) -> dict[str, Any]:
    if not JOB_RE.match(job) or not PERIOD_RE.match(period):
        raise WorkflowError("invalid job or period")
    now_dt = datetime.now(timezone.utc)
    now = now_dt.strftime("%Y-%m-%dT%H:%M:%SZ")
    lease = (now_dt + timedelta(seconds=lease_seconds)).strftime("%Y-%m-%dT%H:%M:%SZ")
    db = _connect()
    try:
        with _transaction(db):
            row = db.execute("SELECT * FROM runs WHERE job=? AND period=?", (job, period)).fetchone()
            if row is not None:
                if row["status"] in ("succeeded", "partial"):
                    return {"state": "done", "run": _row(row)}
                if row["status"] == "running" and row["lease_until"] and row["lease_until"] > now:
                    return {"state": "busy", "run": _row(row)}
                db.execute(
                    "UPDATE runs SET status='running', attempts=attempts+1, started_at=?, finished_at=NULL,"
                    " lease_until=?, error=NULL WHERE job=? AND period=?",
                    (now, lease, job, period),
                )
            else:
                db.execute(
                    "INSERT INTO runs(job, period, status, attempts, started_at, lease_until) VALUES(?,?,?,?,?,?)",
                    (job, period, "running", 1, now, lease),
                )
            row = db.execute("SELECT * FROM runs WHERE job=? AND period=?", (job, period)).fetchone()
            return {"state": "claimed", "run": _row(row)}
    finally:
        db.close()


def job_complete(
    job: str,
    period: str,
    status: str,
    report_path_value: str | None = None,
    summary: str | None = None,
    error: str | None = None,
) -> dict[str, Any]:
    if status not in ("succeeded", "partial", "failed"):
        raise WorkflowError("invalid run status")
    now = _now()
    sha = _sha256_file(Path(report_path_value)) if report_path_value else None
    db = _connect()
    try:
        with _transaction(db):
            result = db.execute(
                "UPDATE runs SET status=?, finished_at=?, lease_until=NULL, report_path=?, sha256=?, summary=?, error=?"
                " WHERE job=? AND period=? AND status='running'",
                (status, now, report_path_value, sha, summary, error, job, period),
            )
            if result.rowcount != 1:
                raise WorkflowError("run is not in progress")
            row = db.execute("SELECT * FROM runs WHERE job=? AND period=?", (job, period)).fetchone()
            return _row(row)
    finally:
        db.close()


def job_fail(job: str, period: str, error: str) -> dict[str, Any]:
    return job_complete(job, period, "failed", error=error[:1000])


def missing_days(job: str, today: date, lookback_days: int = 14) -> list[str]:
    start = today - timedelta(days=max(1, lookback_days))
    db = _connect()
    try:
        rows = db.execute(
            "SELECT period FROM runs WHERE job=? AND status IN ('succeeded','partial')", (job,)
        ).fetchall()
    finally:
        db.close()
    done = {row["period"] for row in rows}
    result = []
    cursor = start
    while cursor < today:
        value = cursor.isoformat()
        if value not in done:
            result.append(value)
        cursor += timedelta(days=1)
    return result


def record_missed_day(job: str, day: str, note: str = "no monitoring recorded for this day") -> Path:
    claim = job_claim(job, day)
    if claim["state"] == "done":
        return Path(claim["run"]["report_path"]) if claim["run"]["report_path"] else report_path(job, day)
    if claim["state"] == "busy":
        return report_path(job, day)
    payload = {
        "schema": "rawrter.marketing.missed.v1",
        "job": job,
        "period": day,
        "late": True,
        "coverage": note,
        "sources": [],
        "note": "ПК был выключен или задание не запускалось; это не нулевые показатели",
    }
    path = report_path(job, day)
    _atomic_write(path, payload)
    job_complete(job, day, "succeeded", str(path), summary="missed run recorded", error=None)
    return path


# ------------------------------------------------------------------------- sends

def _validate_summary(summary: str) -> str:
    if not isinstance(summary, str) or not summary.strip():
        raise WorkflowError("summary is required")
    if len(summary) > 800:
        raise WorkflowError("summary is too long (<=800)")
    if EMAIL_RE.search(summary):
        raise WorkflowError("summary must not contain email addresses")
    if TOKENISH_RE.search(summary):
        raise WorkflowError("summary must not contain token-like strings")
    if any(ord(ch) < 32 and ch not in "\n" for ch in summary):
        raise WorkflowError("summary contains control characters")
    return summary.strip()


def send_event(
    report_type: str,
    period: str,
    summary: str,
    severity: str = "info",
    *,
    sender: Callable[[dict[str, Any]], str] | None = None,
    url: str | None = None,
    token: str | None = None,
) -> dict[str, Any]:
    if report_type not in REPORT_TYPES:
        raise WorkflowError("invalid report type")
    if severity not in SEVERITIES:
        raise WorkflowError("invalid severity")
    if not re.match(r"^\d{4}-(0[1-9]|1[0-2])(-(0[1-9]|[12]\d|3[01]))?$", period):
        raise WorkflowError("invalid period")
    summary = _validate_summary(summary)
    event_id = f"marketing:{report_type}:{period}"
    if len(event_id) > 64:
        raise WorkflowError("event id too long")
    now = _now()
    db = _connect()
    try:
        with _transaction(db):
            row = db.execute("SELECT * FROM sends WHERE event_id=?", (event_id,)).fetchone()
            if row is not None:
                if row["status"] == "sent":
                    return {"status": "duplicate", "event_id": event_id, "detail": "already sent for this period"}
                if row["status"] == "pending":
                    db.execute("UPDATE sends SET status='unknown', last_at=?, detail=? WHERE event_id=?",
                               (now, "previous attempt interrupted; reconcile before retry", event_id))
                    return {"status": "needs_reconcile", "event_id": event_id,
                            "detail": "previous attempt unknown; do not resend blindly"}
                if row["status"] == "unknown":
                    return {"status": "needs_reconcile", "event_id": event_id,
                            "detail": "delivery result unknown; reconcile before retry"}
                db.execute(
                    "UPDATE sends SET status='pending', attempts=attempts+1, last_at=?, detail=NULL WHERE event_id=?",
                    (now, event_id),
                )
            else:
                db.execute(
                    "INSERT INTO sends(event_id, kind, period, status, attempts, first_at, last_at, summary_sha256)"
                    " VALUES(?,?,?,?,?,?,?,?)",
                    (event_id, report_type, period, "pending", 1, now, now,
                     hashlib.sha256(summary.encode("utf-8")).hexdigest()),
                )

        event = {
            "id": event_id,
            "type": "marketing_report",
            "occurredAt": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "payload": {
                "reportType": report_type,
                "period": period,
                "summary": summary,
                "severity": severity,
            },
        }
        if sender is not None:
            try:
                outcome = sender(event)
            except Exception as error:  # noqa: BLE001
                outcome = "unknown" if not isinstance(error, (ConnectionRefusedError, socket.gaierror)) else "failed"
            detail = "simulated transport"
        else:
            target_url = url or (os.getenv("ORR_MARKETING_BOT_URL", "").rstrip("/") + "/v1/events/marketing-report")
            target_token = token or os.getenv("ORR_MARKETING_BOT_INBOUND_TOKEN", "")
            if not url and not os.getenv("ORR_MARKETING_BOT_URL"):
                outcome, detail = "failed", "not_configured"
            elif not target_token:
                outcome, detail = "failed", "not_configured"
            else:
                outcome, detail = _http_send(target_url, target_token, event)
        if outcome not in ("sent", "failed", "unknown"):
            outcome, detail = "unknown", "invalid transport outcome"
        with _transaction(db):
            db.execute(
                "UPDATE sends SET status=?, last_at=?, detail=? WHERE event_id=?",
                (outcome, _now(), detail, event_id),
            )
        return {"status": outcome, "event_id": event_id, "detail": detail}
    finally:
        db.close()


def _http_send(url: str, token: str, event: dict[str, Any]) -> tuple[str, str]:
    body = json.dumps(event, ensure_ascii=False).encode("utf-8")
    request = urllib.request.Request(
        url,
        data=body,
        method="POST",
        headers={
            "Authorization": f"Bearer {token}",
            "Content-Type": "application/json",
            "Accept": "application/json",
        },
    )
    try:
        with urllib.request.urlopen(request, timeout=20) as response:
            status = response.status
    except urllib.error.HTTPError as error:
        status = error.code
    except urllib.error.URLError as error:
        reason = error.reason
        if isinstance(reason, (ConnectionRefusedError, socket.gaierror)):
            return "failed", "connect_refused"
        if isinstance(reason, TimeoutError) or "timed out" in str(reason).lower():
            return "unknown", "timeout"
        return "unknown", "network_error"
    except TimeoutError:
        return "unknown", "timeout"
    if status in (200, 202):
        return "sent", f"http_{status}"
    if status in (400, 401, 403, 404, 405, 413, 429, 503):
        return "failed", f"http_{status}"
    return "unknown", f"http_{status}"


def reconcile_send(event_id: str, outcome: str, note: str = "") -> dict[str, Any]:
    if outcome not in ("sent", "failed"):
        raise WorkflowError("reconcile outcome must be sent or failed")
    db = _connect()
    try:
        with _transaction(db):
            row = db.execute("SELECT * FROM sends WHERE event_id=?", (event_id,)).fetchone()
            if row is None:
                raise WorkflowError("send not found")
            if row["status"] != "unknown":
                raise WorkflowError("only unknown delivery can be reconciled")
            db.execute("UPDATE sends SET status=?, last_at=?, detail=? WHERE event_id=?",
                       (outcome, _now(), f"reconciled: {note}".strip()[:300], event_id))
            return _row(db.execute("SELECT * FROM sends WHERE event_id=?", (event_id,)).fetchone())
    finally:
        db.close()


def list_sends(limit: int = 50) -> list[dict[str, Any]]:
    db = _connect()
    try:
        return [_row(row) for row in db.execute("SELECT * FROM sends ORDER BY last_at DESC LIMIT ?", (limit,)).fetchall()]
    finally:
        db.close()


# ------------------------------------------------------------------------ health

def _summary_text(day: str, sources: list[dict[str, Any]], backfill: list[str]) -> str:
    parts = []
    for item in sources:
        status = item.get("status", "unknown")
        short = {"ok": "ok", "unavailable": "недоступен", "not_configured": "не настроен", "skipped": "пропущено"}.get(status, status)
        parts.append(f"{item.get('source')}: {short}")
    text = f"Проверка источников {day}: " + "; ".join(parts)
    if backfill:
        text += f". Пропущены дни без контроля: {', '.join(backfill)}"
    return text[:800]


def run_health(
    day: str | None = None,
    *,
    probe_fn: Callable[[], dict[str, Any]] | None = None,
    sender: Callable[[dict[str, Any]], str] | None = None,
    send_enabled: bool | None = None,
    backfill_days: int | None = None,
) -> dict[str, Any]:
    current = _parse_day(day)
    period = current.isoformat()
    claim = job_claim("health", period)
    if claim["state"] == "done":
        run = claim["run"]
        return {"status": "already_done", "report": run.get("report_path"), "run": run}
    if claim["state"] == "busy":
        return {"status": "busy", "run": claim["run"]}

    if backfill_days is None:
        try:
            backfill_days = int(os.getenv("ORR_MARKETING_BACKFILL_DAYS", "14"))
        except ValueError:
            backfill_days = 14
    missing = missing_days("health", current, backfill_days)
    backfilled: list[str] = []
    for missed in missing:
        record_missed_day("health", missed)
        backfilled.append(missed)

    try:
        if probe_fn is None:
            from probe import check_all
            probe_result = check_all()
        else:
            probe_result = probe_fn()
        sources = probe_result.get("sources", []) if isinstance(probe_result, dict) else []
        overall = "ok" if all(item.get("status") in ("ok", "not_configured", "skipped") for item in sources) and sources else "degraded"
        if any(item.get("status") == "unavailable" for item in sources):
            overall = "degraded"
        versions_info: dict[str, Any] = {}
        try:
            from versions import snapshot as version_snapshot
            snapshot_data = version_snapshot()
            versions_info = {
                "python": snapshot_data.get("python"),
                "node": snapshot_data.get("node"),
                "codex_cli": snapshot_data.get("codex_cli"),
                "git_commit": snapshot_data.get("git_commit"),
                "credentials_present": snapshot_data.get("credentials_present"),
            }
        except Exception as error:  # noqa: BLE001
            versions_info = {"error": type(error).__name__}
        report: dict[str, Any] = {
            "schema": "rawrter.marketing.health.v1",
            "job": "health",
            "period": period,
            "generated_at": _now(),
            "overall": overall,
            "sources": sources,
            "backfill": {
                "missing_days": backfilled,
                "note": "пропущенные дни отмечены как период без контроля; их показатели не равны нулю",
            },
            "versions": versions_info,
        }
        if send_enabled is None:
            send_enabled = os.getenv("ORR_MARKETING_SEND_ENABLED", "0") == "1"
        if send_enabled:
            summary = _summary_text(period, sources, backfilled)
            severity = "info" if overall == "ok" else "warning"
            report["send"] = send_event("health", period, summary, severity, sender=sender)
        else:
            report["send"] = {"status": "disabled", "detail": "ORR_MARKETING_SEND_ENABLED!=1"}
        path = report_path("health", period)
        _atomic_write(path, report)
        run = job_complete("health", period, "succeeded", str(path), summary=f"health {overall}", error=None)
        return {"status": "ok", "report": str(path), "run": run, "data": report}
    except Exception as error:  # noqa: BLE001
        job_fail("health", period, f"{type(error).__name__}: {error}")
        raise


# ------------------------------------------------------------------------- CLI

def _cmd_health(args: argparse.Namespace) -> int:
    if args.backfill:
        current = _parse_day(args.date)
        for missed in missing_days("health", current, args.backfill):
            record_missed_day("health", missed)
        print(json.dumps({"backfilled": missing_days("health", current, args.backfill)}, ensure_ascii=False))
        return 0
    result = run_health(args.date)
    print(json.dumps(result, ensure_ascii=False, indent=2, default=str))
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Журнал задач и запусков маркетинга Rawrter")
    sub = parser.add_subparsers(dest="action", required=True)

    health = sub.add_parser("health")
    health.add_argument("--date")
    health.add_argument("--backfill", type=int)

    task_create = sub.add_parser("task-create")
    task_create.add_argument("--title", required=True)
    task_create.add_argument("--goal", required=True)
    task_create.add_argument("--owner", default="unassigned")
    task_create.add_argument("--stage", default="intake")
    task_create.add_argument("--expected-decision", default="")
    task_create.add_argument("--actor", default="captain")

    task_list = sub.add_parser("task-list")
    task_list.add_argument("--owner")
    task_list.add_argument("--status")

    task_show = sub.add_parser("task-show")
    task_show.add_argument("--id", type=int, required=True)

    task_update = sub.add_parser("task-update")
    task_update.add_argument("--id", type=int, required=True)
    task_update.add_argument("--version", type=int, required=True)
    task_update.add_argument("--actor", required=True)
    task_update.add_argument("--stage")
    task_update.add_argument("--status")
    task_update.add_argument("--next-step")
    task_update.add_argument("--expected-decision")
    task_update.add_argument("--add-artifact")
    task_update.add_argument("--decision")

    task_transfer = sub.add_parser("task-transfer")
    task_transfer.add_argument("--id", type=int, required=True)
    task_transfer.add_argument("--version", type=int, required=True)
    task_transfer.add_argument("--from", dest="from_owner", required=True)
    task_transfer.add_argument("--to", dest="to_owner", required=True)
    task_transfer.add_argument("--note", required=True)

    journal = sub.add_parser("journal")
    journal.add_argument("--actor", required=True)
    journal.add_argument("--kind", required=True)
    journal.add_argument("--message", required=True)
    journal.add_argument("--task-id", type=int)

    journal_list = sub.add_parser("journal-list")
    journal_list.add_argument("--limit", type=int, default=30)
    journal_list.add_argument("--task-id", type=int)

    send = sub.add_parser("send")
    send.add_argument("--report-type", required=True)
    send.add_argument("--period", required=True)
    send.add_argument("--summary", required=True)
    send.add_argument("--severity", default="info")

    reconcile = sub.add_parser("reconcile-send")
    reconcile.add_argument("--event-id", required=True)
    reconcile.add_argument("--outcome", choices=("sent", "failed"), required=True)
    reconcile.add_argument("--note", default="")

    sends = sub.add_parser("sends")
    sends.add_argument("--limit", type=int, default=30)

    report = sub.add_parser("report")
    report.add_argument("--job", required=True)
    report.add_argument("--period", required=True)

    args = parser.parse_args()
    try:
        if args.action == "health":
            return _cmd_health(args)
        if args.action == "task-create":
            print(json.dumps(create_task(args.title, args.goal, args.owner, args.stage, args.expected_decision, args.actor), ensure_ascii=False, indent=2))
        elif args.action == "task-list":
            print(json.dumps(list_tasks(args.owner, args.status), ensure_ascii=False, indent=2))
        elif args.action == "task-show":
            print(json.dumps(get_task(args.id), ensure_ascii=False, indent=2))
        elif args.action == "task-update":
            print(json.dumps(update_task(
                args.id, args.version, args.actor, stage=args.stage, status=args.status,
                next_step=args.next_step, expected_decision=args.expected_decision,
                add_artifact=args.add_artifact, decision=args.decision,
            ), ensure_ascii=False, indent=2))
        elif args.action == "task-transfer":
            print(json.dumps(transfer_task(args.id, args.version, args.from_owner, args.to_owner, args.note), ensure_ascii=False, indent=2))
        elif args.action == "journal":
            print(append_journal(args.actor, args.kind, args.message, args.task_id))
        elif args.action == "journal-list":
            print(json.dumps(list_journal(args.limit, args.task_id), ensure_ascii=False, indent=2))
        elif args.action == "send":
            print(json.dumps(send_event(args.report_type, args.period, args.summary, args.severity), ensure_ascii=False, indent=2))
        elif args.action == "reconcile-send":
            print(json.dumps(reconcile_send(args.event_id, args.outcome, args.note), ensure_ascii=False, indent=2))
        elif args.action == "sends":
            print(json.dumps(list_sends(args.limit), ensure_ascii=False, indent=2))
        elif args.action == "report":
            print(json.dumps(read_report(args.job, args.period), ensure_ascii=False, indent=2))
        return 0
    except (WorkflowError, OSError, sqlite3.Error) as error:
        print(f"Ошибка: {type(error).__name__}: {error}")
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
