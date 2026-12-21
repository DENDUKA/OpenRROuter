"""Общие пути и константы локального маркетингового окружения."""
from __future__ import annotations

import json
import os
from pathlib import Path
from typing import Any
from zoneinfo import ZoneInfo

COUNTER = 111582266
BOOK = "13SKNgGLNRFUh49GpXY8tIqnImAmug4kgghkb0P2y5ng"
# Кабинет жёстко зафиксирован: адаптер не принимает выбор другого кабинета.
CABINET = "denduka"
MOSCOW = ZoneInfo("Europe/Moscow")
SCHEMA_VERSION = "1"


def state_dir() -> Path:
    override = os.getenv("ORR_MARKETING_STATE")
    if override:
        return Path(override)
    return Path(os.getenv("LOCALAPPDATA", str(Path.home()))) / "Rawrter" / "Marketing"


def ensure_state() -> Path:
    root = state_dir()
    for sub in ("reports", "aggregates", "drafts", "approvals", "backups", "logs", "samples"):
        (root / sub).mkdir(parents=True, exist_ok=True)
    return root


def load_settings() -> dict[str, Any]:
    """Несекретные переключатели (вне Git). Отсутствие файла — всё выключено."""
    path = state_dir() / "settings.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError):
        return {}
    return data if isinstance(data, dict) else {}


def feature_enabled(setting_key: str, env_name: str) -> bool:
    """Флаг включён, если задан env=1 или соответствующий несекретный setting."""
    if os.getenv(env_name) == "1":
        return True
    return bool(load_settings().get(setting_key))
