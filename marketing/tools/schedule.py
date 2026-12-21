"""Запуск фоновых заданий маркетинга и установка расписания Windows.

Первый этап: по расписанию идёт только техническая проверка источников
(09:00 МСК). Расходные проверки и рекомендации выключены до запуска кампаний.
"""
from __future__ import annotations

import argparse
import json
import os
import platform
import subprocess
import sys
from datetime import date, datetime, timedelta
from pathlib import Path
from typing import Any

import workflow
from comment import codex_comment
from paths import MOSCOW, ensure_state, state_dir

ROOT = Path(__file__).resolve().parents[2]
TASK_NAME = "ORR Marketing Daily Health"
LAUNCHER = ROOT / "marketing" / "tools" / "launch.ps1"


def _local_time_for_moscow_0900() -> str:
    """Возвращает локальное время ПК, соответствующее 09:00 МСК (UTC+3)."""
    moscow_offset = datetime.now(MOSCOW).utcoffset() or timedelta(hours=3)
    local_offset = datetime.now().astimezone().utcoffset() or timedelta(0)
    delta = local_offset - moscow_offset
    local_hour = 9 + int(delta.total_seconds() // 3600)
    return f"{local_hour % 24:02d}:00"


def daily(day: str | None = None, send: bool | None = None) -> dict[str, Any]:
    result = workflow.run_health(day, send_enabled=send)
    if result.get("status") == "ok":
        report = result.get("data", {})
        if os.getenv("ORR_MARKETING_CODEX_COMMENT", "0") == "1":
            comment = codex_comment(report)
            report["comment"] = comment
            path = Path(result["report"])
            path.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
            # Пересчитываем хэш завершённого запуска.
            _refresh_run_hash(path)
        workflow.append_journal("schedule", "health_run", f"Техническая проверка за {report.get('period')}: {report.get('overall')}")
    return result


def _refresh_run_hash(path: Path) -> None:
    import hashlib
    import sqlite3
    db = sqlite3.connect(state_dir() / "workflow.sqlite3", timeout=15)
    try:
        db.execute(
            "UPDATE runs SET sha256=? WHERE job='health' AND period=?",
            (hashlib.sha256(path.read_bytes()).hexdigest(), path.parent.name),
        )
        db.commit()
    finally:
        db.close()


def install_task() -> dict[str, Any]:
    if platform.system() != "Windows":
        raise RuntimeError("Планировщик заданий доступен только в Windows")
    ensure_state()
    local_time = _local_time_for_moscow_0900()
    powershell = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "WindowsPowerShell" / "v1.0" / "powershell.exe"
    if not powershell.exists():
        powershell = Path("pwsh.exe")
    script = f"""
$ErrorActionPreference = 'Stop'
$action = New-ScheduledTaskAction -Execute '{powershell}' -Argument '-NoProfile -ExecutionPolicy Bypass -File "{LAUNCHER}" -Mode schedule daily'
$trigger = New-ScheduledTaskTrigger -Daily -At '{local_time}'
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 20)
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\\$env:USERNAME" -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName '{TASK_NAME}' -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
$task = Get-ScheduledTask -TaskName '{TASK_NAME}'
[pscustomobject]@{{TaskName=$task.TaskName; State=[string]$task.State; LocalTime='{local_time}'; MoscowTime='09:00'}} | ConvertTo-Json -Compress
"""
    completed = subprocess.run(
        [str(powershell), "-NoProfile", "-Command", script],
        capture_output=True, text=True, timeout=60, check=False,
    )
    if completed.returncode != 0:
        raise RuntimeError("не удалось зарегистрировать задание: " + (completed.stderr or completed.stdout)[:400])
    return json.loads(completed.stdout.strip())


def uninstall_task() -> dict[str, Any]:
    if platform.system() != "Windows":
        raise RuntimeError("Планировщик заданий доступен только в Windows")
    script = f"""
$ErrorActionPreference = 'SilentlyContinue'
Unregister-ScheduledTask -TaskName '{TASK_NAME}' -Confirm:$false
if (Get-ScheduledTask -TaskName '{TASK_NAME}') {{ 'still_present' }} else {{ 'removed' }}
"""
    completed = subprocess.run(
        ["powershell.exe", "-NoProfile", "-Command", script],
        capture_output=True, text=True, timeout=60, check=False,
    )
    return {"status": (completed.stdout or completed.stderr).strip(), "task": TASK_NAME}


def task_status() -> dict[str, Any]:
    script = f"""
$ErrorActionPreference = 'SilentlyContinue'
$t = Get-ScheduledTask -TaskName '{TASK_NAME}'
if ($null -eq $t) {{ 'not_installed' }} else {{ $i = Get-ScheduledTaskInfo -TaskName '{TASK_NAME}'; [pscustomobject]@{{State=[string]$t.State; NextRunTime=$i.NextRunTime; LastRunTime=$i.LastRunTime; LastTaskResult=$i.LastTaskResult}} | ConvertTo-Json -Compress }}
"""
    completed = subprocess.run(
        ["powershell.exe", "-NoProfile", "-Command", script],
        capture_output=True, text=True, timeout=60, check=False,
    )
    return {"task": TASK_NAME, "local_time_target_for_0900_msk": _local_time_for_moscow_0900(),
            "status": (completed.stdout or completed.stderr).strip()}


def main() -> int:
    parser = argparse.ArgumentParser(description="Фоновые задания маркетинга Rawrter")
    sub = parser.add_subparsers(dest="action", required=True)
    daily_parser = sub.add_parser("daily")
    daily_parser.add_argument("--date")
    daily_parser.add_argument("--send", action="store_true", default=None)
    backfill = sub.add_parser("backfill")
    backfill.add_argument("--date")
    backfill.add_argument("--days", type=int, default=14)
    sub.add_parser("install-task")
    sub.add_parser("uninstall-task")
    sub.add_parser("task-status")
    args = parser.parse_args()
    try:
        if args.action == "daily":
            print(json.dumps(daily(args.date, args.send), ensure_ascii=False, indent=2, default=str))
        elif args.action == "backfill":
            current = date.fromisoformat(args.date) if args.date else datetime.now(MOSCOW).date()
            missed = workflow.missing_days("health", current, args.days)
            for day in missed:
                workflow.record_missed_day("health", day)
            print(json.dumps({"missed_days": missed}, ensure_ascii=False))
        elif args.action == "install-task":
            print(json.dumps(install_task(), ensure_ascii=False))
        elif args.action == "uninstall-task":
            print(json.dumps(uninstall_task(), ensure_ascii=False))
        elif args.action == "task-status":
            print(json.dumps(task_status(), ensure_ascii=False))
        return 0
    except Exception as error:  # noqa: BLE001
        print(f"Ошибка: {type(error).__name__}: {error}")
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
