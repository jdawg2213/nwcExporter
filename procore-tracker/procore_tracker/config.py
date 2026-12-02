"""Settings (config.json next to the scripts) and the per-user data folder."""
import json
import os
from pathlib import Path

APP_DIR = Path(__file__).resolve().parent.parent
CONFIG_PATH = Path(os.environ.get("PROCORE_TRACKER_CONFIG", APP_DIR / "config.json"))

# Private files (login token, browser profile) live in the user's profile,
# never in the export folder, so they don't get copied or shared by accident.
_base = os.environ.get("APPDATA") or os.path.join(Path.home(), ".config")
PRIVATE_DIR = Path(os.environ.get("PROCORE_TRACKER_HOME", os.path.join(_base, "ProcoreTracker")))

DEFAULTS = {
    "mode": "auto",            # "api", "browser" or "auto" (API first, browser if refused)
    "client_id": "",
    "client_secret": "",
    "port": 8765,
    "output_folder": str(Path.home() / "Procore Tracker"),
    "company_ids": [],         # empty = every company you can see
    "project_ids": [],         # starting project selection; after that, pick projects in the dashboard
    "modules": ["rfi", "submittal", "coordination"],   # starting module selection
    "include_inactive_projects": False,
    "auto_sync_minutes": 60,   # 0 = only sync when you click Sync
    "browser_channel": "msedge",   # "msedge", "chrome", or "" for Playwright's own Chromium
    "browser_path": "",            # optional: full path to a Chromium-based browser
    "login_url": "https://login.procore.com",
    "api_url": "https://api.procore.com",
    "web_url": "https://app.procore.com",
}


class Config(dict):
    def __getattr__(self, name):
        try:
            return self[name]
        except KeyError as e:
            raise AttributeError(name) from e

    @property
    def redirect_uri(self):
        return f"http://localhost:{self['port']}/callback"

    @property
    def output_dir(self):
        return Path(os.path.expandvars(os.path.expanduser(self["output_folder"])))

    @property
    def has_api_credentials(self):
        return bool(self["client_id"] and self["client_secret"])


def load():
    cfg = dict(DEFAULTS)
    if CONFIG_PATH.exists():
        with open(CONFIG_PATH, encoding="utf-8") as f:
            cfg.update(json.load(f))
    for key in ("login_url", "api_url", "web_url"):
        cfg[key] = cfg[key].rstrip("/")
    cfg["company_ids"] = [int(x) for x in cfg.get("company_ids") or []]
    cfg["project_ids"] = [int(x) for x in cfg.get("project_ids") or []]
    PRIVATE_DIR.mkdir(parents=True, exist_ok=True)
    return Config(cfg)
