import sys
import unittest
from decimal import Decimal
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import expenses


class AllocationTests(unittest.TestCase):
    def test_example_3100_over_31_days_across_months(self):
        parts = expenses.allocate_cents(310000, __import__("datetime").date(2026, 1, 22), __import__("datetime").date(2026, 2, 21))
        self.assertEqual(parts, [("2026-01", 100000), ("2026-02", 210000)])

    def test_remainder_preserves_total(self):
        from datetime import date
        parts = expenses.allocate_cents(10000, date(2026, 1, 25), date(2026, 3, 5))
        self.assertEqual(sum(amount for _, amount in parts), 10000)
        self.assertEqual([month for month, _ in parts], ["2026-01", "2026-02", "2026-03"])

    def test_refund_is_negative_and_sum_preserved(self):
        from datetime import date
        parts = expenses.allocate_cents(-310000, date(2026, 1, 22), date(2026, 2, 21))
        self.assertEqual(parts, [("2026-01", -100000), ("2026-02", -210000)])

    def test_invalid_period_rejected(self):
        from datetime import date
        with self.assertRaises(expenses.ExpenseError):
            expenses.allocate_cents(100, date(2026, 2, 1), date(2026, 1, 1))


class ReportTests(unittest.TestCase):
    def base_row(self, **overrides):
        row = {
            "operation_id": "OP-1",
            "operation_date": "2026-01-22",
            "supplier": "S1",
            "subscription": "SUB1",
            "period_start": "2026-01-22",
            "period_end": "2026-02-21",
            "kind": "subscription",
            "operation_type": "purchase",
            "amount": "3100",
            "currency": "RUB",
            "actual_rub": "3100",
        }
        row.update(overrides)
        return row

    def test_subscription_allocation_and_supplier_summary(self):
        report = expenses.build_report([self.base_row()])
        self.assertEqual(report["months"]["2026-01"]["subscription_rub"], "1000.00")
        self.assertEqual(report["months"]["2026-02"]["subscription_rub"], "2100.00")
        self.assertEqual(report["suppliers"]["S1"]["2026-01"], "1000.00")
        self.assertEqual(report["totals"], {"subscription": "3100.00"})
        self.assertTrue(report["checks"]["all_purchases_allocated"])

    def test_duplicate_operation_flagged_and_skipped(self):
        report = expenses.build_report([self.base_row(), self.base_row()])
        self.assertEqual(report["duplicates"], ["OP-1"])
        self.assertFalse(report["checks"]["no_duplicates"])
        self.assertEqual(report["rows"], 1)

    def test_missing_fx_not_zero(self):
        report = expenses.build_report([self.base_row(currency="USD", actual_rub=None, fx_rate=None)])
        self.assertFalse(report["checks"]["no_missing_fx"])
        self.assertNotIn("2026-01", report["months"])
        self.assertIn("missing_rub_amount_or_fx_rate", [item["check"] for item in report["problems"]])

    def test_infrastructure_reported_separately(self):
        report = expenses.build_report([
            self.base_row(),
            self.base_row(
                operation_id="INF-1", kind="infrastructure", supplier="Host",
                subscription="", period_start=None, period_end=None,
                operation_date="2026-02-01", actual_rub="500",
            ),
        ])
        self.assertEqual(report["months"]["2026-02"]["subscription_rub"], "2100.00")
        self.assertEqual(report["months"]["2026-02"]["infrastructure_rub"], "500.00")
        self.assertEqual(report["totals"]["infrastructure"], "500.00")

    def test_repeat_purchase_accumulates(self):
        report = expenses.build_report([
            self.base_row(),
            self.base_row(operation_id="OP-2", operation_date="2026-02-01", period_start="2026-02-01", period_end="2026-02-28", actual_rub="2800"),
        ])
        self.assertEqual(report["suppliers"]["S1"]["2026-02"], "4900.00")

    def test_refund_and_unknown_fields(self):
        report = expenses.build_report([self.base_row(operation_type="refund", actual_rub="3100")])
        self.assertEqual(report["months"]["2026-01"]["subscription_rub"], "-1000.00")
        with self.assertRaises(expenses.ExpenseError):
            expenses.parse_row({**self.base_row(), "email": "a@b.c"})

    def test_zero_days_rejected_and_currency_conversion(self):
        with self.assertRaises(expenses.ExpenseError):
            expenses.parse_row(self.base_row(period_start="2026-02-01", period_end="2026-01-01"))
        row = expenses.parse_row(self.base_row(currency="USD", amount="100", actual_rub=None, fx_rate="90", commission_rub="10"))
        self.assertEqual(row.actual_rub, Decimal("9010.00"))

    def test_sheet_structure_headers(self):
        self.assertEqual(expenses.SHEETS["Закупки"]["headers"][0], "Номер операции")
        self.assertIn("Фактически списано ₽ с комиссией", expenses.SHEETS["Закупки"]["headers"])
        self.assertIn("Сумма ₽", expenses.SHEETS["Расходы по месяцам"]["headers"])
        self.assertEqual(expenses.SHEETS["Сводка"]["headers"][0], "Месяц")


if __name__ == "__main__":
    unittest.main()
