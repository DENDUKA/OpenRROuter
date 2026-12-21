"""Черновики, одноразовые согласования и проверка изменений вне модели.

MCP-сервер умеет только читать и готовить локальные черновики/запросы.
Согласование выполняет отдельный владелец через локальный CLI: разрешение
подписано ключом вне модели и привязано к хешу конкретной версии изменения.
В рабочем Директе на первом этапе выполнение изменений запрещено полностью.
"""
from __future__ import annotations

import argparse
import hashlib
import hmac
import json
import os
import re
import secrets
import sqlite3
import uuid
from contextlib import contextmanager
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any, Callable, Iterator

from paths import CABINET, ensure_state, state_dir

OBJECT_TYPES = {"campaign", "ad_group", "ad", "keyword", "retargeting_segment"}
ACTIONS = {"create", "update_budget", "update_bid", "pause", "resume", "update_text"}
ID_RE = re.compile(r"^[A-Za-z0-9_\-]{1,64}$")
KEY_ENV = "ORR_MARKETING_APPROVAL_KEY"


class ApprovalError(ValueError):
    pass


def _now() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _future(value: str) -> bool:
    try:
        moment = datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return False
    if moment.tzinfo is None:
        moment = moment.replace(tzinfo=timezone.utc)
    return moment > datetime.now(timezone.utc)


def _connect() -> sqlite3.Connection:
    state = ensure_state()
    db = sqlite3.connect(state / "approvals.sqlite3", timeout=15, isolation_level=None)
    db.row_factory = sqlite3.Row
    db.execute("PRAGMA busy_timeout=15000")
    db.execute("PRAGMA journal_mode=WAL")
    db.executescript("""
        CREATE TABLE IF NOT EXISTS changes (
            id TEXT PRIMARY KEY,
            cabinet TEXT NOT NULL,
            object_type TEXT NOT NULL,
            object_id TEXT NOT NULL,
            action TEXT NOT NULL,
            old_params TEXT NOT NULL DEFAULT '{}',
            new_params TEXT NOT NULL,
            limit_rub TEXT NOT NULL DEFAULT '0',
            expires_at TEXT NOT NULL,
            seq INTEGER NOT NULL DEFAULT 1,
            version_hash TEXT NOT NULL,
            status TEXT NOT NULL DEFAULT 'pending',
            created_at TEXT NOT NULL,
            created_by TEXT NOT NULL,
            note TEXT NOT NULL DEFAULT ''
        );
        CREATE TABLE IF NOT EXISTS approvals (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            change_id TEXT NOT NULL,
            version_hash TEXT NOT NULL,
            reviewer TEXT NOT NULL,
            approved_at TEXT NOT NULL,
            expires_at TEXT NOT NULL,
            token TEXT NOT NULL,
            note TEXT NOT NULL DEFAULT '',
            used_at TEXT NULL,
            revoked_at TEXT NULL
        );
        CREATE TABLE IF NOT EXISTS change_events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            change_id TEXT NOT NULL,
            at TEXT NOT NULL,
            actor TEXT NOT NULL,
            kind TEXT NOT NULL,
            detail TEXT NOT NULL DEFAULT '{}'
        );
    """)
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


def _row(row: sqlite3.Row) -> dict[str, Any]:
    result = {key: row[key] for key in row.keys()}
    for field in ("old_params", "new_params"):
        if field in result:
            result[field] = json.loads(result[field] or "{}")
    return result


def _canonical(payload: dict[str, Any]) -> str:
    return json.dumps(payload, ensure_ascii=False, sort_keys=True, separators=(",", ":"))


def _version_hash(change: dict[str, Any]) -> str:
    payload = {
        "cabinet": change["cabinet"],
        "object_type": change["object_type"],
        "object_id": change["object_id"],
        "action": change["action"],
        "old_params": change["old_params"],
        "new_params": change["new_params"],
        "limit_rub": str(change["limit_rub"]),
        "expires_at": change["expires_at"],
        "seq": change["seq"],
    }
    return hashlib.sha256(_canonical(payload).encode("utf-8")).hexdigest()


