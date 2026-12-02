"""Two ways of talking to Procore's REST API, with the same interface.

ApiTransport     - official API with an OAuth token (needs a registered app).
BrowserTransport - drives a real browser (Edge/Chrome) that you log in to
                   yourself, and sends the same REST requests with the
                   browser's own Procore session. No app registration needed.
"""
import json
import time

import requests

from . import oauth
from .config import PRIVATE_DIR

PER_PAGE = 100


class ApiError(Exception):
    def __init__(self, status, message, path=""):
        super().__init__(f"{status} {message}".strip())
        self.status = status
        self.path = path


class AppNotAllowed(Exception):
    """Procore refused the registered app as a whole (e.g. not installed for the company)."""


class _Base:
    name = "?"

    def get(self, path, params=None, company_id=None):
        raise NotImplementedError

    def get_all(self, path, params=None, company_id=None):
        """Follow Procore's page/per_page pagination and return every item."""
        items, page = [], 1
        while True:
            p = dict(params or {}, page=page, per_page=PER_PAGE)
            batch = self.get(path, p, company_id)
            if isinstance(batch, dict) and isinstance(batch.get("data"), list):
                batch = batch["data"]
            if not isinstance(batch, list):
                raise ApiError(0, "Unexpected response (not a list)", path)
            items.extend(batch)
            if len(batch) < PER_PAGE:
                return items
            page += 1

    def close(self):
        pass


def _error_text(status, body):
    if isinstance(body, dict):
        for k in ("errors", "error", "message"):
            if body.get(k):
                return str(body[k])[:300]
    return str(body)[:300]


class ApiTransport(_Base):
    name = "api"

    def __init__(self, cfg):
        self.cfg = cfg
        self.session = requests.Session()

    def get(self, path, params=None, company_id=None, _retry=True):
        headers = {"Authorization": f"Bearer {oauth.access_token(self.cfg)}"}
        if company_id:
            headers["Procore-Company-Id"] = str(company_id)
        r = self.session.get(self.cfg.api_url + path, params=params, headers=headers, timeout=60)
        if r.status_code == 401 and _retry:
            oauth.access_token(self.cfg, force_refresh=True)
            return self.get(path, params, company_id, _retry=False)
        if r.status_code == 429 and _retry:
            time.sleep(int(r.headers.get("Retry-After", "30")))
            return self.get(path, params, company_id, _retry=False)
        try:
            body = r.json()
        except ValueError:
            body = r.text
        if r.status_code >= 400:
            raise ApiError(r.status_code, _error_text(r.status_code, body), path)
        return body


class BrowserTransport(_Base):
    """Uses Playwright with a persistent browser profile, so you only log in now and then."""
    name = "browser"

    def __init__(self, cfg, headless=True):
        try:
            from playwright.sync_api import sync_playwright
        except ImportError as e:
            raise RuntimeError("Browser mode needs Playwright. Run setup.bat again.") from e
        self.cfg = cfg
        self._pw = sync_playwright().start()
        profile = PRIVATE_DIR / "browser-profile"
        profile.mkdir(parents=True, exist_ok=True)
        kwargs = {"headless": headless}
        if cfg.get("browser_path"):
            kwargs["executable_path"] = cfg["browser_path"]
        elif cfg.browser_channel:
            kwargs["channel"] = cfg.browser_channel
        try:
            self.ctx = self._pw.chromium.launch_persistent_context(str(profile), **kwargs)
        except Exception:
            kwargs.pop("channel", None)   # fall back to Playwright's own Chromium
            self.ctx = self._pw.chromium.launch_persistent_context(str(profile), **kwargs)
        # Chromium forgets "session" cookies when it closes, and Procore's login
        # may use them, so keep our own copy between runs (in your profile folder).
        self._cookie_file = PRIVATE_DIR / "browser-cookies.json"
        if self._cookie_file.exists():
            try:
                self.ctx.add_cookies(json.loads(self._cookie_file.read_text(encoding="utf-8")))
            except Exception:
                pass
        self.page = self.ctx.pages[0] if self.ctx.pages else self.ctx.new_page()

    def is_logged_in(self):
        try:
            self.get("/rest/v1.0/me")
            return True
        except ApiError:
            return False

    def interactive_login(self, timeout_s=600):
        """Open Procore in the visible browser and wait until you have signed in."""
        self.page.goto(self.cfg.web_url)
        deadline = time.time() + timeout_s
        while time.time() < deadline:
            if self.is_logged_in():
                return True
            self.page.wait_for_timeout(3000)
        return False

    def get(self, path, params=None, company_id=None):
        headers = {"Accept": "application/json"}
        if company_id:
            headers["Procore-Company-Id"] = str(company_id)
        r = self.ctx.request.get(self.cfg.web_url + path, params=params, headers=headers, timeout=60000)
        ctype = r.headers.get("content-type", "")
        # A redirect away from the REST URL means Procore sent us to its login page.
        if r.status == 401 or "/rest/" not in r.url:
            raise ApiError(401, "Not logged in to Procore in the tracker's browser", path)
        if "json" not in ctype:
            raise ApiError(r.status or 0, "Procore returned a web page instead of data", path)
        body = r.json()
        if r.status >= 400:
            raise ApiError(r.status, _error_text(r.status, body), path)
        return body

    def close(self):
        try:
            self._cookie_file.write_text(json.dumps(self.ctx.cookies()), encoding="utf-8")
        except Exception:
            pass
        try:
            self.ctx.close()
        finally:
            self._pw.stop()
