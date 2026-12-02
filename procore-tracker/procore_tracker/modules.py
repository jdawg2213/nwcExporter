"""The Procore tools the tracker can follow, and how to read each one.

To add another tool, add an entry to MODULES with the API paths to try and a
function that turns one Procore item into a row.
"""
import re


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


def _status(v):
    s = _name(v)
    return s.replace("_", " ").title() if s and s == s.lower() else s


def _base(raw, project, web_url, module, link_path):
    pid = project["id"]
    return {
        "Module": module,
        "Type": MODULES[module]["singular"],
        "Company": project["company"],
        "Project Number": project.get("number") or "",
        "Project": project["name"],
        "Created": _date(raw.get("created_at")),
        "Updated": raw.get("updated_at") or "",
        "Link": f"{web_url}/{pid}/project/{link_path}/{raw['id']}",
        "Procore ID": raw["id"],
        "Key": f"{MODULES[module]['key']}:{pid}:{raw['id']}",
        "Project ID": pid,
    }


def normalize_rfi(raw, project, web_url):
    r = _base(raw, project, web_url, "rfi", "rfi/show")
    r.update({
        "Number": str(_first(raw, "full_number", "number") or ""),
        "Title": raw.get("subject") or raw.get("title") or "",
        "Status": _status(raw.get("status")),
        "Ball In Court": _name(_first(raw, "ball_in_court", "ball_in_courts")),
        "Responsible": _name(_first(raw, "assignees", "assignee", "rfi_manager")),
        "Due Date": _date(raw.get("due_date")),
        "Spec Section": _spec(raw.get("specification_section")),
    })
    return r


def normalize_submittal(raw, project, web_url):
    r = _base(raw, project, web_url, "submittal", "submittal_logs")
    r.update({
        "Number": str(_first(raw, "formatted_number", "number") or ""),
        "Revision": str(raw["revision"]) if raw.get("revision") is not None else "",
        "Title": raw.get("title") or "",
        "Status": _status(raw.get("status")),
        "Ball In Court": _name(raw.get("ball_in_court")),
        "Responsible": _name(_first(raw, "responsible_contractor", "submittal_manager")),
        "Due Date": _date(_first(raw, "due_date", "required_on_site_date")),
        "Spec Section": _spec(raw.get("specification_section") or raw.get("spec_section")),
    })
    return r


def normalize_coordination(raw, project, web_url):
    r = _base(raw, project, web_url, "coordination", "coordination_issues")
    assignee = _name(_first(raw, "assignee", "assignees"))
    r.update({
        "Number": str(_first(raw, "formatted_number", "number", "issue_number") or ""),
        "Title": raw.get("title") or raw.get("name") or "",
        "Status": _status(raw.get("status")),
        "Ball In Court": _name(raw.get("ball_in_court")) or assignee,
        "Responsible": assignee or _name(_first(raw, "assignee_company", "responsible_company")),
        "Due Date": _date(raw.get("due_date")),
        "Priority": _status(raw.get("priority")),
        "Issue Type": _name(_first(raw, "issue_type", "type")),
        "Location": _name(raw.get("location")),
        "Trade": _name(_first(raw, "trade", "assignee_trade")),
    })
    return r


MODULES = {
    "rfi": {
        "label": "RFIs", "singular": "RFI", "key": "rfi", "normalize": normalize_rfi,
        "paths": [("/rest/v1.0/projects/{pid}/rfis", {})],
        "columns": ["Spec Section"],
    },
    "submittal": {
        "label": "Submittals", "singular": "Submittal", "key": "sub", "normalize": normalize_submittal,
        "paths": [("/rest/v1.1/projects/{pid}/submittals", {}),
                  ("/rest/v1.0/projects/{pid}/submittals", {})],
        "columns": ["Revision", "Spec Section"],
    },
    "coordination": {
        "label": "Coordination Issues", "singular": "Coordination Issue", "key": "coord",
        "normalize": normalize_coordination,
        "paths": [("/rest/v1.0/projects/{pid}/coordination_issues", {}),
                  ("/rest/v1.0/coordination_issues", {"project_id": "{pid}"})],
        "columns": ["Priority", "Issue Type", "Location", "Trade"],
    },
}

MODULE_ORDER = ["rfi", "submittal", "coordination"]
