import json
import os
import sys
import tempfile
import unittest
from datetime import datetime
from pathlib import Path
from zoneinfo import ZoneInfo

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import wordstat_budget

MSK = ZoneInfo("Europe/Moscow")


class BudgetCase(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        os.environ["ORR_MARKETING_STATE"] = self._tmp.name
        self.settings = Path(self._tmp.name) / "settings.json"

    def tearDown(self):
        os.environ.pop("ORR_MARKETING_STATE", None)
        self._tmp.cleanup()

    def write_settings(self, **wordstat):
        self.settings.write_text(json.dumps({"wordstat": wordstat}), encoding="utf-8")


class DefaultPolicyTests(BudgetCase):
    def test_grant_is_used_first_and_month_limit_stays_zero(self):
        now = datetime(2026, 12, 21, 18, 0, tzinfo=MSK)
        rid = wordstat_budget.reserve("top_requests", now=now)
        wordstat_budget.settle(rid, "charged")
        status = wordstat_budget.budget_status(now=now)
        self.assertEqual(status["grant_total_rub"], "4000.00")
        self.assertEqual(status["grant_used_rub"], "20.00")
        self.assertEqual(status["grant_remaining_rub"], "3980.00")
        self.assertEqual(status["real_spent_rub"], "0.00")
        self.assertEqual(status["real_remaining_rub"], "500.00")
        self.assertEqual(status["top_requests_left"], 224)  # (3980 + 500) // 20

    def test_after_grant_expiry_real_limit_blocks_26th_request(self):
        now = datetime(2027, 2, 20, 12, 0, tzinfo=MSK)  # грант действует по 19.02.2027 включительно
        for _ in range(25):
            rid = wordstat_budget.reserve("top_requests", now=now)
            wordstat_budget.settle(rid, "charged")
        status = wordstat_budget.budget_status(now=now)
        self.assertEqual(status["real_spent_rub"], "500.00")
        self.assertEqual(status["grant_remaining_rub"], "0.00")
        with self.assertRaises(wordstat_budget.WordstatBudgetError):
            wordstat_budget.reserve("top_requests", now=now)

    def test_grant_expires_at_midnight_boundary(self):
        before = wordstat_budget.budget_status(now=datetime(2027, 2, 19, 23, 59, tzinfo=MSK))
        after = wordstat_budget.budget_status(now=datetime(2027, 2, 20, 0, 0, tzinfo=MSK))
        self.assertEqual(before["grant_remaining_rub"], "4000.00")
        self.assertEqual(after["grant_remaining_rub"], "0.00")

    def test_month_limit_resets_next_month(self):
        self.write_settings(monthly_real_money_limit_rub="40.00", grant={"total_rub": "0.00"})
        dec = datetime(2026, 12, 21, 12, 0, tzinfo=MSK)
        for _ in range(2):
            wordstat_budget.reserve("top_requests", now=dec)
        with self.assertRaises(wordstat_budget.WordstatBudgetError):
            wordstat_budget.reserve("top_requests", now=dec)
        jan = datetime(2027, 1, 1, 12, 0, tzinfo=MSK)
        rid = wordstat_budget.reserve("top_requests", now=jan)
        wordstat_budget.settle(rid, "charged")
        self.assertEqual(wordstat_budget.budget_status(now=jan)["real_spent_rub"], "20.00")

    def test_grant_exhaustion_and_partial_grant(self):
        self.write_settings(monthly_real_money_limit_rub="500.00", grant={"total_rub": "50.00", "expires_at": "2027-02-19T23:59:59+03:00"})
        now = datetime(2026, 12, 21, 12, 0, tzinfo=MSK)
        first = wordstat_budget.reserve("top_requests", now=now)
        second = wordstat_budget.reserve("top_requests", now=now)
        third = wordstat_budget.reserve("top_requests", now=now)
        status = wordstat_budget.budget_status(now=now)
        self.assertEqual(status["grant_used_rub"], "50.00")
        self.assertEqual(status["real_spent_rub"], "10.00")
        self.assertEqual(status["grant_remaining_rub"], "0.00")
        for rid in (first, second, third):
            wordstat_budget.settle(rid, "charged")

    def test_release_does_not_consume_and_unknown_does(self):
        self.write_settings(monthly_real_money_limit_rub="20.00", grant={"total_rub": "0.00"})
        now = datetime(2026, 12, 21, 12, 0, tzinfo=MSK)
        released = wordstat_budget.reserve("top_requests", now=now)
        wordstat_budget.settle(released, "released", "HTTP 403")
        self.assertEqual(wordstat_budget.budget_status(now=now)["real_spent_rub"], "0.00")
        unknown = wordstat_budget.reserve("top_requests", now=now)
        wordstat_budget.settle(unknown, "unknown", "timeout")
        self.assertEqual(wordstat_budget.budget_status(now=now)["real_spent_rub"], "20.00")
        with self.assertRaises(wordstat_budget.WordstatBudgetError):
            wordstat_budget.reserve("top_requests", now=now)

    def test_history_and_invalid_operation_and_double_settle(self):
        now = datetime(2026, 12, 21, 12, 0, tzinfo=MSK)
        rid = wordstat_budget.reserve("top_requests", now=now)
        wordstat_budget.settle(rid, "charged")
        with self.assertRaises(wordstat_budget.WordstatBudgetError):
            wordstat_budget.settle(rid, "charged")
        with self.assertRaises(wordstat_budget.WordstatBudgetError):
            wordstat_budget.reserve("unknown_operation", now=now)
        self.assertEqual(len(wordstat_budget.history(now=now)), 1)
        self.assertEqual(wordstat_budget.history(now=now)[0]["status"], "charged")

    def test_server_reads_settings_flag_and_budget(self):
        import server
        self.write_settings(monthly_real_money_limit_rub="500.00", grant={"total_rub": "4000.00"})
        self.settings.write_text(json.dumps({
            "wordstat_api_enabled": True,
            "wordstat": {"monthly_real_money_limit_rub": "500.00", "grant": {"total_rub": "4000.00"}},
        }), encoding="utf-8")
        os.environ.pop("ORR_WORDSTAT_ENABLED", None)
        os.environ["ORR_WORDSTAT_KEY"] = "test-key"
        os.environ["ORR_WORDSTAT_FOLDER"] = "folder"
        from unittest import mock
        with mock.patch.object(server, "request", return_value={"topRequests": []}) as request:
            result = server.wordstat_top("api")
        self.assertEqual(result["cost_rub"], "20.00")
        self.assertEqual(result["budget"]["grant_used_rub"], "20.00")
        request.assert_called_once()
        self.assertEqual(server.source_status()["wordstat_budget"]["grant_used_rub"], "20.00")
        for name in ("ORR_WORDSTAT_KEY", "ORR_WORDSTAT_FOLDER"):
            os.environ.pop(name, None)


if __name__ == "__main__":
    unittest.main()