def propose_change(
    *,
    object_type: str,
    object_id: str,
    action: str,
    new_params: dict[str, Any],
    old_params: dict[str, Any] | None = None,
    limit_rub: str | int | float = "0",
    expires_at: str | None = None,
    created_by: str = "agent",
    cabinet: str = CABINET,
    note: str = "",
) -> dict[str, Any]:
    if cabinet != CABINET:
        raise ApprovalError("кабинет не совпадает с закреплённым")
    if object_type not in OBJECT_TYPES:
        raise ApprovalError("недопустимый тип объекта")
    if action not in ACTIONS:
        raise ApprovalError("недопустимое действие")
    if not isinstance(object_id, str) or not ID_RE.match(object_id):
        raise ApprovalError("нужен корректный идентификатор объекта")
    if not isinstance(new_params, dict) or not new_params:
        raise ApprovalError("нужны новые параметры")
    if expires_at is None:
        expires_at = (datetime.now(timezone.utc) + timedelta(days=1)).strftime("%Y-%m-%dT%H:%M:%SZ")
    if not _future(expires_at):
        raise ApprovalError("срок согласования должен быть в будущем")
    try:
        limit = float(str(limit_rub))
    except ValueError:
        raise ApprovalError("некорректный лимит") from None
    if limit < 0:
        raise ApprovalError("лимит не может быть отрицательным")
    change_id = "chg_" + uuid.uuid4().hex[:16]
    change = {
        "id": change_id,
        "cabinet": cabinet,
        "object_type": object_type,
        "object_id": object_id,
        "action": action,
        "old_params": old_params or {},
        "new_params": new_params,
        "limit_rub": f"{limit:.2f}",
        "expires_at": expires_at,
        "seq": 1,
        "created_at": _now(),
        "created_by": created_by,
        "note": note,
    }
    change["version_hash"] = _version_hash(change)
    db = _connect()
    try:
        with _tx(db):
            if db.execute("SELECT 1 FROM changes WHERE object_type=? AND object_id=? AND status IN ('pending','approved','uncertain')",
                          (object_type, object_id)).fetchone():
                raise ApprovalError("для объекта уже есть незавершённое изменение")
            db.execute(
                "INSERT INTO changes(id, cabinet, object_type, object_id, action, old_params, new_params, limit_rub,"
                " expires_at, seq, version_hash, status, created_at, created_by, note)"
                " VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
                (
                    change["id"], cabinet, object_type, object_id, action,
                    json.dumps(change["old_params"], ensure_ascii=False),
                    json.dumps(change["new_params"], ensure_ascii=False),
                    change["limit_rub"], expires_at, 1, change["version_hash"], "pending",
                    change["created_at"], created_by, note,
                ),
            )
            db.execute(
                "INSERT INTO change_events(change_id, at, actor, kind, detail) VALUES(?,?,?,?,?)",
                (change_id, _now(), created_by, "proposed", "{}"),
            )
        return get_change(change_id)
    finally:
        db.close()


def get_change(change_id: str) -> dict[str, Any]:
    db = _connect()
    try:
        row = db.execute("SELECT * FROM changes WHERE id=?", (change_id,)).fetchone()
        if row is None:
            raise ApprovalError("изменение не найдено")
        change = _row(row)
        approvals = db.execute(
            "SELECT id, version_hash, reviewer, approved_at, expires_at, used_at, revoked_at, note FROM approvals"
            " WHERE change_id=? ORDER BY id DESC", (change_id,),
        ).fetchall()
        change["approvals"] = [
            {**{k: item[k] for k in item.keys()}, "valid": _approval_valid_for(item, change)}
            for item in approvals
        ]
        change["history"] = [
            {key: event[key] for key in event.keys()}
            for event in db.execute("SELECT at, actor, kind, detail FROM change_events WHERE change_id=? ORDER BY id", (change_id,)).fetchall()
        ]
        return change
    finally:
        db.close()


def list_changes(status: str | None = None, limit: int = 50) -> list[dict[str, Any]]:
    db = _connect()
    try:
        if status:
            rows = db.execute("SELECT id FROM changes WHERE status=? ORDER BY created_at DESC LIMIT ?", (status, limit)).fetchall()
        else:
            rows = db.execute("SELECT id FROM changes ORDER BY created_at DESC LIMIT ?", (limit,)).fetchall()
        return [get_change(row["id"]) for row in rows]
    finally:
        db.close()


