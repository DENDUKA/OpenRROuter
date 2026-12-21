import json
import os
import sys
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from decimal import Decimal
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import data
import publish


def at(days_ago: int) -> str:
    return (datetime(2026, 12, 20, 12, 0, tzinfo=timezone.utc) - timedelta(days=days_ago)).isoformat()


def event(actor, kind, event_id, days_ago, **extra):
    payload = {"actor": actor, "kind": kind, "event_id": event_id, "at": at(days_ago)}
    payload.update(extra)
    return payload


def export(events, **extra):
    doc = {"schema": data.EXPORT_SCHEMA, "period": {"from": "2026-11-01", "to": "2026-12-20"}, "events": events}
    doc.update(extra)
    return doc


class SummarizeTests(unittest.TestCase):
    def test_minimum_group_suppression_and_absence_not_zero(self):
        source = export([
            event("actor_1", "signup", "s1", 10),
            event("actor_1", "payment", "p1", 5, rub="5000"),
        ])
        report = data.summarize(source, minimum=5)
        summary = report["summary"]
        self.assertIsNone(summary["actors_total"])
        self.assertIsNone(summary["actors_by_event"]["first_payment"])
        self.assertIsNone(summary["net_deposits_rub"])
        self.assertEqual(summary["attribution"]["first"], [])
        self.assertIsNone(summary["cac_rub"])
        self.assertIsNone(summary["ltv_observed_rub"])
        self.assertIn("empty and suppressed groups do not imply zero", " ".join(summary["coverage_notes"]))

    def test_payment_attribution_first_last_assist_and_single_financial_total(self):
        source = export([
            event("actor_1", "ad_click", "c1", 12, campaign="Search"),
            event("actor_1", "ad_click", "c2", 5, campaign="Retarget"),
            event("actor_1", "ad_click", "c3", 4, campaign="Retarget"),
            event("actor_1", "payment", "p1", 3, rub="5000"),
            event("actor_1", "refund", "r1", 2, rub="-500"),
        ])
        report = data.summarize(source, minimum=1)
        summary = report["summary"]
        self.assertEqual(summary["net_deposits_rub"], "4500.00")
        first = {(row["campaign"], row["kind"]): row for row in summary["attribution"]["first"]}
        last = {(row["campaign"], row["kind"]): row for row in summary["attribution"]["last"]}
        assist = {(row["campaign"], row["kind"]): row for row in summary["attribution"]["assist"]}
        self.assertEqual(first[("Search", "payment")]["amount_rub"], "4500.00")
        self.assertEqual(last[("Retarget", "payment")]["amount_rub"], "4500.00")
        # Вспомогательное касание: Search был до последнего Retarget.
        self.assertEqual(assist[("Search", "payment")]["amount_rub"], "4500.00")
        self.assertEqual(summary["attribution"]["unattributed"], {})
        self.assertIn("do not sum", summary["attribution"]["note"])

    def test_unattributed_payment_reported_separately(self):
        source = export([
            event("actor_1", "payment", "p1", 1, rub="1000"),
            event("actor_2", "ad_click", "c1", 3, campaign="Search"),
            event("actor_2", "payment", "p2", 1, rub="2000"),
        ])
        report = data.summarize(source, minimum=1)
        summary = report["summary"]
        self.assertEqual(summary["attribution"]["unattributed"]["payment"]["actors"], 1)
        self.assertEqual(summary["attribution"]["unattributed"]["payment"]["amount_rub"], "1000.00")
        self.assertEqual(summary["net_deposits_rub"], "3000.00")

    def test_duplicate_event_is_idempotent_and_conflict_rejected(self):
        events = [event("actor_1", "payment", "p1", 1, rub="1000")]
        report = data.summarize(export(events + events), minimum=1)
        self.assertEqual(report["summary"]["net_deposits_rub"], "1000.00")
        with self.assertRaises(data.ExportError):
            data.summarize(export(events + [event("actor_1", "payment", "p1", 1, rub="2000")]), minimum=1)

    def test_forbidden_personal_fields_rejected(self):
        with self.assertRaises(data.ExportError):
            data.summarize(export([{**event("actor_1", "signup", "s1", 1), "email": "a@b.c"}]), minimum=1)
        with self.assertRaises(data.ExportError):
            data.summarize(export([event("a@b.c", "signup", "s1", 1)]), minimum=1)

    def test_refund_and_zero_denominator(self):
        source = export([
            event("actor_1", "payment", "p1", 3, rub="1000"),
            event("actor_1", "refund", "r1", 2, rub="-1000"),
        ])
        report = data.summarize(source, minimum=1)
        self.assertEqual(report["summary"]["net_deposits_rub"], "0.00")
        # Нет плательщиков — CAC не определён, а не ноль.
        empty = data.summarize(export([event("actor_1", "signup", "s1", 1)]), minimum=1, spend_rub="1000")
        self.assertIsNone(empty["summary"]["cac_rub"])
        self.assertEqual(empty["summary"]["cac_reason"], "no_payers")

    def test_repeat_purchase_and_ltv(self):
        source = export([
            event("actor_1", "payment", "p1", 10, rub="1000"),
            event("actor_1", "payment", "p2", 5, rub="3000"),
            event("actor_2", "payment", "p3", 4, rub="2000"),
        ])
        summary = data.summarize(source, minimum=1, spend_rub="4000", as_of="2026-12-20")["summary"]
        self.assertEqual(summary["net_deposits_rub"], "6000.00")
        self.assertEqual(summary["actors_by_event"]["first_payment"], 2)
        self.assertEqual(summary["actors_by_event"]["repeat_payment"], 1)
        self.assertEqual(summary["cac_rub"], "2000.00")
        self.assertEqual(summary["ltv_observed_rub"], "3000.00")
        self.assertIn("not a lifetime forecast", summary["ltv_basis"])

    def test_retention_by_completed_window(self):
        events = []
        for index in range(3):
            actor = f"actor_{index}"
            events.append(event(actor, "payment", f"p{index}", 40, rub="1000"))
            events.append(event(actor, "api_request", f"a{index}", 39))
        summary = data.summarize(export(events), minimum=2, as_of="2026-12-20")["summary"]
        self.assertEqual(summary["retention"]["d1"]["eligible_actors"], 3)
        self.assertEqual(summary["retention"]["d1"]["rate"], 1.0)
        self.assertEqual(summary["retention"]["d7"]["rate"], 1.0)

    def test_costs_profit_and_unavailable_markers(self):
        base = [event(f"actor_{i}", "payment", f"p{i}", 5, rub="1000") for i in range(2)]
        missing = data.summarize(export(base), minimum=2)["summary"]
        self.assertIsNone(missing["actual_costs_rub"])
        self.assertIsNone(missing["profit_rub"])
        self.assertIsNone(missing["service_revenue_rub"])
        present = data.summarize(export(base, actual_costs_rub="500", usage_revenue_rub="1500"), minimum=2)["summary"]
        self.assertEqual(present["actual_costs_rub"], "500.00")
        self.assertEqual(present["service_revenue_rub"], "1500.00")
        self.assertEqual(present["profit_rub"], "1000.00")

    def test_company_payments_are_separate(self):
        source = export([
            event("company_1", "company_payment", "cp1", 3, rub="10000"),
            event("company_1", "company_refund", "cr1", 2, rub="-1000"),
            event("company_1", "b2b_lead", "l1", 4),
            event("company_1", "b2b_invoice", "i1", 3),
        ], sources={"b2b": {"status": "connected"}})
        summary = data.summarize(source, minimum=1)["summary"]
        self.assertEqual(summary["net_deposits_rub"], None)
        self.assertEqual(summary["net_company_deposits_rub"], "9000.00")
        self.assertEqual(summary["b2b_sales"]["status"], "connected")
        self.assertEqual(summary["actors_by_event"]["b2b_lead"], 1)

    def test_published_report_rejects_banned_fields(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "aggregate.json"
            report = data.summarize(export([event("actor_1", "signup", "s1", 1)]), minimum=1)
            report["summary"]["email"] = "a@b.c"
            path.write_text(json.dumps(report), encoding="utf-8")
            with self.assertRaises(ValueError):
                data.published_report(path)

    def test_publish_atomic_and_schema(self):
        with tempfile.TemporaryDirectory() as directory:
            os.environ["ORR_MARKETING_STATE"] = directory
            output = Path(directory) / "aggregates" / "aggregate.json"
            report = publish.publish(export([event("actor_1", "signup", "s1", 1)]), output, minimum=1)
            self.assertEqual(report["schema"], data.SCHEMA)
            self.assertTrue(output.exists())
            loaded = data.published_report(output)
            self.assertEqual(loaded["schema"], data.SCHEMA)

    def test_period_validation(self):
        with self.assertRaises(data.ExportError):
            data.summarize({"schema": data.EXPORT_SCHEMA, "period": {"from": "2026-12-20", "to": "2026-12-01"}, "events": []})
        with self.assertRaises(data.ExportError):
            data.summarize({"schema": "bad", "period": {"from": "2026-11-01", "to": "2026-12-01"}, "events": []})


if __name__ == "__main__":
    unittest.main()
