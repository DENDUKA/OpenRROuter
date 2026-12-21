"""Общий stdio MCP-адаптер маркетинга Rawrter (Codex и DSH).

Жёсткие границы:
* кабинет, счётчик и книга зашиты; выбрать другой кабинет нельзя;
* секреты читаются только из окружения (их выставляет launch.ps1 из DPAPI);
* наружу нет произвольного HTTP, SQL, путей и токенов;
* Директ используется только для чтения; изменения — локальные черновики и
  запросы на согласование, которые утверждает владелец отдельным CLI.
"""
from __future__ import annotations

import json
import os
import ssl
import sys
import urllib.error
import urllib.parse
import urllib.request
from datetime import date, datetime, timezone
from pathlib import Path
from typing import Any

import approvals
import data as marketing_data
import wordstat_budget
import workflow
from paths import BOOK, CABINET, COUNTER, ensure_state, feature_enabled, state_dir

SCHEMA_VERSION = "1.0.0"
MAX_RESPONSE_BYTES = 8 * 1024 * 1024
ALLOWED_SHEET_RANGES = {
    "purchases": "'Закупки'!A1:P2000",
    "monthly": "'Расходы по месяцам'!A1:H5000",
    "summary": "'Сводка'!A1:H500",
}
READ_ONLY_TOOLS = {
    "direct_campaigns", "metrika_goals", "metrika_visits", "sheet_expenses", "sheet_monthly",
    "sheet_summary", "wordstat_top", "rawrter_analytics", "marketing_source_status",
    "marketing_task_list", "marketing_task_get", "marketing_journal_list",
    "marketing_report_read", "marketing_draft_list", "marketing_change_get",
    "marketing_delivery_list", "marketing_draft_validate",
}


def _tls_context() -> ssl.SSLContext:
    # В некоторых локальных сетях TLS 1.3 к API Директа висит на handshake;
    # TLS 1.2 работает стабильно. Это не ослабляет проверку сертификата.
    context = ssl.create_default_context()
    context.maximum_version = ssl.TLSVersion.TLSv1_2
    return context


def credential(name: str, fallback: str | None = None) -> str:
    value = os.getenv(name)
    if not value and fallback:
        value = os.getenv(fallback)
    if not value:
        raise ValueError(f"credential {name} unavailable")
    return value


def request(
    url: str,
    token: str,
    body: Any = None,
    scheme: str = "Bearer",
    headers: dict[str, str] | None = None,
) -> Any:
    request_headers = {
        "Authorization": f"{scheme} {token}",
        "Accept": "application/json",
        "User-Agent": "orr-marketing-adapter/1.0",
        "Accept-Language": "ru",
    }
    if headers:
        request_headers.update(headers)
    if body is not None:
        request_headers["Content-Type"] = "application/json"
    request_object = urllib.request.Request(
        url,
        json.dumps(body, ensure_ascii=False).encode("utf-8") if body is not None else None,
        request_headers,
    )
    try:
        with urllib.request.urlopen(request_object, timeout=40, context=_tls_context()) as response:
            payload = response.read(MAX_RESPONSE_BYTES + 1)
    except urllib.error.HTTPError as error:
        raise ValueError(f"upstream HTTP {error.code}") from None
    except urllib.error.URLError as error:
        reason = error.reason
        if isinstance(reason, TimeoutError) or "timed out" in str(reason).lower():
            raise ValueError("upstream timeout") from None
        raise ValueError(f"upstream network error: {type(reason).__name__}") from None
    except TimeoutError:
        raise ValueError("upstream timeout") from None
    if len(payload) > MAX_RESPONSE_BYTES:
        raise ValueError("upstream response size exceeded")
    try:
        return json.loads(payload)
    except json.JSONDecodeError:
        raise ValueError("upstream returned invalid JSON") from None


# ------------------------------------------------------------------ read sources

def direct_campaigns() -> dict[str, Any]:
    data = request(
        "https://api.direct.yandex.com/json/v5/campaigns",
        credential("YD_OAUTH_TOKEN"),
        {
            "method": "get",
            "params": {
                "SelectionCriteria": {},
                "FieldNames": ["Id", "Name", "State", "Status", "Type"],
                "Page": {"Limit": 1000},
            },
        },
        headers={"Content-Type": "application/json; charset=utf-8"},
    )
    if not isinstance(data, dict):
        raise ValueError("unexpected Direct response")
    if "error" in data:
        raise ValueError(f"Direct API error {data['error'].get('error_code', '?')}")
    result = data.get("result")
    if not isinstance(result, dict) or not isinstance(result.get("Campaigns", []), list):
        raise ValueError("unexpected Direct payload")
    return {
        "cabinet": CABINET,
        "checked_at": datetime.now(timezone.utc).isoformat(),
        "Campaigns": result.get("Campaigns", []),
    }