def _approval_valid_for(approval: sqlite3.Row | dict[str, Any], change: dict[str, Any]) -> bool:
    return (
        approval["version_hash"] == change["version_hash"]
        and approval["used_at"] is None
        and approval["revoked_at"] is None
        and _future(approval["expires_at"])
        and _future(change["expires_at"])
        and change["status"] in ("pending", "approved")
    )


def _key(explicit: str | None = None) -> str:
    key = explicit or os.getenv(KEY_ENV, "")
    if not key:
        raise ApprovalError("ключ согласования не настроен (ORR_MARKETING_APPROVAL_KEY)")
    return key


def _token(key: str, change_id: str, version_hash: str) -> str:
    return hmac.new(key.encode("utf-8"), f"{change_id}|{version_hash}".encode("utf-8"), hashlib.sha256).hexdigest()


def approve_change(
    change_id: str,
    version_hash: str,
    reviewer: str,
    note: str = "",
    *,
    key: str | None = None,
) -> dict[str, Any]:
    if not reviewer or len(reviewer) > 80:
        raise ApprovalError("нужно указать проверяющего")
    secret = _key(key)
    db = _connect()
    try:
        with _tx(db):
            row = db.execute("SELECT * FROM changes WHERE id=?", (change_id,)).fetchone()
            if row is None:
                raise ApprovalError("изменение не найдено")
            change = _row(row)
            if change["version_hash"] != version_hash:
                raise ApprovalError("версия изменения не совпадает: параметры были изменены")
            if not _future(change["expires_at"]):
                raise ApprovalError("срок изменения истёк")
            if change["status"] not in ("pending", "approved"):
                raise ApprovalError("изменение не ожидает согласования")
            existing = db.execute(
                "SELECT 1 FROM approvals WHERE change_id=? AND version_hash=? AND used_at IS NULL AND revoked_at IS NULL",
                (change_id, version_hash),
            ).fetchone()
            if existing:
                raise ApprovalError("повторное согласование той же версии запрещено")
            token = _token(secret, change_id, version_hash)
            expires_at = change["expires_at"]
            db.execute(
                "INSERT INTO approvals(change_id, version_hash, reviewer, approved_at, expires_at, token, note)"
                " VALUES(?,?,?,?,?,?,?)",
                (change_id, version_hash, reviewer, _now(), expires_at, token, note),
            )
            db.execute("UPDATE changes SET status='approved' WHERE id=?", (change_id,))
            db.execute(
                "INSERT INTO change_events(change_id, at, actor, kind, detail) VALUES(?,?,?,?,?)",
                (change_id, _now(), reviewer, "approved", json.dumps({"note": note}, ensure_ascii=False)),
            )
        return {"approval_id": db.execute("SELECT last_insert_rowid() AS id").fetchone()["id"], "token": token, "change": get_change(change_id)}
    finally:
        db.close()


def revise_change(change_id: str, new_params: dict[str, Any], actor: str = "agent") -> dict[str, Any]:
    if not isinstance(new_params, dict) or not new_params:
        raise ApprovalError("нужны новые параметры")
    db = _connect()
    try:
        with _tx(db):
            row = db.execute("SELECT * FROM changes WHERE id=?", (change_id,)).fetchone()
            if row is None:
                raise ApprovalError("изменение не найдено")
            change = _row(row)
            if change["status"] in ("applied", "rejected", "uncertain"):
                raise ApprovalError("изменение уже в конечном или неопределённом статусе")
            change["new_params"] = new_params
            change["seq"] = int(change["seq"]) + 1
            change["version_hash"] = _version_hash(change)
            db.execute("UPDATE changes SET new_params=?, seq=?, version_hash=?, status='pending' WHERE id=?",
                       (json.dumps(new_params, ensure_ascii=False), change["seq"], change["version_hash"], change_id))
            db.execute("UPDATE approvals SET revoked_at=? WHERE change_id=? AND used_at IS NULL AND revoked_at IS NULL",
                       (_now(), change_id))
            db.execute("INSERT INTO change_events(change_id, at, actor, kind, detail) VALUES(?,?,?,?,?)",
                       (change_id, _now(), actor, "revised", json.dumps({"seq": change["seq"]}, ensure_ascii=False)))
        return get_change(change_id)
    finally:
        db.close()


