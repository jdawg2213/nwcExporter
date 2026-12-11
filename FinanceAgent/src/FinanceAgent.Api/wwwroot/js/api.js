// Sign-in, API calls and small helpers shared by the other scripts.
"use strict";

const Api = (() => {
  let config = null;
  let msalApp = null;
  let account = null;
  const DEMO_KEY = "financeAgent.demoUser";

  async function init() {
    config = await (await fetch("/api/config")).json();
    if (config.authMode === "EntraId") {
      msalApp = new msal.PublicClientApplication({
        auth: {
          clientId: config.entra.clientId,
          authority: `https://login.microsoftonline.com/${config.entra.tenantId}`,
          redirectUri: window.location.origin + "/",
        },
        cache: { cacheLocation: "sessionStorage" },
      });
      await msalApp.initialize();
      const result = await msalApp.handleRedirectPromise();
      account = result?.account || msalApp.getAllAccounts()[0] || null;
      if (!account) {
        await msalApp.loginRedirect({ scopes: [config.entra.scope] });
        return new Promise(() => {}); // the page is leaving for the sign-in screen
      }
    }
    return config;
  }

  function isDemo() { return config?.authMode === "Demo"; }
  function demoUser() { return localStorage.getItem(DEMO_KEY); }
  function setDemoUser(email) {
    if (email) localStorage.setItem(DEMO_KEY, email);
    else localStorage.removeItem(DEMO_KEY);
  }

  async function headers() {
    const h = { "Accept": "application/json" };
    if (isDemo()) {
      const u = demoUser();
      if (u) h["X-Demo-User"] = u;
    } else if (msalApp) {
      const request = { scopes: [config.entra.scope], account };
      try {
        h["Authorization"] = "Bearer " + (await msalApp.acquireTokenSilent(request)).accessToken;
      } catch (e) {
        await msalApp.acquireTokenRedirect(request);
      }
    }
    return h;
  }

  async function call(method, path, body) {
    const h = await headers();
    if (body !== undefined) h["Content-Type"] = "application/json";
    const res = await fetch(path, { method, headers: h, body: body === undefined ? undefined : JSON.stringify(body) });
    if (res.status === 204) return null;
    let data = null;
    try { data = await res.json(); } catch { /* empty body */ }
    if (!res.ok) {
      const err = new Error(data?.error || `Request failed (${res.status})`);
      err.status = res.status;
      throw err;
    }
    return data;
  }

  async function signOut() {
    if (isDemo()) { setDemoUser(null); location.hash = ""; location.reload(); return; }
    await msalApp.logoutRedirect({ account });
  }

  return {
    init, isDemo, demoUser, setDemoUser, signOut,
    get config() { return config; },
    get: (path) => call("GET", path),
    post: (path, body) => call("POST", path, body),
    put: (path, body) => call("PUT", path, body),
    del: (path) => call("DELETE", path),
  };
})();

// ---------- formatting ----------
const Fmt = {
  money(v) {
    if (v === null || v === undefined) return "–";
    return (v < 0 ? "-$" : "$") + Math.abs(Math.round(v)).toLocaleString("en-US");
  },
  compact(v) {
    if (v === null || v === undefined) return "–";
    const a = Math.abs(v), s = v < 0 ? "-" : "";
    if (a >= 1e6) return `${s}$${(a / 1e6).toFixed(a >= 1e7 ? 1 : 2).replace(/\.?0+$/, "")}M`;
    if (a >= 1e3) return `${s}$${Math.round(a / 1e3)}K`;
    return `${s}$${Math.round(a)}`;
  },
  pct(v, digits = 1) { return v === null || v === undefined ? "–" : `${Number(v).toFixed(digits)}%`; },
  date(d) {
    if (!d) return "–";
    const [y, m, day] = d.split("-").map(Number);
    return new Date(y, m - 1, day).toLocaleDateString("en-US", { month: "short", day: "numeric", year: "numeric" });
  },
  month(key) {
    const [y, m] = key.split("-").map(Number);
    return new Date(y, m - 1, 1).toLocaleDateString("en-US", { month: "short", year: "2-digit" });
  },
  monthLong(key) {
    const [y, m] = key.split("-").map(Number);
    return new Date(y, m - 1, 1).toLocaleDateString("en-US", { month: "long", year: "numeric" });
  },
  value(v, format) {
    if (format === "percent") return Fmt.pct(v);
    if (format === "months") return `${v} mo`;
    return Fmt.compact(v);
  },
};

// ---------- DOM helper: always textContent, never innerHTML, so data can't inject markup ----------
function el(tag, attrs, ...children) {
  const node = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === null || v === undefined || v === false) continue;
    if (k === "class") node.className = v;
    else if (k.startsWith("on") && typeof v === "function") node.addEventListener(k.slice(2), v);
    else if (k === "text") node.textContent = v;
    else node.setAttribute(k, v === true ? "" : v);
  }
  for (const c of children.flat()) {
    if (c === null || c === undefined || c === false) continue;
    node.append(c instanceof Node ? c : document.createTextNode(String(c)));
  }
  return node;
}