def metrika_goals() -> dict[str, Any]:
    data = request(
        f"https://api-metrika.yandex.net/management/v1/counter/{COUNTER}/goals",
        credential("YD_METRIKA_TOKEN", fallback="YD_OAUTH_TOKEN"),
        scheme="OAuth",
    )
    if not isinstance(data, dict) or not isinstance(data.get("goals"), list):
        raise ValueError("unexpected Metrika goals response")
    return {
        "counter_id": COUNTER,
        "checked_at": datetime.now(timezone.utc).isoformat(),
        "goals": [
            {key: goal.get(key) for key in ("id", "name", "type")}
            for goal in data["goals"]
        ],
    }


def metrika_visits(start: str, end: str) -> dict[str, Any]:
    try:
        lower, upper = date.fromisoformat(start), date.fromisoformat(end)
    except (TypeError, ValueError):
        raise ValueError("expected YYYY-MM-DD dates") from None
    if upper < lower:
        raise ValueError("end date before start date")
    if (upper - lower).days > 366:
        raise ValueError("expected a date range of up to 367 days")
    query = urllib.parse.urlencode({
        "ids": COUNTER,
        "date1": start,
        "date2": end,
        "metrics": "ym:s:visits,ym:s:users",
        "accuracy": "full",
    })
    data = request(
        f"https://api-metrika.yandex.net/stat/v1/data?{query}",
        credential("YD_METRIKA_TOKEN", fallback="YD_OAUTH_TOKEN"),
        scheme="OAuth",
    )
    if not isinstance(data, dict):
        raise ValueError("unexpected Metrika stat response")
    return {
        "counter_id": COUNTER,
        "start": start,
        "end": end,
        "totals": data.get("totals"),
        "sampled": data.get("sampled"),
        "sample_share": data.get("sample_share"),
        "query": data.get("query"),
        "timezone_note": "даты интерпретируются в часовом поясе счётчика; проверяйте его в отчёте",
    }


def _read_sheet(kind: str) -> dict[str, Any]:
    book = os.getenv("ORR_GOOGLE_SHEETS_BOOK", BOOK)
    if book != BOOK:
        raise ValueError("book is fixed")
    cell_range = ALLOWED_SHEET_RANGES[kind]
    encoded = urllib.parse.quote(cell_range, safe="")
    return request(
        f"https://sheets.googleapis.com/v4/spreadsheets/{BOOK}/values/{encoded}?valueRenderOption=UNFORMATTED_VALUE",
        credential("ORR_GOOGLE_SHEETS_TOKEN"),
    )


def sheet_expenses() -> dict[str, Any]:
    return _read_sheet("purchases")


def sheet_monthly() -> dict[str, Any]:
    return _read_sheet("monthly")


def sheet_summary() -> dict[str, Any]:
    return _read_sheet("summary")


def wordstat_enabled() -> bool:
    return feature_enabled("wordstat_api_enabled", "ORR_WORDSTAT_ENABLED")


def wordstat_top(phrase: str) -> dict[str, Any]:
    if not isinstance(phrase, str) or not 1 <= len(phrase.strip()) <= 150:
        raise ValueError("expected a phrase with 1 to 150 characters")
    if not wordstat_enabled():
        raise ValueError("Wordstat API is disabled until billing/limit is approved; use export import")
    key = credential("ORR_WORDSTAT_KEY")
    folder = credential("ORR_WORDSTAT_FOLDER")
    path = "https://searchapi.api.cloud.yandex.net/v2/wordstat/topRequests"
    reservation = wordstat_budget.reserve("top_requests")
    try:
        data = request(
            path,
            key,
            {
                "folderId": folder,
                "phrase": phrase,
                "regions": ["225"],
                "numPhrases": "20",
            },
            scheme="Api-Key",
        )
    except Exception as error:  # noqa: BLE001
        message = str(error)
        if isinstance(error, ValueError) and message.startswith("upstream HTTP "):
            code = message.rsplit(" ", 1)[-1]
            # 4xx — запрос отклонён до выполнения, плата не взимается; 5xx/сеть — неизвестно.
            status = "released" if code in ("400", "401", "403", "404", "429") else "unknown"
            wordstat_budget.settle(reservation, status, f"HTTP {code}")
        else:
            wordstat_budget.settle(reservation, "unknown", type(error).__name__)
        raise
    if not isinstance(data, dict):
        wordstat_budget.settle(reservation, "charged", "response received")
        raise ValueError("unexpected Wordstat response")
    wordstat_budget.settle(reservation, "charged", "topRequests ok")
    return {
        "source": "wordstat_api",
        "region": "225",
        "phrase": phrase,
        "data": data,
        "cost_rub": format(wordstat_budget.PRICES_RUB["top_requests"], "f"),
        "budget": wordstat_budget.budget_status(),
    }


