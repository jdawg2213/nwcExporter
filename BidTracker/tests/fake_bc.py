"""A fake Autodesk / BuildingConnected API for testing Bid Tracker without a real account.

    python3 fake_bc.py [port]          (default 9901)

GET /_step?n=2 switches to the "second sync" data: some bidders respond, a bid arrives,
a bidder is added, one is removed and a due date moves.
Paging is deliberately small (2 per page) and /bids refuses filter[projectId] (400),
so the tracker's paging and its per-bid-package fallback are both exercised.
"""
import base64
import json
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlencode, urlparse

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 9901
STEP = {"n": 1}
CLIENT = ("x", "y")
PAGE = 2

PROJECTS = [
    {"id": "p1", "name": "Riverside Clinic", "number": "24-101", "state": "BIDDING", "bidsDueAt": "2030-01-15T20:00:00.000Z",
     "location": {"city": "Portland", "state": "OR"}},
    {"id": "p2", "name": "Elm Street Lofts", "number": "24-102", "state": "BIDDING", "bidsDueAt": "2030-02-01T20:00:00.000Z"},
    {"id": "p3", "name": "Old Library Reno", "number": "23-090", "state": "CLOSED", "bidsDueAt": "2024-03-01T20:00:00.000Z"},
]
PACKAGES = [
    {"id": "bp1", "projectId": "p1", "name": "Electrical", "number": "26", "bidsDueAt": "2030-01-15T20:00:00.000Z", "state": "PUBLISHED"},
    {"id": "bp2", "projectId": "p1", "name": "Plumbing", "number": "22", "bidsDueAt": "2030-01-15T20:00:00.000Z", "state": "PUBLISHED"},
    {"id": "bp3", "projectId": "p2", "name": "Framing", "bidsDueAt": "2030-02-01T20:00:00.000Z", "state": "PUBLISHED"},
]


def invite(i, pk, project, company, state, people, **extra):
    d = {"id": i, "bidPackageId": pk, "projectId": project, "bidderCompanyId": "c-" + i,
         "bidderCompany": {"id": "c-" + i, "name": company}, "state": state, "invitees": people,
         "createdAt": "2029-12-01T16:00:00.000Z"}
    d.update(extra)
    return d


def person(first, last, email, phone=None):
    p = {"firstName": first, "lastName": last, "email": email}
    if phone:
        p["phoneNumber"] = phone
    return p


def data():
    step = STEP["n"]
    invites = [
        invite("i1", "bp1", "p1", "Bright Spark Electric", "INVITED", [person("Ana", "Ruiz", "ana@brightspark.test", "503-555-0101")]),
        invite("i2", "bp1", "p1", "Volt Bros", "VIEWED", [person("Sam", "Lee", "sam@voltbros.test")], lastViewedAt="2029-12-03T18:30:00.000Z"),
        invite("i3", "bp1", "p1", "Circuit Co", "DECLINED", [person("Jo", "Park", "jo@circuit.test")]),
        invite("i4", "bp2", "p1", "Pipe Dreams Plumbing", "ACCEPTED", [person("Lou", "Diaz", "lou@pipedreams.test")]),
        invite("i5", "bp2", "p1", "Flow Masters", "INVITED", [person("Kim", "Ng", "kim@flow.test")]),
        invite("i6", "bp3", "p2", "Timber Works", "UNDECIDED", [person("Pat", "Moe", "pat@timber.test"), person("Al", "Moe", "al@timber.test")]),
    ]
    bids = [{"id": "b1", "inviteId": "i4", "bidPackageId": "bp2", "bidderCompanyId": "c-i4", "total": 182500, "submittedAt": "2029-12-05T17:00:00.000Z"}]
    packages = [dict(p) for p in PACKAGES]
    if step >= 2:
        invites[0]["state"] = "ACCEPTED"                      # Bright Spark: no response -> bidding
        invites[1]["state"] = "DECLINED"                      # Volt Bros: viewed -> declined
        invites[4]["state"] = "ACCEPTED"                      # Flow Masters submits a bid
        bids.append({"id": "b2", "inviteId": "i5", "bidPackageId": "bp2", "bidderCompanyId": "c-i5",
                     "lineItems": [{"description": "Base", "value": 150000}, {"description": "Alt 1", "value": 12000.5}],
                     "submittedAt": "2029-12-08T17:00:00.000Z"})
        invites.append(invite("i7", "bp3", "p2", "Nail It Framing", "INVITED", [person("Bo", "Cy", "bo@nailit.test")]))
        invites = [i for i in invites if i["id"] != "i3"]      # Circuit Co removed from the list
        packages[2]["bidsDueAt"] = "2030-02-08T20:00:00.000Z"  # Framing due date moved
    return {"projects": PROJECTS, "bid-packages": packages, "invites": invites, "bids": bids}


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def send_json(self, obj, status=200):
        body = json.dumps(obj).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        u = urlparse(self.path)
        q = {k: v[0] for k, v in parse_qs(u.query).items()}
        if u.path == "/_step":
            STEP["n"] = int(q.get("n", "1"))
            return self.send_json({"step": STEP["n"]})
        if u.path == "/authentication/v2/authorize":
            if q.get("client_id") != CLIENT[0] or q.get("scope") != "data:read":
                return self.send_json({"error": "bad client or scope"}, 400)
            self.send_response(302)
            self.send_header("Location", q["redirect_uri"] + "?" + urlencode({"code": "good-code", "state": q["state"]}))
            self.end_headers()
            return
        prefix = "/construction/buildingconnected/v2/"
        if not u.path.startswith(prefix):
            return self.send_json({"error": "not found"}, 404)
        if self.headers.get("Authorization") not in ("Bearer token-1", "Bearer token-2"):
            return self.send_json({"developerMessage": "The token is invalid"}, 401)
        kind = u.path[len(prefix):]
        d = data()
        if kind not in d:
            return self.send_json({"developerMessage": "Unknown resource"}, 404)
        rows = d[kind]
        if kind == "bids" and "filter[projectId]" in q:
            return self.send_json({"developerMessage": "filter[projectId] is not supported"}, 400)
        for f in ("projectId", "bidPackageId"):
            if "filter[%s]" % f in q:
                rows = [r for r in rows if r.get(f) == q["filter[%s]" % f]]
        limit = min(int(q.get("limit", "100")), PAGE)
        start = int(q.get("cursorState", "0"))
        page = rows[start:start + limit]
        more = start + limit < len(rows)
        return self.send_json({"pagination": {"limit": limit, "cursorState": str(start + limit) if more else None,
                                              "nextUrl": None}, "results": page})

    def do_POST(self):
        u = urlparse(self.path)
        length = int(self.headers.get("Content-Length", "0"))
        form = {k: v[0] for k, v in parse_qs(self.rfile.read(length).decode()).items()}
        if u.path != "/authentication/v2/token":
            return self.send_json({"error": "not found"}, 404)
        expected = "Basic " + base64.b64encode(("%s:%s" % CLIENT).encode()).decode()
        if self.headers.get("Authorization") != expected:
            return self.send_json({"error": "invalid_client"}, 401)
        if form.get("grant_type") == "authorization_code" and form.get("code") == "good-code":
            return self.send_json({"access_token": "token-1", "refresh_token": "refresh-1", "expires_in": 3599, "token_type": "Bearer"})
        if form.get("grant_type") == "refresh_token" and form.get("refresh_token") == "refresh-1":
            return self.send_json({"access_token": "token-2", "refresh_token": "refresh-1", "expires_in": 3599, "token_type": "Bearer"})
        return self.send_json({"error": "invalid_grant"}, 400)


if __name__ == "__main__":
    ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
