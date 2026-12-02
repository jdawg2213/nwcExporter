"""Fetch the selected Procore tools, detect what is new or changed, and save the files."""
import csv
import json
import os
import re
import time
from datetime import datetime, timezone

from . import oauth, settings as user_settings
from .modules import MODULE_ORDER, MODULES
from .transports import ApiError, ApiTransport, AppNotAllowed, BrowserTransport

BASE_COLUMNS = ["Type", "Company", "Project Number", "Project", "Number", "Title", "Status",
                "Ball In Court", "Responsible", "Due Date", "Created", "Updated"]
TAIL_COLUMNS = ["Change", "Changed Fields", "Last Changed", "Link", "Procore ID"]
# A change in any of these counts as an update.
TRACKED = ["Number", "Revision", "Title", "Status", "Ball In Court", "Responsible",
           "Due Date", "Priority", "Updated"]
HISTORY_KEEP = 5000        # change events kept in data/history.json
HISTORY_IN_DASHBOARD = 3000


def now_iso():
    return datetime.now(timezone.utc).astimezone().isoformat(timespec="seconds")


def safe_filename(name):
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", name).strip(" .")
    return name[:120] or "Project"


def _load_json(path, default):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return default


def _write_text(path, text):
    tmp = f"{path}.tmp"
    with open(tmp, "w", encoding="utf-8", newline="") as f:
        f.write(text)
    os.replace(tmp, path)


# ---------------------------------------------------------------- transport choice

def open_transport(cfg, log, interactive=False):
    """Pick the official API or the browser, following cfg.mode."""
    mode = cfg.mode
    if mode in ("api", "auto") and cfg.has_api_credentials and oauth.load_token():
        t = ApiTransport(cfg)
        try:
            t.get("/rest/v1.0/companies")
            return t
        except oauth.NotLoggedIn:
            if mode == "api":
                raise
            log("API login expired, trying the browser instead.")
        except ApiError as e:
            if e.status not in (401, 403):
                raise
            if mode == "api":
                raise AppNotAllowed(f"Procore refused the app ({e}). A company admin may need to "
                                    "install it; see the README, or set \"mode\" to \"auto\".") from e
            log(f"Procore refused the API app ({e}). Switching to browser mode. "
                "To use the API, a company admin needs to install the app (see README).")
    elif mode == "api":
        raise oauth.NotLoggedIn("Not logged in to Procore yet. Click Log in.")

    t = BrowserTransport(cfg, headless=True)
    if t.is_logged_in():
        return t
    t.close()
    if not interactive:
        raise oauth.NotLoggedIn("The tracker's browser isn't logged in to Procore. Click Log in.")
    log("Opening a browser window. Log in to Procore there; it closes by itself afterwards.")
    t = BrowserTransport(cfg, headless=False)
    if not t.interactive_login():
        t.close()
        raise oauth.NotLoggedIn("Timed out waiting for the Procore login.")
    t.close()
    return BrowserTransport(cfg, headless=True)


# ---------------------------------------------------------------- fetching

def list_projects(cfg, t, warnings):
    """Every project you can see, in every company (or the companies in config.json)."""
    available = []
    companies = t.get("/rest/v1.0/companies")
    if cfg.company_ids:
        companies = [c for c in companies if c["id"] in cfg.company_ids]
    for company in companies:
        cid = company["id"]
        try:
            projects = t.get_all("/rest/v1.0/projects", {"company_id": cid}, cid)
        except ApiError as e:
            warnings.append(f"{company['name']}: couldn't list projects ({e})")
            continue
        for p in projects:
            available.append({
                "id": p["id"], "name": p.get("name") or f"Project {p['id']}",
                "number": p.get("project_number") or "", "company": company["name"],
                "company_id": cid, "active": p.get("active", True),
            })
    available.sort(key=lambda p: (p["company"], not p["active"], p["number"], p["name"]))
    return available


def fetch_module(t, module, project, cfg):
    """Try each known API path for the module; a 404 means "try the next one"."""
    pid, cid = project["id"], project["company_id"]
    last = None
    for path, params in MODULES[module]["paths"]:
        params = {k: str(v).replace("{pid}", str(pid)) for k, v in params.items()}
        try:
            raw = t.get_all(path.replace("{pid}", str(pid)), params, cid)
        except ApiError as e:
            if e.status == 404:
                last = e
                continue
            raise
        return [MODULES[module]["normalize"](x, project, cfg.web_url) for x in raw if isinstance(x, dict) and "id" in x]
    raise last or ApiError(404, "not found")