def rawrter_analytics() -> dict[str, Any]:
    ensure_state()
    path = state_dir() / "aggregates" / "aggregate.json"
    if not path.exists():
        raise ValueError("aggregate is not published")
    return marketing_data.published_report(path)


def source_status() -> dict[str, Any]:
    state = ensure_state()
    last_health = None
    try:
        report = state / "reports" / datetime.now().astimezone().date().isoformat() / "health.json"
        if report.exists():
            payload = json.loads(report.read_text(encoding="utf-8"))
            last_health = {
                "period": payload.get("period"),
                "overall": payload.get("overall"),
                "sources": [
                    {"source": item.get("source"), "status": item.get("status")}
                    for item in payload.get("sources", [])
                ],
            }
    except (OSError, json.JSONDecodeError):
        last_health = None
    aggregate = state / "aggregates" / "aggregate.json"
    return {
        "checked_at": datetime.now(timezone.utc).isoformat(),
        "credentials_present": {
            "YD_OAUTH_TOKEN": bool(os.getenv("YD_OAUTH_TOKEN")),
            "YD_METRIKA_TOKEN": bool(os.getenv("YD_METRIKA_TOKEN") or os.getenv("YD_OAUTH_TOKEN")),
            "ORR_GOOGLE_SHEETS_TOKEN": bool(os.getenv("ORR_GOOGLE_SHEETS_TOKEN")),
            "ORR_WORDSTAT_KEY": bool(os.getenv("ORR_WORDSTAT_KEY")),
            "ORR_MARKETING_BOT_INBOUND_TOKEN": bool(os.getenv("ORR_MARKETING_BOT_INBOUND_TOKEN")),
            "ORR_MARKETING_APPROVAL_KEY": bool(os.getenv("ORR_MARKETING_APPROVAL_KEY")),
        },
        "wordstat_api_enabled": wordstat_enabled(),
        "wordstat_budget": wordstat_budget.budget_status(),
        "aggregate_published": aggregate.exists(),
        "last_health": last_health,
    }


# -------------------------------------------------------------------- task tools

def _task_list(owner: str | None = None, status: str | None = None, limit: int = 50) -> list[dict[str, Any]]:
    return workflow.list_tasks(owner, status, limit)


def _draft_validate(payload: dict[str, Any]) -> dict[str, Any]:
    errors = approvals.validate_draft(payload)
    return {"valid": not errors, "errors": errors}


# ----------------------------------------------------------------- tool registry

def _object_schema(properties: dict[str, Any], required: list[str] | None = None) -> dict[str, Any]:
    return {
        "type": "object",
        "properties": properties,
        "required": required or [],
        "additionalProperties": False,
    }