def reject_change(change_id: str, actor: str, note: str = "") -> dict[str, Any]:
    db = _connect()
    try:
        with _tx(db):
            row = db.execute("SELECT * FROM changes WHERE id=?", (change_id,)).fetchone()
            if row is None:
                raise ApprovalError("изменение не найдено")
            if row["status"] in ("applied", "uncertain"):
                raise ApprovalError("нельзя отклонить уже выполненное/неопределённое изменение")
            db.execute("UPDATE changes SET status='rejected' WHERE id=?", (change_id,))
            db.execute("INSERT INTO change_events(change_id, at, actor, kind, detail) VALUES(?,?,?,?,?)",
                       (change_id, _now(), actor, "rejected", json.dumps({"note": note}, ensure_ascii=False)))
        return get_change(change_id)
    finally:
        db.close()


def _verify_preconditions(change: dict[str, Any]) -> None:
    if change["cabinet"] != CABINET:
        raise ApprovalError("чужой кабинет отклонён")
    if not change["object_id"] or not ID_RE.match(change["object_id"]):
        raise ApprovalError("пустой или некорректный идентификатор объекта")
    if change["version_hash"] != _version_hash(change):
        raise ApprovalError("параметры изменения подменены")
    if not _future(change["expires_at"]):
        raise ApprovalError("срок изменения истёк")


def apply_change(
    change_id: str,
    version_hash: str,
    approval_token: str,
    *,
    transport: Callable[[dict[str, Any]], dict[str, Any]] | None = None,
    key: str | None = None,
) -> dict[str, Any]:
    """Применяет изменение только при валидном одноразовом согласовании.

    В первом этапе transport=None означает рабочий Директ: выполнение запрещено.
    Тестовый транспорт передаётся только из тестов/испытательного стенда.
    """
    if not approval_token:
        raise ApprovalError("нет согласования: одного confirm=true недостаточно")
    secret = _key(key)
    db = _connect()
    try:
        with _tx(db):
            row = db.execute("SELECT * FROM changes WHERE id=?", (change_id,)).fetchone()
            if row is None:
                raise ApprovalError("изменение не найдено")
            change = _row(row)
            _verify_preconditions(change)
            if change["version_hash"] != version_hash:
                raise ApprovalError("подмена версии изменения")
            if change["status"] == "uncertain":
                raise ApprovalError("результат прошлой попытки неизвестен: сначала сверьте состояние")
            if change["status"] not in ("pending", "approved"):
                raise ApprovalError("изменение уже не может быть выполнено")
            approval = db.execute(
                "SELECT * FROM approvals WHERE change_id=? AND version_hash=? AND used_at IS NULL AND revoked_at IS NULL"
                " ORDER BY id DESC LIMIT 1", (change_id, version_hash),
            ).fetchone()
            if approval is None:
                raise ApprovalError("нет действующего одноразового согласования")
            if not _approval_valid_for(approval, change):
                raise ApprovalError("согласование истекло или относится к другой версии")
            expected = _token(secret, change_id, version_hash)
            if not hmac.compare_digest(expected, approval_token):
                raise ApprovalError("неверный токен согласования")
            if not hmac.compare_digest(expected, approval["token"]):
                raise ApprovalError("согласование не соответствует изменению")
            if transport is None:
                raise ApprovalError("выполнение изменений в рабочем Директе запрещено на первом этапе")
            # Помечаем согласование использованным до внешнего действия.
            db.execute("UPDATE approvals SET used_at=? WHERE id=?", (_now(), approval["id"]))
            db.execute("UPDATE changes SET status='applying' WHERE id=?", (change_id,))
            db.execute("INSERT INTO change_events(change_id, at, actor, kind, detail) VALUES(?,?,?,?,?)",
                       (change_id, _now(), "owner", "apply_started", "{}"))
    finally:
        db.close()

    try:
        outcome = transport(get_change(change_id))
    except Exception as error:  # noqa: BLE001
        outcome = {"status": "uncertain", "detail": type(error).__name__}
    status = outcome.get("status") if isinstance(outcome, dict) else "unknown"
    verified = bool(outcome.get("verified")) if isinstance(outcome, dict) else False
    db = _connect()
    try:
        with _tx(db):
            if status == "applied" and verified:
                db.execute("UPDATE changes SET status='applied' WHERE id=?", (change_id,))
                event_kind = "applied_verified"
            elif status in ("failed", "not_applied") and verified:
                db.execute("UPDATE changes SET status='pending' WHERE id=?", (change_id,))
                event_kind = "apply_failed_verified"
            else:
                db.execute("UPDATE changes SET status='uncertain' WHERE id=?", (change_id,))
                event_kind = "apply_uncertain"
            db.execute("INSERT INTO change_events(change_id, at, actor, kind, detail) VALUES(?,?,?,?,?)",
                       (change_id, _now(), "owner", event_kind,
                        json.dumps({"status": status, "verified": verified}, ensure_ascii=False)))
        return get_change(change_id)
    finally:
        db.close()