def fetch_selected(cfg, t, log, available, selected_ids, modules, warnings):
    records, fetched_scopes = [], set()
    by_id = {p["id"]: p for p in available}
    for pid in selected_ids:
        if pid not in by_id:
            warnings.append(f"Project {pid} wasn't found. It may have been removed, or you no longer have access.")
    for project in (p for p in available if p["id"] in selected_ids):
        log(f"Reading {project['name']}")
        for module in modules:
            label = MODULES[module]["label"]
            try:
                records += fetch_module(t, module, project, cfg)
                fetched_scopes.add(f"{MODULES[module]['key']}:{project['id']}")
            except ApiError as e:
                why = ("you don't have access to this tool, or it isn't turned on for the project"
                       if e.status in (403, 404) else str(e))
                warnings.append(f"{project['name']}: {label} not readable ({why})")
    return records, fetched_scopes


# ---------------------------------------------------------------- change detection

def _snapshot(r):
    return {f: str(r.get(f, "") or "") for f in TRACKED}


def _event(r, kind, desc, when):
    keys = ("Module", "Type", "Key", "Company", "Project", "Project ID", "Number", "Title",
            "Status", "Ball In Court", "Due Date", "Link")
    return dict({k: r.get(k, "") for k in keys}, **{"Detected": when, "Change": kind, "Changed Fields": desc})


def load_state(path):
    state = _load_json(path, {})
    if state and "items" not in state:        # files from the first version
        items = state
        scopes = sorted({":".join(k.split(":")[:2]) for k in items})
        state = {"items": items, "scopes": scopes}
    state.setdefault("items", {})
    state.setdefault("scopes", [])
    return state


def detect_changes(records, state, fetched_scopes, synced_at):
    """Compare with the last sync. Projects or modules seen for the first time are only
    recorded as the starting point, so turning one on doesn't flag everything as new."""
    items, known_scopes = state["items"], set(state["scopes"])
    events, seen = [], set()
    for r in records:
        key = r["Key"]
        seen.add(key)
        scope = ":".join(key.split(":")[:2])
        baseline = scope not in known_scopes
        snap = _snapshot(r)
        prev = items.get(key)
        if prev is None:
            entry = {"snap": snap, "first_seen": synced_at,
                     "last_changed": "" if baseline else synced_at,
                     "change": "" if baseline else "New", "fields": ""}
            if not baseline:
                events.append(_event(r, "New", "", synced_at))
        else:
            entry = prev
            diffs = [f"{f}: {prev['snap'].get(f) or '-'} -> {snap[f] or '-'}"
                     for f in TRACKED if f != "Updated" and str(prev["snap"].get(f, "")) != snap[f]]
            if diffs or prev["snap"].get("Updated", "") != snap["Updated"]:
                desc = "; ".join(diffs) or "Edited in Procore"
                entry = dict(prev, snap=snap, last_changed=synced_at, change="Updated", fields=desc)
                events.append(_event(r, "Updated", desc, synced_at))
        entry["info"] = _event(r, "", "", "")
        items[key] = entry
        r["Change"] = entry.get("change", "")
        r["Changed Fields"] = entry.get("fields", "")
        r["Last Changed"] = entry.get("last_changed", "")
    for key in list(items):
        scope = ":".join(key.split(":")[:2])
        if key not in seen and scope in fetched_scopes:
            old = items.pop(key)
            info = old.get("info") or old.get("removed_info") or {"Key": key}
            events.append(_event(info, "Removed", "No longer in Procore (deleted or access removed)", synced_at))
    first_run = not known_scopes
    state["scopes"] = sorted(known_scopes | fetched_scopes)
    return events, first_run


# ---------------------------------------------------------------- output

def _write_csv(path, rows, columns, log):
    try:
        with open(path, "w", encoding="utf-8-sig", newline="") as f:
            w = csv.DictWriter(f, fieldnames=columns, extrasaction="ignore")
            w.writeheader()
            w.writerows(rows)
    except PermissionError:
        alt = path.with_name(f"{path.stem} ({datetime.now():%H%M%S}){path.suffix}")
        log(f"{path.name} is open in another program, saved {alt.name} instead.")
        _write_csv(alt, rows, columns, log)


def write_dashboard_copy(cfg, latest):
    """An offline copy of the dashboard you can open straight from the folder."""
    with open(os.path.join(os.path.dirname(__file__), "dashboard.html"), encoding="utf-8") as f:
        html = f.read()
    embedded = json.dumps(latest).replace("</", "<\\/")
    _write_text(cfg.output_dir / "Dashboard.html", html.replace("/*__EMBEDDED_DATA__*/null", embedded, 1))