TOOLS: dict[str, dict[str, Any]] = {
    "direct_campaigns": {
        "fn": direct_campaigns, "schema": _object_schema({}),
        "description": "Список кампаний Директа (только чтение, закреплённый кабинет)",
    },
    "metrika_goals": {
        "fn": metrika_goals, "schema": _object_schema({}),
        "description": "Цели счётчика Rawrter 111582266 (только чтение)",
    },
    "metrika_visits": {
        "fn": metrika_visits,
        "schema": _object_schema(
            {"start": {"type": "string", "description": "YYYY-MM-DD"},
             "end": {"type": "string", "description": "YYYY-MM-DD"}},
            ["start", "end"],
        ),
        "description": "Визиты и посетители за период с признаком выборочности",
    },
    "sheet_expenses": {
        "fn": sheet_expenses, "schema": _object_schema({}),
        "description": "Чтение финансового диапазона «Закупки» Google Таблицы",
    },
    "sheet_monthly": {
        "fn": sheet_monthly, "schema": _object_schema({}),
        "description": "Чтение диапазона «Расходы по месяцам» Google Таблицы",
    },
    "sheet_summary": {
        "fn": sheet_summary, "schema": _object_schema({}),
        "description": "Чтение диапазона «Сводка» Google Таблицы",
    },
    "wordstat_top": {
        "fn": wordstat_top,
        "schema": _object_schema({"phrase": {"type": "string"}}, ["phrase"]),
        "description": "Запросы Вордстата по России. Платно: 20 ₽ за запрос; лимит 500 ₽/мес собственных денег, сначала расходуется грант 4000 ₽ до 19.02.2027",
    },
    "rawrter_analytics": {
        "fn": rawrter_analytics, "schema": _object_schema({}),
        "description": "Опубликованные обезличенные агрегаты Rawrter",
    },
    "marketing_source_status": {
        "fn": source_status, "schema": _object_schema({}),
        "description": "Какие источники настроены и последняя техническая проверка (без секретов)",
    },
    "marketing_task_list": {
        "fn": _task_list,
        "schema": _object_schema({
            "owner": {"type": "string"}, "status": {"type": "string", "enum": list(workflow.TASK_STATUSES)},
            "limit": {"type": "integer", "minimum": 1, "maximum": 500},
        }),
        "description": "Список общих карточек задач маркетинга",
    },
    "marketing_task_get": {
        "fn": workflow.get_task,
        "schema": _object_schema({"id": {"type": "integer", "minimum": 1}}, ["id"]),
        "description": "Карточка задачи с историей, артефактами и решениями",
    },
    "marketing_task_create": {
        "fn": workflow.create_task,
        "schema": _object_schema({
            "title": {"type": "string"}, "goal": {"type": "string"},
            "owner": {"type": "string"}, "stage": {"type": "string"},
            "expected_decision": {"type": "string"}, "actor": {"type": "string"},
        }, ["title", "goal"]),
        "description": "Создать общую карточку задачи (владелец, этап, ожидаемое решение)",
    },
    "marketing_task_update": {
        "fn": workflow.update_task,
        "schema": _object_schema({
            "id": {"type": "integer"}, "version": {"type": "integer"}, "actor": {"type": "string"},
            "stage": {"type": "string"}, "status": {"type": "string", "enum": list(workflow.TASK_STATUSES)},
            "next_step": {"type": "string"}, "expected_decision": {"type": "string"},
            "add_artifact": {"type": "string"}, "decision": {"type": "string"},
        }, ["id", "version", "actor"]),
        "description": "Обновить задачу; только текущий владелец и актуальная версия",
    },
    "marketing_task_transfer": {
        "fn": workflow.transfer_task,
        "schema": _object_schema({
            "task_id": {"type": "integer"}, "version": {"type": "integer"},
            "from_owner": {"type": "string"}, "to_owner": {"type": "string"},
            "note": {"type": "string"}, "actor": {"type": "string"},
        }, ["task_id", "version", "from_owner", "to_owner", "note"]),
        "description": "Передать задачу другому исполнителю/среде с проверкой версии",
    },
    "marketing_journal_append": {
        "fn": workflow.append_journal,
        "schema": _object_schema({
            "actor": {"type": "string"}, "kind": {"type": "string"},
            "message": {"type": "string"}, "task_id": {"type": "integer"},
        }, ["actor", "kind", "message"]),
        "description": "Записать итог или проверку в общий журнал",
    },
    "marketing_journal_list": {
        "fn": workflow.list_journal,
        "schema": _object_schema({"limit": {"type": "integer"}, "task_id": {"type": "integer"}}),
        "description": "Последние записи общего журнала",
    },
    "marketing_report_read": {
        "fn": workflow.read_report,
        "schema": _object_schema({"job": {"type": "string"}, "period": {"type": "string"}}, ["job", "period"]),
        "description": "Прочитать локальный отчёт задания за период",
    },
    "marketing_draft_validate": {
        "fn": _draft_validate,
        "schema": _object_schema({"payload": {"type": "object"}}, ["payload"]),
        "description": "Проверить локальный черновик кампании без сохранения",
    },
    "marketing_draft_save": {
        "fn": approvals.save_draft,
        "schema": _object_schema({
            "payload": {"type": "object"}, "actor": {"type": "string"},
        }, ["payload"]),
        "description": "Сохранить локальный черновик кампании (в кабинет не переносится)",
    },
    "marketing_draft_list": {
        "fn": approvals.list_drafts,
        "schema": _object_schema({"limit": {"type": "integer"}}),
        "description": "Список локальных черновиков",
    },
    "marketing_change_propose": {
        "fn": approvals.propose_change,
        "schema": _object_schema({
            "object_type": {"type": "string", "enum": sorted(approvals.OBJECT_TYPES)},
            "object_id": {"type": "string"},
            "action": {"type": "string", "enum": sorted(approvals.ACTIONS)},
            "new_params": {"type": "object"},
            "old_params": {"type": "object"},
            "limit_rub": {"type": "string"},
            "expires_at": {"type": "string"},
            "note": {"type": "string"},
        }, ["object_type", "object_id", "action", "new_params"]),
        "description": "Создать запрос на согласование изменения (утверждает владелец отдельным CLI)",
    },
    "marketing_change_get": {
        "fn": approvals.get_change,
        "schema": _object_schema({"id": {"type": "string"}}, ["id"]),
        "description": "Статус запроса на изменение и его история",
    },
    "marketing_delivery_list": {
        "fn": workflow.list_sends,
        "schema": _object_schema({"limit": {"type": "integer"}}),
        "description": "Локальные статусы доставки сводок",
    },
}