def reconcile_change(change_id: str, applied: bool, note: str = "") -> dict[str, Any]:
    db = _connect()
    try:
        with _tx(db):
            row = db.execute("SELECT * FROM changes WHERE id=?", (change_id,)).fetchone()
            if row is None:
                raise ApprovalError("изменение не найдено")
            if row["status"] != "uncertain":
                raise ApprovalError("сверять можно только неопределённый результат")
            status = "applied" if applied else "pending"
            db.execute("UPDATE changes SET status=? WHERE id=?", (status, change_id))
            db.execute("INSERT INTO change_events(change_id, at, actor, kind, detail) VALUES(?,?,?,?,?)",
                       (change_id, _now(), "owner", "reconciled", json.dumps({"applied": applied, "note": note}, ensure_ascii=False)))
        return get_change(change_id)
    finally:
        db.close()


# --------------------------------------------------------------------------- drafts

DRAFT_FIELDS = {
    "name", "channel", "daily_budget_rub", "start_date", "end_date", "region",
    "goals", "keywords", "negative_keywords", "audience", "texts", "landing_url", "note",
}
CHANNELS = {"search", "rsya", "retargeting"}


def validate_draft(payload: dict[str, Any]) -> list[str]:
    errors: list[str] = []
    if not isinstance(payload, dict):
        return ["draft must be an object"]
    extra = set(payload) - DRAFT_FIELDS
    if extra:
        errors.append("unknown fields: " + ", ".join(sorted(extra)))
    name = payload.get("name")
    if not isinstance(name, str) or not 1 <= len(name.strip()) <= 255:
        errors.append("name must be 1..255 characters")
    channel = payload.get("channel")
    if channel not in CHANNELS:
        errors.append("channel must be search, rsya or retargeting")
    if channel in ("search", "rsya"):
        budget = payload.get("daily_budget_rub")
        if not isinstance(budget, (int, float)) or isinstance(budget, bool) or budget <= 0:
            errors.append("daily_budget_rub must be a positive number")
    if payload.get("region") not in (None, "RU", "225") and payload.get("region") != "Россия":
        errors.append("region must be Russia (RU/225) in this environment")
    for field in ("start_date", "end_date"):
        value = payload.get(field)
        if value is not None and not re.match(r"^\d{4}-\d{2}-\d{2}$", str(value)):
            errors.append(f"{field} must be YYYY-MM-DD")
    landing = payload.get("landing_url")
    if landing is not None and not (isinstance(landing, str) and landing.startswith("https://rawrter.com/")):
        errors.append("landing_url must be an https://rawrter.com/ URL")
    for field in ("keywords", "negative_keywords", "goals", "texts"):
        value = payload.get(field)
        if value is not None and (not isinstance(value, list) or any(not isinstance(x, str) for x in value)):
            errors.append(f"{field} must be a list of strings")
    if payload.get("texts") is not None:
        for text in payload["texts"]:
            if len(text) > 200:
                errors.append("texts must be <= 200 characters each")
    return errors


def save_draft(payload: dict[str, Any], actor: str = "agent") -> dict[str, Any]:
    errors = validate_draft(payload)
    if errors:
        raise ApprovalError("; ".join(errors))
    ensure_state()
    draft_id = "draft_" + uuid.uuid4().hex[:16]
    record = {
        "id": draft_id,
        "created_at": _now(),
        "created_by": actor,
        "version": 1,
        "payload": payload,
        "sha256": hashlib.sha256(_canonical(payload).encode("utf-8")).hexdigest(),
        "status": "local_only",
        "note": "локальный черновик; перенос в кабинет не выполняется",
    }
    directory = state_dir() / "drafts"
    directory.mkdir(parents=True, exist_ok=True)
    (directory / f"{draft_id}.json").write_text(json.dumps(record, ensure_ascii=False, indent=2), encoding="utf-8")
    return record


