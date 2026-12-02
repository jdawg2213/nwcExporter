"""OAuth 2.0 Authorization Code login: you sign in to Procore as yourself.

The app only ever gets your own permissions. The token is saved in your
profile folder and refreshed automatically.
"""
import json
import time
import urllib.parse

import requests

from .config import PRIVATE_DIR

TOKEN_PATH = PRIVATE_DIR / "token.json"


class NotLoggedIn(Exception):
    pass


def authorize_url(cfg, state):
    q = urllib.parse.urlencode({
        "response_type": "code",
        "client_id": cfg.client_id,
        "redirect_uri": cfg.redirect_uri,
        "state": state,
    })
    return f"{cfg.login_url}/oauth/authorize?{q}"


def _save(tok):
    tok["obtained_at"] = time.time()
    TOKEN_PATH.write_text(json.dumps(tok), encoding="utf-8")
    try:
        TOKEN_PATH.chmod(0o600)
    except OSError:
        pass
    return tok


def exchange_code(cfg, code):
    r = requests.post(f"{cfg.login_url}/oauth/token", data={
        "grant_type": "authorization_code",
        "code": code,
        "client_id": cfg.client_id,
        "client_secret": cfg.client_secret,
        "redirect_uri": cfg.redirect_uri,
    }, timeout=30)
    if r.status_code != 200:
        raise RuntimeError(f"Procore refused the login ({r.status_code}): {r.text[:300]}")
    return _save(r.json())


def _refresh(cfg, tok):
    r = requests.post(f"{cfg.login_url}/oauth/token", data={
        "grant_type": "refresh_token",
        "refresh_token": tok.get("refresh_token", ""),
        "client_id": cfg.client_id,
        "client_secret": cfg.client_secret,
        "redirect_uri": cfg.redirect_uri,
    }, timeout=30)
    if r.status_code != 200:
        logout()
        raise NotLoggedIn("Your Procore login expired. Click Log in again.")
    return _save(r.json())


def load_token():
    if not TOKEN_PATH.exists():
        return None
    try:
        return json.loads(TOKEN_PATH.read_text(encoding="utf-8"))
    except ValueError:
        return None


def access_token(cfg, force_refresh=False):
    tok = load_token()
    if not tok:
        raise NotLoggedIn("Not logged in to Procore yet. Click Log in.")
    expires = tok.get("obtained_at", 0) + tok.get("expires_in", 0) - 120
    if force_refresh or time.time() > expires:
        tok = _refresh(cfg, tok)
    return tok["access_token"]


def logout():
    if TOKEN_PATH.exists():
        TOKEN_PATH.unlink()