def _check_arguments(tool: dict[str, Any], args: Any) -> None:
    if not isinstance(args, dict):
        raise ValueError("arguments must be an object")
    schema = tool["schema"]
    allowed = set(schema["properties"])
    extra = set(args) - allowed
    if extra:
        raise ValueError("unexpected arguments: " + ", ".join(sorted(extra)))
    missing = [name for name in schema.get("required", []) if name not in args]
    if missing:
        raise ValueError("missing arguments: " + ", ".join(missing))


def _call_tool(name: str, args: Any) -> Any:
    tool = TOOLS[name]
    _check_arguments(tool, args)
    # Приводим только объявленные типы, чтобы не пропустить, например, bool вместо int.
    cleaned: dict[str, Any] = {}
    for key, value in args.items():
        prop = tool["schema"]["properties"].get(key, {})
        expected = prop.get("type")
        if expected == "integer" and (not isinstance(value, int) or isinstance(value, bool)):
            raise ValueError(f"{key} must be an integer")
        if expected == "string" and not isinstance(value, str):
            raise ValueError(f"{key} must be a string")
        if expected == "object" and not isinstance(value, dict):
            raise ValueError(f"{key} must be an object")
        cleaned[key] = value
    return tool["fn"](**cleaned)


TOOL_PROTOCOLS = {
    "initialize": None,
    "ping": None,
    "tools/list": None,
    "tools/call": None,
    "resources/list": None,
    "prompts/list": None,
}


def dispatch(method: str, params: dict[str, Any]) -> Any:
    if method == "initialize":
        return {
            "protocolVersion": params.get("protocolVersion", "2024-11-05"),
            "capabilities": {"tools": {}},
            "serverInfo": {"name": "orr-marketing", "version": SCHEMA_VERSION},
        }
    if method == "ping":
        return {}
    if method == "tools/list":
        return {"tools": [
            {
                "name": name,
                "description": tool["description"],
                "annotations": {"readOnlyHint": name in READ_ONLY_TOOLS},
                "inputSchema": tool["schema"],
            }
            for name, tool in TOOLS.items()
        ]}
    if method == "resources/list":
        return {"resources": []}
    if method == "prompts/list":
        return {"prompts": []}
    if method == "tools/call":
        name = params.get("name")
        if name not in TOOLS:
            return {"isError": True, "content": [{"type": "text", "text": "operation is not available"}]}
        try:
            result = _call_tool(name, params.get("arguments", {}))
            return {"content": [{"type": "text", "text": json.dumps(result, ensure_ascii=False, default=str)}]}
        except Exception as error:  # noqa: BLE001
            message = str(error) if isinstance(error, ValueError) else type(error).__name__
            # Не отдаём модели потенциальные токены из текста ошибки.
            if len(message) > 500:
                message = message[:500]
            return {"isError": True, "content": [{"type": "text", "text": message}]}
    raise LookupError("method not found")


def main() -> None:
    # MCP uses UTF-8 even when a Windows pipe inherits a legacy code page.
    sys.stdin.reconfigure(encoding="utf-8")
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            message = json.loads(line)
            if not isinstance(message, dict):
                raise TypeError
            if "id" not in message:
                continue
            response: dict[str, Any] = {"jsonrpc": "2.0", "id": message["id"]}
            try:
                response["result"] = dispatch(message.get("method", ""), message.get("params") or {})
            except LookupError:
                response["error"] = {"code": -32601, "message": "Method not found"}
        except (ValueError, KeyError, TypeError):
            response = {"jsonrpc": "2.0", "id": None, "error": {"code": -32600, "message": "Invalid request"}}
        print(json.dumps(response, ensure_ascii=True), flush=True)


if __name__ == "__main__":
    main()
