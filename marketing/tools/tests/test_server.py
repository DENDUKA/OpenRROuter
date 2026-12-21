import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import data
import server


class ServerCase(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        os.environ["ORR_MARKETING_STATE"] = self._tmp.name
        os.environ["YD_OAUTH_TOKEN"] = "test-token"
        os.environ["YD_METRIKA_TOKEN"] = "test-metrika"
        os.environ.pop("ORR_GOOGLE_SHEETS_TOKEN", None)
        os.environ.pop("ORR_WORDSTAT_ENABLED", None)
        os.environ.pop("ORR_WORDSTAT_KEY", None)
        os.environ.pop("ORR_WORDSTAT_FOLDER", None)

    def tearDown(self):
        os.environ.pop("ORR_MARKETING_STATE", None)
        for name in ("YD_OAUTH_TOKEN", "YD_METRIKA_TOKEN", "ORR_GOOGLE_SHEETS_TOKEN",
                     "ORR_WORDSTAT_ENABLED", "ORR_WORDSTAT_KEY", "ORR_WORDSTAT_FOLDER"):
            os.environ.pop(name, None)
        self._tmp.cleanup()


class ToolListTests(ServerCase):
    def test_tools_have_strict_schemas_and_no_write_execution(self):
        result = server.dispatch("tools/list", {})
        names = {tool["name"] for tool in result["tools"]}
        self.assertTrue({"direct_campaigns", "metrika_goals", "metrika_visits", "sheet_expenses",
                         "rawrter_analytics", "marketing_task_create", "marketing_change_propose",
                         "marketing_draft_validate"} <= names)
        forbidden = {"apply_change", "approve_change", "set_budget", "create_campaign", "send_report"}
        self.assertTrue(names.isdisjoint(forbidden))
        for tool in result["tools"]:
            self.assertFalse(tool["inputSchema"].get("additionalProperties", True))
        self.assertTrue(server.dispatch("initialize", {"protocolVersion": "2024-11-05"})["serverInfo"]["name"] == "orr-marketing")
        self.assertEqual(server.dispatch("ping", {}), {})

    def test_argument_validation(self):
        response = server.dispatch("tools/call", {"name": "metrika_visits", "arguments": {"start": "2026-12-01"}})
        self.assertTrue(response.get("isError"))
        response = server.dispatch("tools/call", {"name": "metrika_visits", "arguments": {
            "start": "2026-12-01", "end": "2026-12-02", "login": "other"}})
        self.assertTrue(response.get("isError"))
        self.assertIn("unexpected arguments", response["content"][0]["text"])
        response = server.dispatch("tools/call", {"name": "unknown_tool", "arguments": {}})
        self.assertTrue(response.get("isError"))

    def test_direct_only_read_and_fixed_selection(self):
        captured = {}
        def fake_request(url, token, body=None, scheme="Bearer", headers=None, **kwargs):
            captured.update({"url": url, "token": token, "body": body, "scheme": scheme})
            return {"result": {"Campaigns": [{"Id": 1, "Name": "Draft", "State": "OFF", "Status": "DRAFT", "Type": "TEXT_CAMPAIGN"}]}}
        with mock.patch.object(server, "request", side_effect=fake_request):
            result = server.direct_campaigns()
        self.assertEqual(result["cabinet"], "denduka")
        self.assertEqual(len(result["Campaigns"]), 1)
        self.assertEqual(captured["url"], "https://api.direct.yandex.com/json/v5/campaigns")
        self.assertEqual(captured["body"]["method"], "get")
        self.assertEqual(captured["body"]["params"]["SelectionCriteria"], {})
        self.assertNotIn("login", captured["body"]["params"])
        with mock.patch.object(server, "request", return_value={"error": {"error_code": 52}}):
            with self.assertRaises(ValueError):
                server.direct_campaigns()

    def test_metrika_goals_and_visits(self):
        with mock.patch.object(server, "request", return_value={"goals": [{"id": 1, "name": "signup", "type": "action", "extra": "x"}]}) as request:
            result = server.metrika_goals()
        self.assertEqual(result["counter_id"], 111582266)
        self.assertEqual(result["goals"], [{"id": 1, "name": "signup", "type": "action"}])
        self.assertEqual(request.call_args.kwargs["scheme"], "OAuth")
        with mock.patch.object(server, "request", return_value={"totals": [10, 8], "sampled": True, "sample_share": 0.5, "query": {}}):
            visits = server.metrika_visits("2026-12-01", "2026-12-07")
        self.assertEqual(visits["totals"], [10, 8])
        self.assertTrue(visits["sampled"])
        for start, end in (("2026-12-07", "2026-12-01"), ("2024-01-01", "2026-12-31"), ("bad", "2026-12-01")):
            with self.assertRaises(ValueError):
                server.metrika_visits(start, end)

    def test_metrika_token_falls_back_to_shared_token(self):
        os.environ.pop("YD_METRIKA_TOKEN")
        captured = {}
        def fake_request(url, token, scheme="Bearer", **kwargs):
            captured.update({"token": token, "scheme": scheme})
            return {"goals": []}
        with mock.patch.object(server, "request", side_effect=fake_request):
            server.metrika_goals()
        self.assertEqual(captured, {"token": "test-token", "scheme": "OAuth"})

    def test_sheet_requires_token_and_fixed_range(self):
        with self.assertRaises(ValueError):
            server.sheet_expenses()
        os.environ["ORR_GOOGLE_SHEETS_TOKEN"] = "sheet-token"
        captured = {}
        def fake_request(url, token, **kwargs):
            captured.update({"url": url, "token": token})
            return {"range": "Закупки!A1:P2000", "values": [["h"]]}
        with mock.patch.object(server, "request", side_effect=fake_request):
            result = server.sheet_expenses()
        self.assertEqual(result["range"], "Закупки!A1:P2000")
        import urllib.parse
        self.assertIn("'Закупки'!A1:P2000", urllib.parse.unquote(captured["url"]))
        self.assertEqual(server.TOOLS["sheet_expenses"]["schema"]["properties"], {})
        self.assertEqual(server.TOOLS["sheet_monthly"]["schema"]["properties"], {})

    def test_wordstat_disabled_until_limit_approved(self):
        with self.assertRaises(ValueError) as error:
            server.wordstat_top("api")
        self.assertIn("disabled", str(error.exception))
        os.environ["ORR_WORDSTAT_ENABLED"] = "1"
        os.environ["ORR_WORDSTAT_KEY"] = "wordstat-key"
        os.environ["ORR_WORDSTAT_FOLDER"] = "folder"
        captured = {}
        def fake_request(url, token, body=None, scheme="Bearer", **kwargs):
            captured.update({"url": url, "body": body, "scheme": scheme, "token": token})
            return {"topRequests": []}
        with mock.patch.object(server, "request", side_effect=fake_request):
            server.wordstat_top("api")
        self.assertEqual(captured["scheme"], "Api-Key")
        self.assertEqual(captured["body"]["regions"], ["225"])
        self.assertEqual(captured["body"]["folderId"], "folder")

    def test_rawrter_analytics_reads_only_published_aggregate(self):
        with self.assertRaises(ValueError):
            server.rawrter_analytics()
        source = {
            "schema": data.EXPORT_SCHEMA,
            "period": {"from": "2026-11-01", "to": "2026-12-20"},
            "events": [{"actor": "actor_1", "kind": "signup", "event_id": "s1", "at": "2026-12-01T10:00:00+00:00"}],
        }
        report = data.summarize(source, minimum=1)
        path = Path(self._tmp.name) / "aggregates" / "aggregate.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(report), encoding="utf-8")
        self.assertEqual(server.rawrter_analytics()["schema"], data.SCHEMA)

    def test_source_status_has_no_secret_values(self):
        status = server.source_status()
        serialized = json.dumps(status)
        self.assertNotIn("test-token", serialized)
        self.assertNotIn("test-metrika", serialized)
        self.assertTrue(status["credentials_present"]["YD_OAUTH_TOKEN"])
        self.assertFalse(status["credentials_present"]["ORR_GOOGLE_SHEETS_TOKEN"])

    def test_tls_context_caps_at_1_2(self):
        import ssl
        context = server._tls_context()
        self.assertEqual(context.maximum_version, ssl.TLSVersion.TLSv1_2)
        self.assertTrue(context.check_hostname)
        self.assertEqual(context.verify_mode, ssl.CERT_REQUIRED)


if __name__ == "__main__":
    unittest.main()