def write_outputs(cfg, records, events, modules, latest, log):
    out = cfg.output_dir
    data_dir, changes_dir, proj_dir = out / "data", out / "Changes", out / "Projects"
    for d in (data_dir, changes_dir, proj_dir):
        d.mkdir(parents=True, exist_ok=True)

    sort_key = lambda r: (r["Company"], r["Project"], r.get("Number", ""))
    by_project = {}
    for r in records:
        by_project.setdefault((r["Project Number"], r["Project"]), []).append(r)
    for module in modules:
        m = MODULES[module]
        cols = BASE_COLUMNS + m["columns"] + TAIL_COLUMNS
        _write_csv(out / f"All {m['label']}.csv",
                   sorted((r for r in records if r["Module"] == module), key=sort_key), cols, log)
        for (number, name), rows in by_project.items():
            folder = proj_dir / safe_filename(f"{number} {name}".strip())
            folder.mkdir(exist_ok=True)
            _write_csv(folder / f"{m['label']}.csv",
                       sorted((r for r in rows if r["Module"] == module), key=sort_key), cols, log)

    if events:
        cols = ["Detected", "Change", "Type", "Company", "Project", "Number", "Title", "Status",
                "Ball In Court", "Due Date", "Changed Fields", "Link"]
        stamp = datetime.now().strftime("%Y-%m-%d %H%M%S")
        _write_csv(changes_dir / f"Changes {stamp}.csv", events, cols, log)
        history_csv = changes_dir / "Change History.csv"
        new_file = not history_csv.exists()
        try:
            with open(history_csv, "a", encoding="utf-8-sig" if new_file else "utf-8", newline="") as f:
                w = csv.DictWriter(f, fieldnames=cols, extrasaction="ignore")
                if new_file:
                    w.writeheader()
                w.writerows(events)
        except PermissionError:
            log("Change History.csv is open in another program; this run's changes are in the dated file.")

    _write_text(data_dir / "latest.json", json.dumps(latest, indent=1))
    write_dashboard_copy(cfg, latest)


def module_info():
    return {k: {"label": MODULES[k]["label"], "singular": MODULES[k]["singular"]} for k in MODULE_ORDER}


# ---------------------------------------------------------------- entry points

def refresh_project_list(cfg, log=print, interactive=False):
    """Only list the projects you can see (for the project picker)."""
    t = open_transport(cfg, log, interactive=interactive)
    warnings = []
    try:
        available = list_projects(cfg, t, warnings)
    finally:
        t.close()
    (cfg.output_dir / "data").mkdir(parents=True, exist_ok=True)
    _write_text(cfg.output_dir / "data" / "projects.json", json.dumps(available))
    log(f"Found {len(available)} projects you can see.")
    for w in warnings:
        log("Warning: " + w)
    return available


def run_sync(cfg, log=print, interactive=False):
    started = time.time()
    prefs = user_settings.load(cfg)
    modules = prefs["modules"]
    warnings = []
    t = open_transport(cfg, log, interactive=interactive)
    try:
        log(f"Connected to Procore ({'official API' if t.name == 'api' else 'browser'}).")
        available = list_projects(cfg, t, warnings)
        data_dir = cfg.output_dir / "data"
        data_dir.mkdir(parents=True, exist_ok=True)
        _write_text(data_dir / "projects.json", json.dumps(available))
        if prefs["projects"] is None:
            log(f"Found {len(available)} projects. Choose the ones to track in Settings, then sync again.")
            return {"needs_selection": True}
        if not modules:
            log("No modules are selected. Choose at least one in Settings.")
            return {"needs_selection": True}
        records, fetched_scopes = fetch_selected(cfg, t, log, available, prefs["projects"], modules, warnings)
    finally:
        t.close()

    state_path = data_dir / "state.json"
    state = load_state(state_path)
    synced_at = now_iso()
    events, first_run = detect_changes(records, state, fetched_scopes, synced_at)

    history = _load_json(data_dir / "history.json", [])
    history = (history + events)[-HISTORY_KEEP:]
    selected = [p for p in available if p["id"] in prefs["projects"]]
    latest = {
        "synced_at": synced_at,
        "mode": t.name,
        "first_run": first_run,
        "modules": modules,
        "module_info": module_info(),
        "projects": selected,
        "warnings": warnings,
        "items": records,
        "history": history[-HISTORY_IN_DASHBOARD:],
    }
    write_outputs(cfg, records, events, modules, latest, log)
    _write_text(data_dir / "history.json", json.dumps(history))
    _write_text(state_path, json.dumps(state))

    counts = {k: sum(1 for e in events if e["Change"] == k) for k in ("New", "Updated", "Removed")}
    log(f"Done in {time.time() - started:.0f}s: {len(records)} items in {len(selected)} projects, "
        f"{counts['New']} new, {counts['Updated']} updated, {counts['Removed']} removed"
        + (" (first sync: saved as the starting point)" if first_run else "")
        + f". Files are in {cfg.output_dir}")
    for w in warnings:
        log("Warning: " + w)
    return latest
