"""Local dashboard at http://localhost:<port>. Only reachable from this PC."""
import json
import secrets
import threading
import time
import traceback
import urllib.parse
import webbrowser
from collections import deque
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

from . import oauth, settings as user_settings, tracker

HTML_PATH = Path(__file__).with_name("dashboard.html")


class App:
    def __init__(self, cfg):
        self.cfg = cfg
        self.lock = threading.Lock()
        self.running = False
        self.error = ""
        self.log_lines = deque(maxlen=200)
        self.oauth_state = secrets.token_urlsafe(24)

    def log(self, msg):
        line = f"{datetime.now():%H:%M:%S}  {msg}"
        print(line, flush=True)
        self.log_lines.append(line)

    def start_sync(self, interactive=True):
        return self._start(tracker.run_sync, interactive)

    def start_project_refresh(self):
        return self._start(tracker.refresh_project_list, True)

    def _start(self, job, interactive):
        with self.lock:
            if self.running:
                return False
            self.running = True
            self.error = ""
        threading.Thread(target=self._run, args=(job, interactive), daemon=True).start()
        return True

    def _run(self, job, interactive):
        try:
            job(self.cfg, self.log, interactive=interactive)
        except Exception as e:   # shown on the dashboard
            self.error = str(e) or e.__class__.__name__
            self.log("Sync failed: " + self.error)
            if not isinstance(e, (oauth.NotLoggedIn, tracker.AppNotAllowed)):
                traceback.print_exc()
        finally:
            self.running = False

    def status(self):
        latest = tracker._load_json(self.cfg.output_dir / "data" / "latest.json", None)
        return {
            "latest": latest,
            "running": self.running,
            "error": self.error,
            "log": list(self.log_lines)[-40:],
            "mode": self.cfg.mode,
            "api_configured": self.cfg.has_api_credentials,
            "api_logged_in": bool(oauth.load_token()),
            "output_folder": str(self.cfg.output_dir),
            "auto_sync_minutes": self.cfg.auto_sync_minutes,
            "settings": user_settings.load(self.cfg),
            "available_projects": tracker._load_json(self.cfg.output_dir / "data" / "projects.json", []),
            "module_info": tracker.module_info(),
        }

    def auto_sync_loop(self):
        minutes = self.cfg.auto_sync_minutes
        while minutes and minutes > 0:
            time.sleep(minutes * 60)
            self.log("Scheduled sync")
            self.start_sync(interactive=False)


def make_handler(app):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *a):
            pass

        def _send(self, code, body=b"", ctype="text/html; charset=utf-8", headers=None):
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Cache-Control", "no-store")
            for k, v in (headers or {}).items():
                self.send_header(k, v)
            self.end_headers()
            self.wfile.write(body)

        def _redirect(self, to):
            self._send(302, headers={"Location": to})

        def _json(self, obj, code=200):
            self._send(code, json.dumps(obj).encode(), "application/json")

        def do_GET(self):
            url = urllib.parse.urlparse(self.path)
            q = urllib.parse.parse_qs(url.query)
            if url.path == "/":
                self._send(200, HTML_PATH.read_bytes())
            elif url.path == "/api/status":
                self._json(app.status())
            elif url.path == "/login":
                if app.cfg.mode != "browser" and app.cfg.has_api_credentials:
                    self._redirect(oauth.authorize_url(app.cfg, app.oauth_state))
                else:
                    app.start_sync(interactive=True)
                    self._redirect("/")
            elif url.path == "/callback":
                if q.get("state", [""])[0] != app.oauth_state:
                    self._send(400, b"Login link expired. Go back to the dashboard and click Log in again.")
                    return
                if "code" not in q:
                    app.error = "Procore login was cancelled: " + q.get("error_description", q.get("error", [""]))[0]
                    self._redirect("/")
                    return
                try:
                    oauth.exchange_code(app.cfg, q["code"][0])
                    app.log("Logged in to Procore.")
                    app.start_sync(interactive=True)
                except Exception as e:
                    app.error = str(e)
                self._redirect("/")
            else:
                self._send(404, b"Not found")

        def do_POST(self):
            # Only accept requests made by the dashboard's own script.
            if self.headers.get("X-Tracker") != "1":
                self._send(403, b"Forbidden")
                return
            if self.path == "/api/sync":
                self._json({"started": app.start_sync(interactive=True)})
            elif self.path == "/api/settings":
                try:
                    n = int(self.headers.get("Content-Length", 0))
                    body = json.loads(self.rfile.read(n) or b"{}")
                    saved = user_settings.save(body.get("modules", []), body.get("projects", []))
                except (ValueError, TypeError) as e:
                    self._json({"error": f"Bad settings: {e}"}, 400)
                    return
                app.log(f"Settings saved: {len(saved['projects'])} projects, modules: "
                        + (", ".join(saved["modules"]) or "none"))
                self._json({"settings": saved, "started": app.start_sync(interactive=True)})
            elif self.path == "/api/projects/refresh":
                self._json({"started": app.start_project_refresh()})
            elif self.path == "/api/logout":
                oauth.logout()
                app.log("Logged out of the official API.")
                self._json({"ok": True})
            elif self.path == "/api/open-folder":
                folder = app.cfg.output_dir
                folder.mkdir(parents=True, exist_ok=True)
                try:
                    import os
                    os.startfile(folder)   # Windows only
                except (AttributeError, OSError):
                    webbrowser.open(folder.as_uri())
                self._json({"ok": True})
            else:
                self._send(404, b"Not found")

    return Handler


def serve(cfg, open_browser=True):
    app = App(cfg)
    httpd = ThreadingHTTPServer(("127.0.0.1", int(cfg.port)), make_handler(app))
    url = f"http://localhost:{cfg.port}/"
    app.log(f"Dashboard running at {url}  (close this window to stop it)")
    threading.Thread(target=app.auto_sync_loop, daemon=True).start()
    if open_browser:
        webbrowser.open(url)
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
