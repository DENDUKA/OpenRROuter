import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import sheet_structure


class SheetStructureTests(unittest.TestCase):
    def test_formulas_use_russian_argument_separator(self):
        for formula in (
            sheet_structure.purchase_check(2),
            sheet_structure.monthly_check(2),
            sheet_structure.summary_rows()[0][1],
            sheet_structure.summary_rows()[0][4],
        ):
            self.assertTrue(formula.startswith("="))
            self.assertIn(";", formula)
            self.assertNotIn(",", formula)
            self.assertEqual(formula.count("("), formula.count(")"))

    def test_headers_match_contract(self):
        self.assertEqual(len(sheet_structure.PURCHASE_HEADERS), 16)
        self.assertEqual(sheet_structure.PURCHASE_HEADERS[14], "Проверка")
        self.assertEqual(sheet_structure.MONTHLY_HEADERS[5], "Сумма ₽")
        self.assertEqual(sheet_structure.SUMMARY_HEADERS[7], "Проверка полноты")

    def test_purchase_tsv_shape(self):
        text = sheet_structure.build_purchases(rows=3)
        lines = text.splitlines()
        self.assertEqual(len(lines), 4)
        self.assertEqual(len(lines[0].split("\t")), 16)
        self.assertTrue(lines[1].split("\t")[14].startswith("=IF("))

    def test_summary_months_are_text_and_cover_period(self):
        lines = sheet_structure.build_summary().splitlines()
        self.assertTrue(lines[1].split("\t")[0].startswith("'2026-01"))
        months = [line.split("\t")[0] for line in lines[1:37]]
        self.assertEqual(months[0], "'2026-01")
        self.assertEqual(months[-1], "'2028-12")
        self.assertEqual(len(months), 36)


if __name__ == "__main__":
    unittest.main()
