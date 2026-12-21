import os
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import workflow


class StateCase(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        os.environ["ORR_MARKETING_STATE"] = self._tmp.name

    def tearDown(self):
        os.environ.pop("ORR_MARKETING_STATE", None)
        self._tmp.cleanup()


class TaskTests(StateCase):
    def test_task_card_lifecycle_and_versioning(self):
        task = workflow.create_task("Исследовать спрос", "Собрать спрос по России", owner="codex", expected_decision="Показать сводку")
        self.assertEqual(task["owner"], "codex")
        self.assertEqual(task["version"], 1)
        updated = workflow.update_task(task["id"], 1, "codex", stage="research", next_step="Собрать фразы", decision="Источник: Вордстат")
        self.assertEqual(updated["version"], 2)
        self.assertEqual(updated["stage"], "research")
        self.assertEqual(len(updated["decisions"]), 1)
        with self.assertRaises(workflow.WorkflowError):
            workflow.update_task(task["id"], 2, "dsh", next_step="Чужая правка")
        with self.assertRaises(workflow.WorkflowError):
            workflow.update_task(task["id"], 1, "codex", next_step="Устаревшая версия")

    def test_transfer_and_continue_only_after_transfer(self):
        task = workflow.create_task("Задача", "Цель", owner="codex")
        with self.assertRaises(workflow.WorkflowError):
            workflow.transfer_task(task["id"], 1, "dsh", "codex", "не владелец")
        with self.assertRaises(workflow.WorkflowError):
            workflow.transfer_task(task["id"], 1, "codex", "codex", "сам себе")
        transferred = workflow.transfer_task(task["id"], 1, "codex", "dsh", "передать анализ")
        self.assertEqual(transferred["owner"], "dsh")
        self.assertEqual(transferred["version"], 2)
        with self.assertRaises(workflow.WorkflowError):
            workflow.update_task(task["id"], 2, "codex", next_step="старый владелец")
        continued = workflow.update_task(task["id"], 2, "dsh", next_step="Продолжить")
        self.assertEqual(continued["version"], 3)

    def test_journal(self):
        entry = workflow.append_journal("codex", "result", "Проверка выполнена", refs={"report": "x"})
        self.assertGreater(entry, 0)
        items = workflow.list_journal()
        self.assertEqual(items[0]["message"], "Проверка выполнена")
        self.assertEqual(items[0]["refs"], {"report": "x"})


class RunTests(StateCase):
    def test_one_result_per_job_period_and_busy(self):
        claim = workflow.job_claim("health", "2026-12-20")
        self.assertEqual(claim["state"], "claimed")
        again = workflow.job_claim("health", "2026-12-20")
        self.assertEqual(again["state"], "busy")
        path = workflow.report_path("health", "2026-12-20")
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text('{"ok": true}', encoding="utf-8")
        run = workflow.job_complete("health", "2026-12-20", "succeeded", str(path), summary="ok")
        self.assertEqual(run["status"], "succeeded")
        done = workflow.job_claim("health", "2026-12-20")
        self.assertEqual(done["state"], "done")
        self.assertEqual(done["run"]["report_path"], str(path))
        with self.assertRaises(workflow.WorkflowError):
            workflow.job_complete("health", "2026-12-20", "succeeded", str(path))

    def test_retry_after_failure(self):
        workflow.job_claim("health", "2026-12-20")
        workflow.job_fail("health", "2026-12-20", "boom")
        retry = workflow.job_claim("health", "2026-12-20")
        self.assertEqual(retry["state"], "claimed")
        self.assertEqual(retry["run"]["attempts"], 2)

    def test_missing_days_and_backfill_marked_late(self):
        for day in ("2026-12-18", "2026-12-20"):
            workflow.job_claim("health", day)
            workflow.job_complete("health", day, "succeeded", summary="ok")
        missing = workflow.missing_days("health", __import__("datetime").date(2026, 12, 21), 4)
        self.assertEqual(missing, ["2026-12-17", "2026-12-19"])
        path = workflow.record_missed_day("health", "2026-12-19")
        payload = workflow.read_report("health", "2026-12-19")
        self.assertTrue(payload["late"])
        self.assertIn("не нулевые", payload["note"])
        self.assertTrue(path.exists())


class SendTests(StateCase):
    def test_sent_once_and_duplicate_skips_transport(self):
        calls = []
        def sender(event):
            calls.append(event)
            return "sent"
        first = workflow.send_event("health", "2026-12-21", "Проверка: direct ok", sender=sender)
        second = workflow.send_event("health", "2026-12-21", "Проверка: direct ok", sender=sender)
        self.assertEqual(first["status"], "sent")
        self.assertEqual(second["status"], "duplicate")
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0]["id"], "marketing:health:2026-12-21")
        self.assertEqual(calls[0]["type"], "marketing_report")
        self.assertEqual(set(calls[0]["payload"]), {"reportType", "period", "summary", "severity"})

    def test_failed_allows_retry_unknown_requires_reconcile(self):
        outcomes = iter(["failed", "sent"])
        first = workflow.send_event("health", "2026-12-21", "Сводка", sender=lambda e: next(outcomes))
        self.assertEqual(first["status"], "failed")
        retry = workflow.send_event("health", "2026-12-21", "Сводка", sender=lambda e: next(outcomes))
        self.assertEqual(retry["status"], "sent")
        unknown = workflow.send_event("alert", "2026-12-21", "Тревога", sender=lambda e: "unknown")
        self.assertEqual(unknown["status"], "unknown")
        blocked = workflow.send_event("alert", "2026-12-21", "Тревога", sender=lambda e: "sent")
        self.assertEqual(blocked["status"], "needs_reconcile")
        reconciled = workflow.reconcile_send("marketing:alert:2026-12-21", "sent", "подтверждено вручную")
        self.assertEqual(reconciled["status"], "sent")

    def test_interrupted_pending_becomes_unknown(self):
        calls = []
        # Первая попытка падает после перевода в pending: имитируем сбой процесса.
        class Crash(Exception):
            pass
        def crashing_sender(event):
            calls.append(event)
            raise Crash()
        result = workflow.send_event("health", "2026-12-21", "Сводка", sender=crashing_sender)
        self.assertEqual(result["status"], "unknown")
        second = workflow.send_event("health", "2026-12-21", "Сводка", sender=lambda e: calls.append(e) or "sent")
        self.assertEqual(second["status"], "needs_reconcile")
        self.assertEqual(len(calls), 1)

    def test_summary_validation_rejects_personal_data(self):
        with self.assertRaises(workflow.WorkflowError):
            workflow.send_event("health", "2026-12-21", "Пишите на user@example.com")
        with self.assertRaises(workflow.WorkflowError):
            workflow.send_event("health", "2026-12-21", "Токен abcdefghijklmnopqrstuvwxyz0123456789")
        with self.assertRaises(workflow.WorkflowError):
            workflow.send_event("health", "2026-12-21", "x" * 801)
        with self.assertRaises(workflow.WorkflowError):
            workflow.send_event("unknown_type", "2026-12-21", "ok")

    def test_not_configured_keeps_local_result(self):
        old_url = os.environ.pop("ORR_MARKETING_BOT_URL", None)
        old_token = os.environ.pop("ORR_MARKETING_BOT_INBOUND_TOKEN", None)
        try:
            result = workflow.send_event("health", "2026-12-21", "Сводка")
            self.assertEqual(result["status"], "failed")
            self.assertEqual(result["detail"], "not_configured")
        finally:
            if old_url:
                os.environ["ORR_MARKETING_BOT_URL"] = old_url
            if old_token:
                os.environ["ORR_MARKETING_BOT_INBOUND_TOKEN"] = old_token


