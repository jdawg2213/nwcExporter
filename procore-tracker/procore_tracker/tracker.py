"""Fetch RFIs and Submittals, detect what is new or changed, and save the files."""
import csv
import json
import os
import re
import time
from datetime import datetime, timezone

from . import oauth
from .transports import ApiError, ApiTransport, AppNotAllowed, BrowserTransport

COLUMNS = [
    "Type", "Company", "Project Number", "Project", "Number", "Revision", "Title",
    "Status", "Ball In Court", "Responsible", "Due Date", "Created", "Updated",
    "Spec Section", "Change", "Changed Fields", "Last Changed", "Link", "Procore ID",
]
# A change in any of these counts as an update.
TRACKED = ["Number", "Revision", "Title", "Status", "Ball In Court", "Responsible", "Due Date", "Updated"]


def now_iso():
    return datetime.now(timezone.utc).astimezone().isoformat(timespec="seconds")


# ---------------------------------------------------------------- helpers

def _name(v):
    """Turn Procore's people/status/company objects (or lists of them) into text."""
    if v is None:
        return ""
    if isinstance(v, list):
        return "; ".join(n for n in (_name(x) for x in v) if n)
    if isinstance(v, dict):
        for k in ("name", "full_name", "login", "label", "status"):
            if v.get(k):
                return str(v[k])
        return ""
    return str(v)


def _date(v):
    if not v:
        return ""
    return str(v)[:10] if re.match(r"\d{4}-\d\d-\d\d", str(v)) else str(v)


def _first(d, *keys):
    for k in keys:
        if d.get(k) not in (None, "", []):
            return d[k]
    return None


def _spec(v):
    if isinstance(v, dict):
        return " ".join(x for x in (str(v.get("number") or ""), str(v.get("description") or "")) if x)
    return _name(v)


def normalize_rfi(raw, company, project, web_url):
    pid = project["id"]
    return {
        "Type": "RFI",
        "Company": company["name"],
        "Project Number": project.get("project_number") or "",
        "Project": project["name"],
        "Number": str(_first(raw, "full_number", "number") or ""),
        "Revision": "",
        "Title": raw.get("subject") or raw.get("title") or "",
        "Status": _name(raw.get("status")).replace("_", " ").title(),
        "Ball In Court": _name(_first(raw, "ball_in_court", "ball_in_courts")),
        "Responsible": _name(_first(raw, "assignees", "assignee", "rfi_manager")),
        "Due Date": _date(raw.get("due_date")),
        "Created": _date(raw.get("created_at")),
        "Updated": raw.get("updated_at") or "",
        "Spec Section": _spec(raw.get("specification_section")),
        "Link": f"{web_url}/{pid}/project/rfi/show/{raw['id']}",
        "Procore ID": raw["id"],
        "_key": f"rfi:{pid}:{raw['id']}",
        "_project_id": pid,
    }


def normalize_submittal(raw, company, project, web_url):
    pid = project["id"]
    return {
        "Type": "Submittal",
        "Company": company["name"],
        "Project Number": project.get("project_number") or "",
        "Project": project["name"],
        "Number": str(_first(raw, "formatted_number", "number") or ""),
        "Revision": str(raw.get("revision") if raw.get("revision") is not None else ""),
        "Title": raw.get("title") or "",
        "Status": _name(raw.get("status")),
        "Ball In Court": _name(raw.get("ball_in_court")),
        "Responsible": _name(_first(raw, "responsible_contractor", "submittal_manager")),
        "Due Date": _date(_first(raw, "due_date", "required_on_site_date")),
        "Created": _date(raw.get("created_at")),
        "Updated": raw.get("updated_at") or "",
        "Spec Section": _spec(raw.get("specification_section") or raw.get("spec_section")),
        "Link": f"{web_url}/{pid}/project/submittal_logs/{raw['id']}",
        "Procore ID": raw["id"],
        "_key": f"sub:{pid}:{raw['id']}",
        "_project_id": pid,
    }


