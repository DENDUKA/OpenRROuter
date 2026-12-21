import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import banner


class BannerTests(unittest.TestCase):
    def test_renders_svg_and_escapes_text(self):
        svg = banner.render(
            "API для LLM <без переплат>",
            subtitle="Один ключ к моделям",
            badge="RAWRTER",
            footer="openrussia.ru",
        )
        self.assertIn('width="1200" height="628"', svg)
        self.assertIn("API для LLM", svg)
        self.assertIn("&lt;без", svg)
        self.assertNotIn("{{", svg)
        self.assertNotIn("<без", svg)
        self.assertIn("Один ключ к моделям", svg)

    def test_wraps_title_into_two_lines(self):
        line1, line2 = banner._wrap_two_lines("Корпоративный API для вашей команды и задач")
        self.assertTrue(line1)
        self.assertTrue(line2)
        self.assertLessEqual(len(line1), banner.TITLE_LIMIT)
        self.assertLessEqual(len(line2), banner.TITLE_LIMIT)

    def test_rejects_bad_inputs(self):
        with self.assertRaises(ValueError):
            banner.render("")
        with self.assertRaises(ValueError):
            banner.render("x" * 71)
        with self.assertRaises(ValueError):
            banner.render("Заголовок", width=100)
        with self.assertRaises(ValueError):
            banner.render(" ".join(["оченьдлинноеслово"] * 3))

    def test_cli_writes_file_and_reports_error(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp) / "banner.svg"
            code = banner.main(["--title", "API для LLM", "--subtitle", "Один ключ", "--footer", "openrussia.ru", "--output", str(out)])
            self.assertEqual(code, 0)
            self.assertTrue(out.exists())
            self.assertIn("API для LLM", out.read_text(encoding="utf-8"))
            bad = Path(tmp) / "bad.svg"
            code = banner.main(["--title", "", "--output", str(bad)])
            self.assertEqual(code, 2)
            self.assertFalse(bad.exists())


if __name__ == "__main__":
    unittest.main()
