import os
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import approvals

KEY = "test-approval-key"


class ApprovalCase(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        os.environ["ORR_MARKETING_STATE"] = self._tmp.name
        os.environ["ORR_MARKETING_APPROVAL_KEY"] = KEY
        self.change = approvals.propose_change(
            object_type="campaign", object_id="714909337", action="update_budget",
            old_params={"daily_budget_rub": 500}, new_params={"daily_budget_rub": 1000},
            limit_rub="1000", created_by="codex",
        )

    def tearDown(self):
        os.environ.pop("ORR_MARKETING_STATE", None)
        os.environ.pop("ORR_MARKETING_APPROVAL_KEY", None)
        self._tmp.cleanup()

    def test_foreign_cabinet_and_empty_id_rejected(self):
        with self.assertRaises(approvals.ApprovalError):
            approvals.propose_change(object_type="campaign", object_id="1", action="update_budget", new_params={"x": 1}, cabinet="other")
        with self.assertRaises(approvals.ApprovalError):
            approvals.propose_change(object_type="campaign", object_id="", action="update_budget", new_params={"x": 1})

    def test_param_substitution_and_version_mismatch(self):
        with self.assertRaises(approvals.ApprovalError):
            approvals.approve_change(self.change["id"], "0" * 64, "owner", key=KEY)
        result = approvals.approve_change(self.change["id"], self.change["version_hash"], "owner", key=KEY)
        self.assertTrue(result["token"])
        # Подмена параметров отменяет согласование.
        revised = approvals.revise_change(self.change["id"], {"daily_budget_rub": 999999})
        self.assertNotEqual(revised["version_hash"], self.change["version_hash"])
        calls = []
        with self.assertRaises(approvals.ApprovalError):
            approvals.apply_change(
                self.change["id"], self.change["version_hash"], result["token"],
                transport=lambda change: calls.append(change) or {"status": "applied", "verified": True},
                key=KEY,
            )
        self.assertEqual(calls, [])
        with self.assertRaises(approvals.ApprovalError):
            approvals.apply_change(
                self.change["id"], revised["version_hash"], result["token"],
                transport=lambda change: calls.append(change) or {"status": "applied", "verified": True},
                key=KEY,
            )
        self.assertEqual(calls, [])

    def test_repeat_approval_and_reuse_rejected(self):
        approvals.approve_change(self.change["id"], self.change["version_hash"], "owner", key=KEY)
        with self.assertRaises(approvals.ApprovalError):
            approvals.approve_change(self.change["id"], self.change["version_hash"], "owner", key=KEY)
        result = approvals.get_change(self.change["id"])
        token = approvals._token(KEY, self.change["id"], self.change["version_hash"])
        first = approvals.apply_change(
            self.change["id"], self.change["version_hash"], token,
            transport=lambda change: {"status": "applied", "verified": True}, key=KEY,
        )
        self.assertEqual(first["status"], "applied")
        with self.assertRaises(approvals.ApprovalError):
            approvals.apply_change(
                self.change["id"], self.change["version_hash"], token,
                transport=lambda change: {"status": "applied", "verified": True}, key=KEY,
            )
        self.assertNotIn("token", str(result))

    def test_confirm_true_alone_cannot_apply(self):
        calls = []
        with self.assertRaises(approvals.ApprovalError):
            approvals.apply_change(
                self.change["id"], self.change["version_hash"], "",
                transport=lambda change: calls.append(change) or {"status": "applied", "verified": True}, key=KEY,
            )
        self.assertEqual(calls, [])

    def test_production_transport_disabled_even_with_approval(self):
        result = approvals.approve_change(self.change["id"], self.change["version_hash"], "owner", key=KEY)
        with self.assertRaises(approvals.ApprovalError):
            approvals.apply_change(self.change["id"], self.change["version_hash"], result["token"], key=KEY)
        # Согласование не сожжено, потому что рабочее действие не начиналось.
        self.assertEqual(approvals.get_change(self.change["id"])["status"], "approved")

    def test_uncertain_result_requires_reconcile_before_retry(self):
        result = approvals.approve_change(self.change["id"], self.change["version_hash"], "owner", key=KEY)
        uncertain = approvals.apply_change(
            self.change["id"], self.change["version_hash"], result["token"],
            transport=lambda change: {"status": "applied", "verified": False}, key=KEY,
        )
        self.assertEqual(uncertain["status"], "uncertain")
        with self.assertRaises(approvals.ApprovalError):
            approvals.apply_change(
                self.change["id"], self.change["version_hash"], result["token"],
                transport=lambda change: {"status": "applied", "verified": True}, key=KEY,
            )
        reconciled = approvals.reconcile_change(self.change["id"], applied=True, note="проверено чтением")
        self.assertEqual(reconciled["status"], "applied")

    def test_draft_validation_and_diff(self):
        valid = {
            "name": "Поиск API", "channel": "search", "daily_budget_rub": 1000,
            "start_date": "2026-12-22", "end_date": "2026-12-31", "region": "RU",
            "keywords": ["api llm"], "negative_keywords": ["бесплатно"],
            "texts": ["Доступ к моделям через API"], "landing_url": "https://rawrter.com/ru",
        }
        self.assertEqual(approvals.validate_draft(valid), [])
        self.assertTrue(approvals.validate_draft({**valid, "unknown": 1}))
        self.assertTrue(approvals.validate_draft({**valid, "landing_url": "https://example.com"}))
        self.assertTrue(approvals.validate_draft({**valid, "daily_budget_rub": -1}))
        self.assertTrue(approvals.validate_draft({**valid, "channel": "email"}))
        saved = approvals.save_draft(valid, actor="codex")
        self.assertEqual(saved["status"], "local_only")
        self.assertEqual(len(approvals.list_drafts()), 1)
        changed = approvals.diff_drafts(valid, {**valid, "daily_budget_rub": 2000})
        self.assertFalse(changed["equal"])


if __name__ == "__main__":
    unittest.main()