def safe_filename(name):
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", name).strip(" .")
    return name[:120] or "Project"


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

def fetch_all(cfg, t, log):
    records, warnings, fetched_scopes, projects_out = [], [], set(), []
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
        if cfg.project_ids:
            projects = [p for p in projects if p["id"] in cfg.project_ids]
        elif not cfg.include_inactive_projects:
            projects = [p for p in projects if p.get("active", True)]
        for project in projects:
            pid = project["id"]
            log(f"Reading {project['name']}")
            projects_out.append({"id": pid, "name": project["name"], "company": company["name"],
                                 "number": project.get("project_number") or ""})
            try:
                rfis = t.get_all(f"/rest/v1.0/projects/{pid}/rfis", None, cid)
                records += [normalize_rfi(r, company, project, cfg.web_url) for r in rfis]
                fetched_scopes.add(f"rfi:{pid}")
            except ApiError as e:
                warnings.append(f"{project['name']}: RFIs not readable ({e})")
            try:
                try:
                    subs = t.get_all(f"/rest/v1.1/projects/{pid}/submittals", None, cid)
                except ApiError as e:
                    if e.status != 404:
                        raise
                    subs = t.get_all(f"/rest/v1.0/projects/{pid}/submittals", None, cid)
                records += [normalize_submittal(s, company, project, cfg.web_url) for s in subs]
                fetched_scopes.add(f"sub:{pid}")
            except ApiError as e:
                warnings.append(f"{project['name']}: Submittals not readable ({e})")
    return records, warnings, fetched_scopes, projects_out


# ---------------------------------------------------------------- change detection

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


def detect_changes(records, state, fetched_scopes, synced_at):
    first_run = not state
    changes = []
    seen = set()
    for r in records:
        key = r["_key"]
        seen.add(key)
        snap = {f: r[f] for f in TRACKED}
        prev = state.get(key)
        if prev is None:
            entry = {"snap": snap, "first_seen": synced_at,
                     "last_changed": "" if first_run else synced_at,
                     "change": "" if first_run else "New", "fields": ""}
            if not first_run:
                changes.append((r, "New", ""))
        else:
            entry = prev
            diffs = [f"{f}: {prev['snap'].get(f) or '-'} -> {snap[f] or '-'}"
                     for f in TRACKED if f != "Updated" and str(prev["snap"].get(f, "")) != str(snap[f])]
            if diffs or prev["snap"].get("Updated") != snap["Updated"]:
                desc = "; ".join(diffs) or "Edited in Procore"
                entry = dict(prev, snap=snap, last_changed=synced_at, change="Updated", fields=desc)
                changes.append((r, "Updated", desc))
        state[key] = entry
        r["Change"] = entry.get("change", "")
        r["Changed Fields"] = entry.get("fields", "")
        r["Last Changed"] = entry.get("last_changed", "")
    for key in list(state):
        scope = ":".join(key.split(":")[:2])
        if key not in seen and scope in fetched_scopes:
            old = state.pop(key)
            changes.append(({"_key": key, **old.get("removed_info", {})}, "Removed", "No longer in Procore (deleted or access removed)"))
    for r in records:   # remember enough to describe an item if it disappears later
        state[r["_key"]]["removed_info"] = {k: r[k] for k in ("Type", "Company", "Project", "Number", "Title", "Status", "Link")}
    return changes, first_run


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


