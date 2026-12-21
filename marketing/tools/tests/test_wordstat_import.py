import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import wordstat_import
from openpyxl import Workbook


class WordstatImportTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self._tmp.name)

    def tearDown(self):
        self._tmp.cleanup()

    def test_csv_import_sorted_and_meta_preserved(self):
        path = self.dir / "sample.csv"
        path.write_text("Фраза;Показы\nнейросеть api;1200\nllm через api;250\nнейросеть api;1200\n", encoding="utf-8-sig")
        result = wordstat_import.parse_wordstat(path, region="Россия", period="2026-12-01..2026-12-21")
        self.assertEqual(result["region"], "Россия")
        self.assertEqual(result["period"], "2026-12-01..2026-12-21")
        self.assertEqual([item["shows"] for item in result["queries"]], [1200, 1200, 250])
        self.assertEqual(result["total_shows"], 2650)
        self.assertIn("не запрос к платному API", result["note"])

    def test_tsv_and_xlsx(self):
        tsv = self.dir / "sample.tsv"
        tsv.write_text("Поисковый запрос\tЧисло показов\napi для компаний\t99\n", encoding="utf-8")
        self.assertEqual(wordstat_import.parse_wordstat(tsv, region="225", period="2026-12")["total_shows"], 99)
        workbook = Workbook()
        sheet = workbook.active
        sheet.append(["Фраза", "Показы"])
        sheet.append(["api ключ", "15"])
        xlsx = self.dir / "sample.xlsx"
        workbook.save(xlsx)
        result = wordstat_import.parse_wordstat(xlsx, region="225", period="2026-12")
        self.assertEqual(result["queries"], [{"phrase": "api ключ", "shows": 15}])
        self.assertEqual(result["source"], "wordstat_export_import")

    def test_errors(self):
        bad_header = self.dir / "bad.csv"
        bad_header.write_text("a,b\n1,2\n", encoding="utf-8")
        with self.assertRaises(wordstat_import.WordstatError):
            wordstat_import.parse_wordstat(bad_header, region="225", period="2026-12")
        bad_value = self.dir / "value.csv"
        bad_value.write_text("Фраза,Показы\napi,много\n", encoding="utf-8")
        with self.assertRaises(wordstat_import.WordstatError):
            wordstat_import.parse_wordstat(bad_value, region="225", period="2026-12")
        negative = self.dir / "negative.csv"
        negative.write_text("Фраза,Показы\napi,-1\n", encoding="utf-8")
        with self.assertRaises(wordstat_import.WordstatError):
            wordstat_import.parse_wordstat(negative, region="225", period="2026-12")
        good = self.dir / "good.csv"
        good.write_text("Фраза,Показы\napi,1\n", encoding="utf-8")
        with self.assertRaises(wordstat_import.WordstatError):
            wordstat_import.parse_wordstat(good, region="", period="2026-12")


if __name__ == "__main__":
    unittest.main()
