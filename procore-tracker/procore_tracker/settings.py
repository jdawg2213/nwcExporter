"""Your personal choices (which projects and modules to track), set from the dashboard.

Stored in your profile folder, so each person on each PC has their own.
"""
import json

from .config import PRIVATE_DIR
from .modules import MODULE_ORDER

SETTINGS_PATH = PRIVATE_DIR / "settings.json"


def load(cfg):
    s = {}
    if SETTINGS_PATH.exists():
        try:
            s = json.loads(SETTINGS_PATH.read_text(encoding="utf-8"))
        except ValueError:
            s = {}
    modules = s.get("modules", cfg.get("modules") or MODULE_ORDER)
    projects = s.get("projects")
    if projects is None and cfg.project_ids:
        projects = list(cfg.project_ids)
    return {
        "modules": [m for m in MODULE_ORDER if m in modules],
        "projects": None if projects is None else [int(p) for p in projects],   # None = not chosen yet
    }


def save(modules, projects):
    data = {
        "modules": [m for m in MODULE_ORDER if m in modules],
        "projects": sorted({int(p) for p in projects}),
    }
    SETTINGS_PATH.write_text(json.dumps(data, indent=1), encoding="utf-8")
    return data
