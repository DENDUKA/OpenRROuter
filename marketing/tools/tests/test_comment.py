import subprocess
import sys
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import comment


class CommentTests(unittest.TestCase):
    def test_codex_unavailable_marks_skip(self):
        with mock.patch("shutil.which", return_value=None):
            result = comment.codex_comment({"period": "2026-12-21"})
        self.assertEqual(result, {"status": "skipped", "reason": "codex_cli_unavailable"})

    def test_valid_json_is_parsed(self):
        completed = subprocess.CompletedProcess(["codex"], 0, 'service line\n{"comment": "Данных мало"}', "")
        with mock.patch("shutil.which", return_value="codex"):
            result = comment.codex_comment({"period": "2026-12-21"}, runner=lambda *a, **k: completed)
        self.assertEqual(result, {"status": "ok", "comment": "Данных мало"})

    def test_timeout_and_bad_output_and_nonzero_exit(self):
        with mock.patch("shutil.which", return_value="codex"):
            def timeout(*args, **kwargs):
                raise subprocess.TimeoutExpired(args, kwargs.get("timeout", 1))
            self.assertEqual(comment.codex_comment({}, runner=timeout), {"status": "skipped", "reason": "timeout"})
            completed = subprocess.CompletedProcess(["codex"], 0, "not json", "")
            self.assertEqual(comment.codex_comment({}, runner=lambda *a, **k: completed),
                             {"status": "skipped", "reason": "invalid_response"})
            failed = subprocess.CompletedProcess(["codex"], 7, "", "error")
            self.assertEqual(comment.codex_comment({}, runner=lambda *a, **k: failed),
                             {"status": "skipped", "reason": "codex_exit_7"})

    def test_prompt_contains_only_aggregates(self):
        captured = {}
        def runner(args, **kwargs):
            captured.update(kwargs)
            return subprocess.CompletedProcess(args, 0, '{"comment": "ok"}', "")
        with mock.patch("shutil.which", return_value="codex"):
            comment.codex_comment({
                "period": "2026-12-21", "overall": "ok",
                "sources": [{"source": "direct_campaigns", "status": "ok", "detail": "secret"}],
            }, runner=runner)
        prompt = captured["input"]
        self.assertIn("direct_campaigns", prompt)
        self.assertNotIn("secret", prompt)
        self.assertIn("Не предлагай менять бюджеты", prompt)


if __name__ == "__main__":
    unittest.main()
