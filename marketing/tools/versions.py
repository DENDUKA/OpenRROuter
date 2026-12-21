"""Снимок версий окружения и состава команды (без секретов).

Пишется в локальное состояние вне Git. Секреты фиксируются только фактом
наличия (имя), значения не читаются и не печатаются.
"""
from __future__ import annotations

import hashlib
import json
import os
import platform
import shutil
import subprocess
import sys
import tomllib
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from codex_cli import resolve_codex
from paths import SCHEMA_VERSION, ensure_state, state_dir

ROOT = Path(__file__).resolve().parents[2]


def _command(args: list[str], cwd: Path | None = None, timeout: int = 15) -> str | None:
    try:
        completed = subprocess.run(
            args, cwd=str(cwd) if cwd else None, capture_output=True,
            text=True, timeout=timeout, check=False,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
    except (OSError, subprocess.SubprocessError):
        return None
    if completed.returncode != 0:
        return None
    return (completed.stdout or completed.stderr).strip().splitlines()[0] if (completed.stdout or completed.stderr) else ""


def _sha(path: Path) -> str | None:
    try:
        return hashlib.sha256(path.read_bytes()).hexdigest()
    except OSError:
        return None


def _codex_servers(path: Path) -> list[str]:
    try:
        doc = tomllib.loads(path.read_text(encoding="utf-8-sig"))
        return sorted((doc.get("mcp_servers") or {}).keys())
    except (OSError, tomllib.TOMLDecodeError):
        return []


def _dsh_state(path: Path) -> dict[str, Any]:
    try:
        import yaml
        doc = yaml.safe_load(path.read_text(encoding="utf-8-sig"))
    except Exception:
        return {"readable": False}
    result: dict[str, Any] = {"readable": True, "mcp_servers": [], "profiles": {}}
    servers: dict[str, dict[str, Any]] = {}
    for item in doc or []:
        if not isinstance(item, dict):
            continue
        if "insert" in item:
            for sub in item["insert"]:
                if isinstance(sub, dict) and str(sub.get("id", "")).startswith("mcp-"):
                    servers[sub.get("id")] = {"id": sub.get("id"), "disabled": bool(sub.get("disabled", False))}
        if str(item.get("id", "")).startswith("mcp-"):
            entry = servers.setdefault(item["id"], {"id": item["id"], "disabled": False})
            if "disabled" in item:
                entry["disabled"] = bool(item["disabled"])
        if item.get("id") == "agent-teams":
            profiles = (item.get("config") or {}).get("profiles") or {}
            result["maxMembers"] = (item.get("config") or {}).get("maxMembers")
            result["profiles"] = {
                name: [m.get("name") for m in (profile or {}).get("members", [])]
                for name, profile in profiles.items()
            }
    result["mcp_servers"] = [servers[key] for key in sorted(servers)]
    return result


def snapshot() -> dict[str, Any]:
    state = ensure_state()
    repo_profiles = ROOT / "AgenTeams" / "orr-marketing.profile.yml"
    codex_config = ROOT / ".codex" / "config.toml"
    dsh_config = Path.home() / ".dsh" / "profiles" / "desktop" / "cordis.patch.yml"
    credentials = state / "credentials"
    codex_bin = resolve_codex()
    snapshot: dict[str, Any] = {
        "schema": "rawrter.marketing.environment.v1",
        "collected_at": datetime.now(timezone.utc).isoformat(),
        "tool_schema_version": SCHEMA_VERSION,
        "python": sys.version.split()[0],
        "platform": platform.platform(),
        "node": _command(["node", "--version"]),
        "codex_cli": _command([codex_bin, "--version"]) if codex_bin else None,
        "codex_cli_path": codex_bin,
        "git_commit": _command(["git", "rev-parse", "HEAD"], cwd=ROOT) or None,
        "configs": {
            "codex_config": {"path": str(codex_config), "sha256": _sha(codex_config)},
            "codex_mcp_servers": _codex_servers(codex_config),
            "dsh_config": {"path": str(dsh_config), "sha256": _sha(dsh_config)},
            "dsh": _dsh_state(dsh_config),
            "marketing_profile": {"path": str(repo_profiles), "sha256": _sha(repo_profiles)},
        },
        "credentials_present": sorted(
            path.stem for path in credentials.glob("*.dpapi")
        ) if credentials.exists() else [],
        "state_dir": str(state_dir()),
        "backups": sorted(path.name for path in (state / "backups").glob("*")),
    }
    target = state / "backups" / "versions-latest.json"
    target.write_text(json.dumps(snapshot, ensure_ascii=False, indent=2), encoding="utf-8")
    dated = state / "backups" / f"versions-{datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%SZ')}.json"
    if not dated.exists():
        dated.write_text(json.dumps(snapshot, ensure_ascii=False, indent=2), encoding="utf-8")
    return snapshot


def main() -> int:
    print(json.dumps(snapshot(), ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
