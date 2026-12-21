"""Регистрация общего адаптера и профиля orr-marketing в Codex и DSH.

Ничего не печатает из секретов. Повторный запуск идемпотентен. Исходные
конфигурации копируются в локальное состояние с ограниченным доступом.
"""
from __future__ import annotations

import json
import os
import shutil
import sys
from datetime import datetime, timezone
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parents[2]
STATE = Path(os.environ.get("LOCALAPPDATA", str(Path.home()))) / "Rawrter" / "Marketing"
BACKUP = STATE / "backups"


def _backup(path: Path, name: str) -> None:
    BACKUP.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    target = BACKUP / f"{name}-{stamp}"
    if path.exists():
        shutil.copy2(path, target)
    # Последняя известная копия для быстрого отката.
    if path.exists():
        shutil.copy2(path, BACKUP / name)


def register_codex() -> bool:
    import tomllib
    config = ROOT / ".codex" / "config.toml"
    original = config.read_text(encoding="utf-8-sig")
    doc = tomllib.loads(original)
    if "orr_marketing" in (doc.get("mcp_servers") or {}):
        return False
    powershell = shutil.which("pwsh") or shutil.which("powershell")
    if not powershell:
        raise RuntimeError("PowerShell не найден")
    _backup(config, "codex.config.toml")
    launcher = str(ROOT / "marketing" / "tools" / "launch.ps1")
    addition = (
        "\n\n[mcp_servers.orr_marketing]\n"
        f"command = {json.dumps(powershell)}\n"
        f"args = {json.dumps(['-NoProfile', '-File', launcher])}\n"
        "startup_timeout_sec = 30\n"
    )
    config.write_text(original.rstrip() + addition, encoding="utf-8")
    return True


def register_dsh() -> bool:
    config_path = Path.home() / ".dsh" / "profiles" / "desktop" / "cordis.patch.yml"
    original = config_path.read_text(encoding="utf-8-sig")
    current = yaml.safe_load(original)
    profile = yaml.safe_load((ROOT / "AgenTeams" / "orr-marketing.profile.yml").read_text(encoding="utf-8"))
    team = next(item for item in current if isinstance(item, dict) and item.get("id") == "agent-teams")
    config = team.setdefault("config", {})
    if len(profile["orr-marketing"]["members"]) > int(config.get("maxMembers", 10)):
        sys.exit("DSH profile exceeds maxMembers")
    existing = (config.get("profiles") or {}).get("orr-marketing")
    original_team = json.dumps((config.get("profiles") or {}).get("orr-team"), ensure_ascii=False, sort_keys=True)
    changed = False
    candidate = original
    if existing is None:
        snippet = yaml.safe_dump(profile, allow_unicode=True, sort_keys=False, width=120)
        marker = "    profiles:\n"
        if marker not in candidate:
            sys.exit("В конфигурации agent-teams не найден блок profiles")
        candidate = candidate.replace(marker, marker + "".join("      " + line + "\n" for line in snippet.splitlines()), 1)
        changed = True
    elif existing != profile["orr-marketing"]:
        # Меняем только текстовый блок orr-marketing, сохраняя остальные профили и комментарии.
        lines = original.splitlines(keepends=True)
        start = next((i for i, line in enumerate(lines) if line.rstrip("\r\n") == "      orr-marketing:"), None)
        end = next((i for i in range((start or 0) + 1, len(lines)) if lines[i].startswith("      orr-team:")), None)
        if start is None or end is None:
            sys.exit("Не удалось найти границы блока orr-marketing в DSH-конфигурации")
        snippet = yaml.safe_dump(profile, allow_unicode=True, sort_keys=False, width=120)
        indented = "".join("      " + line + "\n" for line in snippet.splitlines())
        candidate = "".join(lines[:start]) + indented + "\n" + "".join(lines[end:])
        changed = True
    has_mcp = False
    for item in current:
        if isinstance(item, dict) and "insert" in item:
            for sub in item["insert"]:
                if isinstance(sub, dict) and sub.get("id") == "mcp-orr-marketing":
                    has_mcp = True
    if not has_mcp:
        powershell = shutil.which("pwsh") or shutil.which("powershell")
        mcp = [{
            "insert": [{
                "id": "mcp-orr-marketing",
                "name": "@deepseek-ai/dsh-mcp-client",
                "config": {
                    "serverName": "orr-marketing",
                    "transport": "stdio",
                    "command": powershell,
                    "args": ["-NoProfile", "-File", str(ROOT / "marketing" / "tools" / "launch.ps1")],
                },
            }]
        }]
        candidate = candidate.rstrip() + "\n\n" + yaml.safe_dump(mcp, allow_unicode=True, sort_keys=False, width=120)
        changed = True
    proposed = yaml.safe_load(candidate)
    new_team = next(item for item in proposed if isinstance(item, dict) and item.get("id") == "agent-teams")
    new_profiles = new_team["config"]["profiles"]
    if json.dumps(new_profiles.get("orr-team"), ensure_ascii=False, sort_keys=True) != original_team:
        sys.exit("Обнаружена попытка изменить профиль orr-team — остановлено")
    if new_profiles.get("orr-marketing") != profile["orr-marketing"]:
        sys.exit("Проверка профиля orr-marketing не прошла")
    if changed:
        _backup(config_path, "dsh.cordis.patch.yml")
        config_path.write_text(candidate, encoding="utf-8")
    return changed


def snapshot() -> None:
    BACKUP.mkdir(parents=True, exist_ok=True)
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    paths = {
        "codex.config.toml": ROOT / ".codex" / "config.toml",
        "dsh.cordis.patch.yml": Path.home() / ".dsh" / "profiles" / "desktop" / "cordis.patch.yml",
        "orr-marketing.profile.yml": ROOT / "AgenTeams" / "orr-marketing.profile.yml",
    }
    manifest = {}
    for name, path in paths.items():
        if path.exists():
            target = BACKUP / f"{name}.{stamp}"
            shutil.copy2(path, target)
            manifest[name] = {"source": str(path), "backup": str(target)}
    (BACKUP / f"manifest-{stamp}.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8"
    )


def main() -> int:
    codex_changed = register_codex()
    dsh_changed = register_dsh()
    snapshot()
    print(json.dumps({
        "codex_registered": "updated" if codex_changed else "already_present",
        "dsh_registered": "updated" if dsh_changed else "already_present",
        "backup_dir": str(BACKUP),
    }, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
