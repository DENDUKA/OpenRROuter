"""Поиск установленного Codex CLI (включая CLI внутри приложения ChatGPT для Windows)."""
from __future__ import annotations

import glob
import os
import re
import shutil
import subprocess
from pathlib import Path


def _version_key(path: Path) -> tuple[int, ...]:
    # .../WindowsApps/OpenAI.Codex_26.1215.2850.0_x64__.../app/resources/codex.exe
    package = path.parents[2].name
    return tuple(int(part) for part in re.findall(r"\d+", package))


def _bundled_codex() -> list[Path]:
    bases = []
    program_files = os.environ.get("ProgramFiles")
    if program_files:
        bases.append(Path(program_files) / "WindowsApps")
    bases.append(Path(r"C:\Program Files\WindowsApps"))
    found: list[Path] = []
    seen: set[str] = set()
    for base in bases:
        if str(base) in seen:
            continue
        seen.add(str(base))
        for item in glob.glob(str(base / "OpenAI.Codex_*" / "app" / "resources" / "codex.exe")):
            path = Path(item)
            if path.is_file():
                found.append(path)
    return found


def _appx_codex() -> Path | None:
    """Спрашивает путь у AppX (Python не всегда может листинговать WindowsApps)."""
    command = (
        "Get-AppxPackage -Name 'OpenAI.Codex' | Sort-Object Version -Descending | "
        "Select-Object -First 1 -ExpandProperty InstallLocation"
    )
    try:
        completed = subprocess.run(
            ["powershell.exe", "-NoProfile", "-Command", command],
            capture_output=True, text=True, encoding="utf-8", errors="replace",
            timeout=15, check=False,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
        )
    except (OSError, subprocess.SubprocessError):
        return None
    location = (completed.stdout or "").strip()
    if completed.returncode != 0 or not location:
        return None
    candidate = Path(location) / "app" / "resources" / "codex.exe"
    return candidate if candidate.is_file() else None


def resolve_codex() -> str | None:
    """Возвращает исполняемый Codex CLI: ORR_CODEX_BIN, PATH или сборку из ChatGPT."""
    override = os.environ.get("ORR_CODEX_BIN")
    if override and Path(override).is_file():
        return override
    found = shutil.which("codex")
    if not found:
        return None
    if Path(found).suffix.lower() == ".exe":
        return found
    # В PATH может стоять .cmd-обёртка; для внутренних вызовов предпочитаем
    # настоящий exe из установленного пакета ChatGPT (без переэкранирования аргументов).
    candidates = sorted(_bundled_codex(), key=_version_key)
    if candidates:
        return str(candidates[-1])
    appx = _appx_codex()
    if appx is not None:
        return str(appx)
    return found
