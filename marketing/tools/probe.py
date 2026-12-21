"""Проверка доступности источников без рекламных расходов.

Никогда не печатает и не возвращает секреты. Отсутствие права/связи даёт
статус unavailable, а не нулевой показатель.
"""
from __future__ import annotations

import argparse
import json
import os
from datetime import date
from typing import Any

from paths import ensure_state, feature_enabled


def _source_status(name: str, fn: Any) -> dict[str, Any]:
    try:
        result = fn()
        detail: dict[str, Any] = {"status": "ok"}
        if isinstance(result, dict):
            if "Campaigns" in result:
                detail["campaigns"] = len(result.get("Campaigns", []))
            if "goals" in result:
                detail["goals"] = len(result.get("goals", []))
            if "totals" in result:
                detail["totals"] = result.get("totals")
                detail["sampled"] = result.get("sampled")
                detail["sample_share"] = result.get("sample_share")
            if "schema" in result:
                detail["schema"] = result.get("schema")
                detail["summary_present"] = isinstance(result.get("summary"), dict)
            if "values" in result:
                detail["values_rows"] = len(result.get("values", []))
                detail["range"] = result.get("range")
        return {"source": name, "status": "ok", "checked_at": date.today().isoformat(), **detail}
    except Exception as error:  # noqa: BLE001 - статус важнее типа исключения
        reason = type(error).__name__
        message = str(error)
        # Сообщения адаптера заведомо не содержат секретов, но ограничим длину.
        safe = message[:200] if "token" not in message.lower() and "ключ" not in message.lower() else "credential unavailable"
        return {"source": name, "status": "unavailable", "checked_at": date.today().isoformat(), "error": reason, "detail": safe}


def check_all() -> dict[str, Any]:
    ensure_state()
    import server  # отложенный импорт, чтобы не требовать сеть при импорте модуля

    checks = []
    checks.append(_source_status("direct_campaigns", server.direct_campaigns))
    checks.append(_source_status("metrika_goals", server.metrika_goals))
    today = date.today()
    start = today.replace(day=1)
    checks.append(_source_status(
        "metrika_visits",
        lambda: server.metrika_visits(start.isoformat(), today.isoformat()),
    ))
    checks.append(_source_status("sheet_expenses", server.sheet_expenses))
    checks.append(_source_status("rawrter_analytics", server.rawrter_analytics))
    if feature_enabled("wordstat_api_enabled", "ORR_WORDSTAT_ENABLED"):
        # Платный Wordstat не вызывается в плановой проверке: расход бюджета
        # контролируется отдельным учётом, проверка выполняется вручную.
        try:
            budget = server.wordstat_budget.budget_status()
        except Exception:  # noqa: BLE001
            budget = None
        checks.append({
            "source": "wordstat",
            "status": "skipped",
            "checked_at": today.isoformat(),
            "detail": "Wordstat API настроен, но исключён из плановых проверок (платный трафик); тест — только вручную",
            "budget": budget,
        })
    else:
        checks.append({
            "source": "wordstat",
            "status": "not_configured",
            "checked_at": today.isoformat(),
            "detail": "платный API отключён до согласования лимита; доступен импорт выгрузки",
        })
    return {"checked_at": date.today().isoformat(), "sources": checks}


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args()
    report = check_all()
    if args.json:
        print(json.dumps(report, ensure_ascii=False, indent=2))
    else:
        for source in report["sources"]:
            print(f"{source['source']}: {source['status']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