def write_outputs(cfg, records, changes, latest, log):
    out = cfg.output_dir
    data_dir, changes_dir, proj_dir = out / "data", out / "Changes", out / "Projects"
    for d in (data_dir, changes_dir, proj_dir):
        d.mkdir(parents=True, exist_ok=True)

    sort_key = lambda r: (r["Company"], r["Project"], r["Type"], r["Number"])
    rfis = sorted((r for r in records if r["Type"] == "RFI"), key=sort_key)
    subs = sorted((r for r in records if r["Type"] == "Submittal"), key=sort_key)
    _write_csv(out / "All RFIs.csv", rfis, COLUMNS, log)
    _write_csv(out / "All Submittals.csv", subs, COLUMNS, log)

    by_project = {}
    for r in records:
        by_project.setdefault((r["Company"], r["Project Number"], r["Project"]), []).append(r)
    for (company, number, name), rows in by_project.items():
        folder = proj_dir / safe_filename(f"{number} {name}".strip())
        folder.mkdir(exist_ok=True)
        _write_csv(folder / "RFIs.csv", sorted((r for r in rows if r["Type"] == "RFI"), key=sort_key), COLUMNS, log)
        _write_csv(folder / "Submittals.csv", sorted((r for r in rows if r["Type"] == "Submittal"), key=sort_key), COLUMNS, log)

    if changes:
        cols = ["Detected", "Change", "Type", "Company", "Project", "Number", "Title", "Status",
                "Ball In Court", "Due Date", "Changed Fields", "Link"]
        rows = [dict(r, **{"Detected": latest["synced_at"], "Change": kind, "Changed Fields": desc})
                for r, kind, desc in changes]
        stamp = datetime.now().strftime("%Y-%m-%d %H%M%S")
        _write_csv(changes_dir / f"Changes {stamp}.csv", rows, cols, log)
        history = changes_dir / "Change History.csv"
        new_file = not history.exists()
        try:
            with open(history, "a", encoding="utf-8-sig" if new_file else "utf-8", newline="") as f:
                w = csv.DictWriter(f, fieldnames=cols, extrasaction="ignore")
                if new_file:
                    w.writeheader()
                w.writerows(rows)
        except PermissionError:
            log("Change History.csv is open in another program; this run's changes are in the dated file.")

    _write_text(data_dir / "latest.json", json.dumps(latest, indent=1))
    # An offline copy of the dashboard you can open straight from the folder.
    template = (os.path.join(os.path.dirname(__file__), "dashboard.html"))
    with open(template, encoding="utf-8") as f:
        html = f.read()
    embedded = json.dumps(latest).replace("</", "<\\/")
    html = html.replace("/*__EMBEDDED_DATA__*/null", embedded, 1)
    _write_text(out / "Dashboard.html", html)


# ---------------------------------------------------------------- entry point

def run_sync(cfg, log=print, interactive=False):
    started = time.time()
    t = open_transport(cfg, log, interactive=interactive)
    try:
        log(f"Connected to Procore ({'official API' if t.name == 'api' else 'browser'}).")
        records, warnings, fetched_scopes, projects = fetch_all(cfg, t, log)
    finally:
        t.close()

    state_path = cfg.output_dir / "data" / "state.json"
    (cfg.output_dir / "data").mkdir(parents=True, exist_ok=True)
    state = _load_json(state_path, {})
    synced_at = now_iso()
    changes, first_run = detect_changes(records, state, fetched_scopes, synced_at)

    latest = {
        "synced_at": synced_at,
        "mode": t.name,
        "first_run": first_run,
        "projects": projects,
        "warnings": warnings,
        "items": [{k: v for k, v in r.items() if not k.startswith("_")} for r in records],
        "changes": [{"Change": kind, "Changed Fields": desc,
                     **{k: v for k, v in r.items() if not k.startswith("_") and k not in ("Change", "Changed Fields")}}
                    for r, kind, desc in changes],
    }
    write_outputs(cfg, records, changes, latest, log)
    _write_text(state_path, json.dumps(state))

    n_new = sum(1 for _, k, _ in changes if k == "New")
    n_upd = sum(1 for _, k, _ in changes if k == "Updated")
    log(f"Done in {time.time() - started:.0f}s: {len(records)} items, {n_new} new, {n_upd} updated"
        + (" (first sync: saved as the starting point)" if first_run else "")
        + f". Files are in {cfg.output_dir}")
    for w in warnings:
        log("Warning: " + w)
    return latest