class HealthTests(StateCase):
    def probe(self):
        return {"sources": [
            {"source": "direct_campaigns", "status": "ok"},
            {"source": "metrika_goals", "status": "ok"},
            {"source": "sheet_expenses", "status": "unavailable"},
            {"source": "wordstat", "status": "not_configured"},
        ]}

    def test_health_report_single_result_and_backfill(self):
        result = workflow.run_health("2026-12-21", probe_fn=self.probe, send_enabled=False, backfill_days=2)
        self.assertEqual(result["status"], "ok")
        self.assertEqual(result["data"]["overall"], "degraded")
        self.assertEqual(result["data"]["backfill"]["missing_days"], ["2026-12-19", "2026-12-20"])
        self.assertTrue(Path(result["report"]).exists())
        again = workflow.run_health("2026-12-21", probe_fn=self.probe, send_enabled=False, backfill_days=2)
        self.assertEqual(again["status"], "already_done")

    def test_health_optional_send_and_failure_recorded(self):
        result = workflow.run_health(
            "2026-12-21", probe_fn=self.probe, send_enabled=True,
            sender=lambda event: "failed", backfill_days=1,
        )
        self.assertEqual(result["data"]["send"]["status"], "failed")
        self.assertEqual(workflow.list_sends()[0]["status"], "failed")


if __name__ == "__main__":
    unittest.main()