def list_drafts(limit: int = 50) -> list[dict[str, Any]]:
    ensure_state()
    directory = state_dir() / "drafts"
    files = sorted(directory.glob("draft_*.json"), key=lambda p: p.stat().st_mtime, reverse=True)[:limit]
    result = []
    for path in files:
        try:
            record = json.loads(path.read_text(encoding="utf-8"))
            result.append({key: record.get(key) for key in ("id", "created_at", "created_by", "version", "sha256", "status", "payload")})
        except (OSError, json.JSONDecodeError):
            continue
    return result


def diff_drafts(left: dict[str, Any], right: dict[str, Any]) -> dict[str, Any]:
    keys = sorted(set(left) | set(right))
    changes = []
    for key in keys:
        if left.get(key) != right.get(key):
            changes.append({"field": key, "old": left.get(key), "new": right.get(key)})
    return {"equal": not changes, "changes": changes}


# ---------------------------------------------------------------------------- CLI

def _interactive_confirm(change: dict[str, Any]) -> bool:
    print(json.dumps({
        "id": change["id"],
        "cabinet": change["cabinet"],
        "object": f"{change['object_type']}:{change['object_id']}",
        "action": change["action"],
        "old": change["old_params"],
        "new": change["new_params"],
        "limit_rub": change["limit_rub"],
        "expires_at": change["expires_at"],
        "version": change["version_hash"],
    }, ensure_ascii=False, indent=2))
    answer = input(f"Для подтверждения введите APPROVE {change['id']}: ").strip()
    return answer == f"APPROVE {change['id']}"


def main() -> int:
    parser = argparse.ArgumentParser(description="Локальные согласования маркетинга (владелец, вне модели)")
    sub = parser.add_subparsers(dest="action", required=True)
    show = sub.add_parser("show")
    show.add_argument("--id", required=True)
    listing = sub.add_parser("list")
    listing.add_argument("--status")
    approve = sub.add_parser("approve")
    approve.add_argument("--id", required=True)
    approve.add_argument("--version", required=True)
    approve.add_argument("--reviewer", default="owner")
    approve.add_argument("--note", default="")
    revise = sub.add_parser("revise")
    revise.add_argument("--id", required=True)
    revise.add_argument("--params", required=True, help="JSON новых параметров")
    reject = sub.add_parser("reject")
    reject.add_argument("--id", required=True)
    reject.add_argument("--note", default="")
    reconcile = sub.add_parser("reconcile")
    reconcile.add_argument("--id", required=True)
    reconcile.add_argument("--applied", action="store_true")
    reconcile.add_argument("--note", default="")
    args = parser.parse_args()
    try:
        if args.action == "show":
            print(json.dumps(get_change(args.id), ensure_ascii=False, indent=2))
        elif args.action == "list":
            print(json.dumps(list_changes(args.status), ensure_ascii=False, indent=2))
        elif args.action == "approve":
            change = get_change(args.id)
            if not _interactive_confirm(change):
                print("Согласование отменено.")
                return 1
            result = approve_change(args.id, args.version, args.reviewer, args.note)
            print(json.dumps({"status": "approved", "approval_id": result["approval_id"], "change": result["change"]["status"]}, ensure_ascii=False))
        elif args.action == "revise":
            print(json.dumps(revise_change(args.id, json.loads(args.params)), ensure_ascii=False, indent=2))
        elif args.action == "reject":
            print(json.dumps(reject_change(args.id, "owner", args.note), ensure_ascii=False, indent=2))
        elif args.action == "reconcile":
            print(json.dumps(reconcile_change(args.id, args.applied, args.note), ensure_ascii=False, indent=2))
        return 0
    except (ApprovalError, json.JSONDecodeError, OSError, sqlite3.Error) as error:
        print(f"Ошибка: {type(error).__name__}: {error}")
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
