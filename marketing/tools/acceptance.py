"""Повторяемая приёмка учебных сценариев маркетингового окружения.

Не обращается к сети и не меняет рабочее состояние: все шаги идут во временной
папке (ORR_MARKETING_STATE), затем результат печатается/сохраняется отдельно.
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import tempfile
from datetime import date, datetime, timezone
from decimal import Decimal
from pathlib import Path
from typing import Any, Callable

sys.path.insert(0, str(Path(__file__).resolve().parent))

import approvals
import data
import expenses
import publish
import wordstat_import
import workflow


def _sample_export() -> dict[str, Any]:
    def at(days_ago: int) -> str:
        moment = datetime(2026, 12, 20, 12, 0, tzinfo=timezone.utc)
        return (moment - __import__("datetime").timedelta(days=days_ago)).isoformat()

    def ev(actor, kind, event_id, days_ago, **extra):
        return {"actor": actor, "kind": kind, "event_id": event_id, "at": at(days_ago), **extra}

    events = [
        ev("actor_search", "ad_click", "c1", 12, campaign="Search"),
        ev("actor_search", "ad_click", "c2", 5, campaign="Retarget"),
        ev("actor_search", "ad_click", "c3", 4, campaign="Retarget"),
        ev("actor_search", "payment", "p1", 3, rub="5000"),
        ev("actor_multi", "ad_click", "c4", 20, campaign="Search"),
        ev("actor_multi", "payment", "p2", 10, rub="1000"),
        ev("actor_multi", "payment", "p3", 5, rub="3000"),
        ev("actor_organic", "payment", "p4", 2, rub="2000"),
        ev("actor_refund", "payment", "p5", 8, rub="500"),
        ev("actor_refund", "refund", "r1", 7, rub="-500"),
        ev("company_1", "b2b_lead", "l1", 9),
        ev("company_1", "b2b_invoice", "i1", 8),
        ev("company_1", "company_payment", "cp1", 7, rub="10000"),
        ev("company_1", "company_payment", "cp2", 6, rub="5000"),
    ]
    return {
        "schema": data.EXPORT_SCHEMA,
        "period": {"from": "2026-11-01", "to": "2026-12-20"},
        "sources": {"b2b": {"status": "connected"}},
        "events": events,
    }


def _run(name: str, fn: Callable[[], Any]) -> dict[str, Any]:
    try:
        detail = fn()
        return {"name": name, "ok": True, "detail": detail}
    except Exception as error:  # noqa: BLE001
        return {"name": name, "ok": False, "error": f"{type(error).__name__}: {error}"}


def run_acceptance() -> list[dict[str, Any]]:
    results: list[dict[str, Any]] = []
    with tempfile.TemporaryDirectory() as directory:
        previous = os.environ.get("ORR_MARKETING_STATE")
        os.environ["ORR_MARKETING_STATE"] = directory
        os.environ["ORR_MARKETING_APPROVAL_KEY"] = "acceptance-key"
        try:
            def shared_task() -> dict[str, Any]:
                task = workflow.create_task("Учебная задача", "Codex начинает, DSH продолжает", owner="codex", expected_decision="Проверить вывод")
                transferred = workflow.transfer_task(task["id"], 1, "codex", "dsh", "передать анализ")
                continued = workflow.update_task(task["id"], 2, "dsh", stage="analysis", next_step="Вернуть Codex", add_artifact="reports/demo.json")
                back = workflow.transfer_task(task["id"], 3, "dsh", "codex", "проверка выполнена")
                workflow.append_journal("codex", "result", "Учебная задача пройдена codex→dsh→codex")
                return {"owner": back["owner"], "version": back["version"], "stage": continued["stage"], "decisions": len(back["decisions"])}

            results.append(_run("общая карточка: codex → dsh → codex", shared_task))

            def aggregate() -> dict[str, Any]:
                report = data.summarize(_sample_export(), minimum=1, spend_rub="5000", as_of="2026-12-20")
                summary = report["summary"]
                output = Path(directory) / "aggregates" / "aggregate.json"
                publish.publish(_sample_export(), output, minimum=1, spend_rub="5000", as_of="2026-12-20")
                loaded = data.published_report(output)
                assert summary["net_deposits_rub"] == "11000.00", summary["net_deposits_rub"]
                assert summary["actors_by_event"]["first_payment"] == 4
                assert summary["actors_by_event"]["repeat_payment"] == 1
                assert summary["net_company_deposits_rub"] == "15000.00"
                assert summary["cac_rub"] == "1250.00"
                first = {(row["campaign"], row["kind"]): row for row in summary["attribution"]["first"]}
                last = {(row["campaign"], row["kind"]): row for row in summary["attribution"]["last"]}
                assert first[("Search", "payment")]["amount_rub"] == "9000.00"
                assert last[("Search", "payment")]["amount_rub"] == "4000.00"
                assert last[("Retarget", "payment")]["amount_rub"] == "5000.00"
                assert summary["attribution"]["unattributed"]["payment"]["amount_rub"] == "2000.00"
                assert loaded["schema"] == data.SCHEMA
                return {
                    "net_deposits_rub": summary["net_deposits_rub"],
                    "company_net_rub": summary["net_company_deposits_rub"],
                    "cac_rub": summary["cac_rub"],
                    "first_search": first[("Search", "payment")]["amount_rub"],
                    "last_retarget": last[("Retarget", "payment")]["amount_rub"],
                    "unattributed": summary["attribution"]["unattributed"]["payment"],
                }

            results.append(_run("атрибуция first/last/assist и единый итог", aggregate))

            def cost_allocation() -> dict[str, Any]:
                report = expenses.build_report([{
                    "operation_id": "OP-3100", "operation_date": "2026-01-22",
                    "supplier": "S1", "subscription": "SUB", "period_start": "2026-01-22",
                    "period_end": "2026-02-21", "kind": "subscription", "operation_type": "purchase",
                    "amount": "3100", "currency": "RUB", "actual_rub": "3100",
                }])
                assert report["months"]["2026-01"]["subscription_rub"] == "1000.00"
                assert report["months"]["2026-02"]["subscription_rub"] == "2100.00"
                duplicate = expenses.build_report([{
                    "operation_id": "OP-3100", "operation_date": "2026-01-22",
                    "supplier": "S1", "subscription": "SUB", "period_start": "2026-01-22",
                    "period_end": "2026-02-21", "kind": "subscription", "operation_type": "purchase",
                    "amount": "3100", "currency": "RUB", "actual_rub": "3100",
                }] * 2)
                assert duplicate["duplicates"] == ["OP-3100"]
                missing = expenses.build_report([{
                    "operation_id": "USD-1", "operation_date": "2026-01-22",
                    "supplier": "S2", "subscription": "SUB2", "period_start": "2026-01-01",
                    "period_end": "2026-01-31", "kind": "subscription", "operation_type": "purchase",
                    "amount": "100", "currency": "USD", "actual_rub": None,
                }])
                assert not missing["checks"]["no_missing_fx"]
                return {"jan": report["months"]["2026-01"]["subscription_rub"], "feb": report["months"]["2026-02"]["subscription_rub"], "duplicate_flagged": True, "missing_fx_flagged": True}

            results.append(_run("закупки: 3 100 ₽ / 31 день, дубль и отсутствие курса", cost_allocation))

            def approval_flow() -> dict[str, Any]:
                change = approvals.propose_change(
                    object_type="campaign", object_id="714909337", action="update_budget",
                    old_params={"daily_budget_rub": 500}, new_params={"daily_budget_rub": 1000},
                    limit_rub="1000", created_by="codex",
                )
                approved = approvals.approve_change(change["id"], change["version_hash"], "owner", key="acceptance-key")
                applied = approvals.apply_change(
                    change["id"], change["version_hash"], approved["token"],
                    transport=lambda c: {"status": "applied", "verified": True}, key="acceptance-key",
                )
                assert applied["status"] == "applied"
                repeat_blocked = False
                try:
                    approvals.apply_change(change["id"], change["version_hash"], approved["token"],
                                           transport=lambda c: {"status": "applied", "verified": True}, key="acceptance-key")
                except approvals.ApprovalError:
                    repeat_blocked = True
                assert repeat_blocked
                revise = approvals.propose_change(
                    object_type="campaign", object_id="714909338", action="update_budget",
                    new_params={"daily_budget_rub": 1000}, limit_rub="1000", created_by="codex",
                )
                old_approval = approvals.approve_change(revise["id"], revise["version_hash"], "owner", key="acceptance-key")
                revised = approvals.revise_change(revise["id"], {"daily_budget_rub": 5000})
                param_substitution_blocked = False
                try:
                    approvals.apply_change(revise["id"], revised["version_hash"], old_approval["token"],
                                           transport=lambda c: {"status": "applied", "verified": True}, key="acceptance-key")
                except approvals.ApprovalError:
                    param_substitution_blocked = True
                assert param_substitution_blocked
                foreign_blocked = False
                try:
                    approvals.propose_change(object_type="campaign", object_id="1", action="update_budget",
                                             new_params={"x": 1}, cabinet="other_cabinet")
                except approvals.ApprovalError:
                    foreign_blocked = True
                assert foreign_blocked
                return {"applied": True, "repeat_blocked": True, "param_substitution_blocked": True, "foreign_cabinet_blocked": True}

            results.append(_run("согласование: тестовый транспорт и отказы", approval_flow))

            def delivery() -> dict[str, Any]:
                sent = workflow.send_event("health", "2026-12-21", "Проверка источников: direct ok", sender=lambda e: "sent")
                duplicate = workflow.send_event("health", "2026-12-21", "Проверка источников: direct ok", sender=lambda e: "sent")
                unknown = workflow.send_event("alert", "2026-12-21", "Тревога", sender=lambda e: "unknown")
                needs_reconcile = workflow.send_event("alert", "2026-12-21", "Тревога", sender=lambda e: "sent")
                assert sent["status"] == "sent" and duplicate["status"] == "duplicate"
                assert unknown["status"] == "unknown" and needs_reconcile["status"] == "needs_reconcile"
                workflow.reconcile_send("marketing:alert:2026-12-21", "sent", "сверено")
                return {"sent": sent["status"], "duplicate": duplicate["status"], "unknown": unknown["status"], "reconcile_required": True}

            results.append(_run("доставка: повтор, unknown и сверка", delivery))

            def health() -> dict[str, Any]:
                result = workflow.run_health("2026-12-21", probe_fn=lambda: {"sources": [
                    {"source": "direct_campaigns", "status": "ok"},
                    {"source": "metrika_goals", "status": "ok"},
                    {"source": "sheet_expenses", "status": "unavailable"},
                    {"source": "wordstat", "status": "not_configured"},
                ]}, send_enabled=False, backfill_days=2)
                assert result["status"] == "ok"
                assert result["data"]["backfill"]["missing_days"] == ["2026-12-19", "2026-12-20"]
                again = workflow.run_health("2026-12-21", probe_fn=lambda: {"sources": []}, send_enabled=False, backfill_days=2)
                assert again["status"] == "already_done"
                missed = json.loads(Path(result["report"]).read_text(encoding="utf-8"))
                assert missed["overall"] == "degraded"
                return {"overall": missed["overall"], "backfill": missed["backfill"]["missing_days"], "second_run": again["status"]}

            results.append(_run("health: пропущенные дни и единственный результат", health))

            def wordstat() -> dict[str, Any]:
                sample = Path(directory) / "wordstat.csv"
                sample.write_text("Фраза;Показы\napi llm;1200\nнейросеть api;250\n", encoding="utf-8-sig")
                parsed = wordstat_import.parse_wordstat(sample, region="225", period="2026-11-01..2026-11-30")
                return {"queries": len(parsed["queries"]), "total_shows": parsed["total_shows"]}

            results.append(_run("импорт Вордстата без платного API", wordstat))
        finally:
            if previous is None:
                os.environ.pop("ORR_MARKETING_STATE", None)
            else:
                os.environ["ORR_MARKETING_STATE"] = previous
            os.environ.pop("ORR_MARKETING_APPROVAL_KEY", None)
    return results


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output")
    args = parser.parse_args()
    results = run_acceptance()
    payload = {
        "schema": "rawrter.marketing.acceptance.v1",
        "generated_at": datetime.now(timezone.utc).isoformat(),
        "passed": sum(1 for item in results if item["ok"]),
        "failed": sum(1 for item in results if not item["ok"]),
        "results": results,
    }
    text = json.dumps(payload, ensure_ascii=False, indent=2)
    if args.output:
        Path(args.output).parent.mkdir(parents=True, exist_ok=True)
        Path(args.output).write_text(text, encoding="utf-8")
    print(text)
    return 0 if payload["failed"] == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
