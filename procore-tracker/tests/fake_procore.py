"""A tiny stand-in for Procore, used to test the tracker without a real account.

Serves the OAuth endpoints, the REST endpoints the tracker uses (with a Bearer
token or a session cookie), and a fake login page for browser mode.
Set FAKE_REFUSE_APP=1 to make it refuse API tokens with 403, like an
app a company admin hasn't installed.
"""
import json
import os
import sys
import urllib.parse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

STATE_FILE = os.environ.get("FAKE_DATA", "fake_data.json")

DEFAULT = {
    "companies": [{"id": 1, "name": "Acme Builders", "is_active": True}],
    "projects": {"1": [
        {"id": 101, "name": "Main St Office", "project_number": "24-001", "active": True},
        {"id": 102, "name": "Old Warehouse", "project_number": "19-007", "active": False},
    ]},
    "rfis": {"101": [
        {"id": 5001, "number": 1, "subject": "Beam size at grid C", "status": "open",
         "ball_in_court": [{"name": "Jane Architect"}], "assignees": [{"name": "Jane Architect"}],
         "due_date": "2020-01-10", "created_at": "2026-11-01T10:00:00Z", "updated_at": "2026-11-02T10:00:00Z"},
        {"id": 5002, "number": 2, "subject": "Door hardware spec", "status": "closed",
         "ball_in_court": [], "assignees": [{"name": "Bob Engineer"}],
         "due_date": "2026-10-01", "created_at": "2026-09-01T10:00:00Z", "updated_at": "2026-09-20T10:00:00Z"},
    ]},
    "submittals": {"101": [
        {"id": 7001, "number": "03 30 00-1", "revision": 0, "title": "Concrete mix design",
         "status": {"id": 1, "name": "Open"}, "ball_in_court": [{"name": "Jane Architect"}],
         "responsible_contractor": {"name": "Rock Concrete"}, "due_date": "2027-01-15",
         "specification_section": {"number": "03 30 00", "description": "Cast-in-place concrete"},
         "created_at": "2026-11-20T10:00:00Z", "updated_at": "2026-11-20T10:00:00Z"},
    ]},
}


def load():
    if os.path.exists(STATE_FILE):
        with open(STATE_FILE) as f:
            return json.load(f)
    return DEFAULT


class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _send(self, code, body, ctype="application/json", headers=None):
        b = body if isinstance(body, bytes) else (json.dumps(body) if ctype == "application/json" else body).encode()
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        for k, v in (headers or {}).items():
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(b)

    def authed(self):
        auth = self.headers.get("Authorization", "")
        if auth == "Bearer good-token":
            return "api"
        if "session=ok" in self.headers.get("Cookie", ""):
            return "cookie"
        return None

    def do_POST(self):
        n = int(self.headers.get("Content-Length", 0))
        form = urllib.parse.parse_qs(self.rfile.read(n).decode())
        if self.path == "/oauth/token":
            if form.get("code") == ["abc"] or form.get("refresh_token") == ["refresh-1"]:
                self._send(200, {"access_token": "good-token", "refresh_token": "refresh-1",
                                 "expires_in": 5400, "token_type": "bearer"})
            else:
                self._send(401, {"error": "invalid_grant"})
        elif self.path == "/session":
            self._send(302, b"", "text/html", {"Set-Cookie": "session=ok; Path=/", "Location": "/"})
        else:
            self._send(404, {"error": "not found"})

    def do_GET(self):
        url = urllib.parse.urlparse(self.path)
        q = urllib.parse.parse_qs(url.query)
        parts = url.path.strip("/").split("/")
        if url.path == "/oauth/authorize":
            to = q["redirect_uri"][0] + "?" + urllib.parse.urlencode({"code": "abc", "state": q["state"][0]})
            self._send(302, b"", "text/html", {"Location": to})
            return
        if url.path == "/":
            if "session=ok" in self.headers.get("Cookie", ""):
                self._send(200, "<h1>Procore home (fake)</h1>", "text/html")
            else:
                self._send(200, '<form method="post" action="/session"><button id="signin">Sign in</button></form>', "text/html")
            return
        who = self.authed()
        if not who:
            self._send(401, {"error": "unauthorized"})
            return
        if who == "api" and os.environ.get("FAKE_REFUSE_APP"):
            self._send(403, {"errors": "This app is not installed for this company"})
            return
        d = load()
        page, per = int(q.get("page", ["1"])[0]), int(q.get("per_page", ["100"])[0])
        paged = lambda items: items[(page - 1) * per: page * per]
        if parts[:2] == ["rest", "v1.0"] and parts[2:] == ["me"]:
            self._send(200, {"id": 9, "login": "me@example.com"})
        elif parts[2:] == ["companies"]:
            self._send(200, d["companies"])
        elif parts[2:] == ["projects"]:
            self._send(200, paged(d["projects"].get(q["company_id"][0], [])))
        elif len(parts) == 5 and parts[4] == "rfis":
            self._send(200, paged(d["rfis"].get(parts[3], [])))
        elif len(parts) == 5 and parts[4] == "submittals" and parts[1] == "v1.1":
            if parts[3] == "999":
                self._send(403, {"errors": "no access"})
                return
            self._send(200, paged(d["submittals"].get(parts[3], [])))
        else:
            self._send(404, {"error": "not found"})


if __name__ == "__main__":
    port = int(sys.argv[1]) if len(sys.argv) > 1 else 9900
    ThreadingHTTPServer(("127.0.0.1", port), H).serve_forever()
