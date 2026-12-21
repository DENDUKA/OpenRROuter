"""Необязательный автоматический комментарий к отчёту через codex exec.

Модель получает только уже рассчитанный обезличенный отчёт. Она не может
менять кампании или бюджеты. При недоступности модели или таймауте отчёт
сохраняется, а пропуск комментария фиксируется явно.
"""
from __future__ import annotations

import json
import subprocess
from typing import Any, Callable

from codex_cli import resolve_codex

MAX_SUMMARY_CHARS = 4000


def codex_comment(
    report: dict[str, Any],
    *,
    timeout_seconds: int = 90,
    runner: Callable[..., subprocess.CompletedProcess[str]] | None = None,
) -> dict[str, Any]:
    codex = resolve_codex()
    if codex is None:
        return {"status": "skipped", "reason": "codex_cli_unavailable"}
    safe_report = {
        "period": report.get("period"),
        "overall": report.get("overall"),
        "sources": [
            {"source": item.get("source"), "status": item.get("status")}
            for item in report.get("sources", [])
        ],
        "backfill": (report.get("backfill") or {}).get("missing_days", []),
    }
    prompt = (
        "Ты — маркетинговый аналитик Rawrter. Ниже обезличенный результат технической проверки. "
        "Верни строго JSON вида {\"comment\": \"краткий комментарий на русском до 300 символов\"}. "
        "Не предлагай менять бюджеты или кампании. Не выдумывай числа. "
        "Если данных мало, напиши об этом. Данные: "
        + json.dumps(safe_report, ensure_ascii=False)[:MAX_SUMMARY_CHARS]
    )
    args = [
        codex, "exec", "--sandbox", "read-only", "--skip-git-repo-check",
        "--config", 'approval_policy="never"', "-",
    ]
    run = runner or subprocess.run
    try:
        completed = run(
            args,
            input=prompt,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout_seconds,
            check=False,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
    except subprocess.TimeoutExpired:
        return {"status": "skipped", "reason": "timeout"}
    except OSError as error:
        return {"status": "skipped", "reason": type(error).__name__}
    if completed.returncode != 0:
        return {"status": "skipped", "reason": f"codex_exit_{completed.returncode}"}
    text = (completed.stdout or "").strip()
    # codex exec может печатать служебные строки; ищем последний JSON-объект.
    start = text.rfind("{")
    end = text.rfind("}")
    if start == -1 or end <= start:
        return {"status": "skipped", "reason": "invalid_response"}
    try:
        payload = json.loads(text[start:end + 1])
    except json.JSONDecodeError:
        return {"status": "skipped", "reason": "invalid_response"}
    comment = payload.get("comment") if isinstance(payload, dict) else None
    if not isinstance(comment, str) or not comment.strip():
        return {"status": "skipped", "reason": "empty_comment"}
    if len(comment) > 500:
        comment = comment[:500]
    return {"status": "ok", "comment": comment.strip()}
