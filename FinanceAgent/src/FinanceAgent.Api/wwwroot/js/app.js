// Page routing, sign-in, dashboards (view + edit), the agent page and user administration.
"use strict";

const App = (() => {
  const main = () => document.getElementById("main");
  let me = null;
  let widgetCatalog = [];

  const RANGES = [
    { id: "last-12-months", label: "Last 12 months" },
    { id: "last-24-months", label: "Last 24 months" },
    { id: "all", label: "All 3 years" },
    { id: "ytd", label: "Year to date" },
    { id: "last-year", label: "Last calendar year" },
  ];

  // ---------- boot ----------
  async function start() {
    try {
      await Api.init();
    } catch (e) {
      main().replaceChildren(el("div", { class: "banner" }, "Couldn't start: " + e.message));
      return;
    }
    if (Api.isDemo() && !Api.demoUser()) return showPicker();
    try {
      me = await Api.get("/api/me");
    } catch (e) {
      if (Api.isDemo()) { Api.setDemoUser(null); return showPicker(e.message); }
      main().replaceChildren(el("div", { class: "banner" }, e.message));
      return;
    }
    document.getElementById("company").textContent = `${me.company} · data as of ${Fmt.date(me.asOfDate)}`;
    document.getElementById("who-name").textContent = me.name;
    document.getElementById("who-role").textContent = `${me.title} · ${roleName(me.role)}`;
    document.getElementById("who").hidden = false;
    document.getElementById("nav").hidden = false;
    document.getElementById("nav-users").hidden = !me.permissions.includes("admin");
    const sw = document.getElementById("switch-user");
    sw.textContent = Api.isDemo() ? "Switch user" : "Sign out";
    sw.onclick = () => Api.signOut();
    widgetCatalog = await Api.get("/api/widgets");
    window.addEventListener("hashchange", route);
    route();
  }

  const roleName = (r) => ({ ProjectManager: "Project manager" })[r] || r;

  function route() {
    Charts.hideTip();
    const page = (location.hash.replace(/^#\//, "").split("/")[0]) || "dashboards";
    document.querySelectorAll(".nav a").forEach((a) => a.classList.toggle("active", a.dataset.route === page));
    if (page === "ask") return askPage();
    if (page === "users" && me.permissions.includes("admin")) return usersPage();
    return dashboardsPage();
  }

  // ---------- demo sign-in ----------
  function showPicker(message) {
    const users = Api.config.demoUsers || [];
    main().replaceChildren(el("div", { class: "picker" },
      el("h1", { text: "Choose a sample user" }),
      el("p", { class: "page-sub", text: "Demo mode, with made-up data. Each person sees a different slice of the numbers, so you can check the access levels. In production, people sign in with their work account instead." }),
      message ? el("div", { class: "banner", text: message }) : null,
      el("div", { class: "picker-grid" }, users.map((u) => el("button", {
        class: "person", type: "button",
        onclick: () => { Api.setDemoUser(u.email); location.hash = "#/dashboards"; location.reload(); },
      }, el("div", { class: "person-name", text: u.name }), el("div", { class: "person-meta", text: `${u.title} · ${roleName(u.role)}` }), el("div", { class: "person-meta", text: u.email }))))));
  }

  // ---------- dashboards ----------
  const state = { dashboards: [], activeId: null, editing: false, period: localStorage.getItem("financeAgent.range") || "last-12-months" };

  async function dashboardsPage() {
    main().replaceChildren(el("p", { class: "muted", text: "Loading…" }));
    try {
      state.dashboards = await Api.get("/api/dashboards");
    } catch (e) {
      main().replaceChildren(el("div", { class: "banner", text: e.message }));
      return;
    }
    if (!state.dashboards.some((d) => d.id === state.activeId)) state.activeId = state.dashboards[0]?.id ?? null;
    renderDashboards();
  }

  const active = () => state.dashboards.find((d) => d.id === state.activeId);

  async function save(d) {
    const saved = await Api.put(`/api/dashboards/${d.id}`, { name: d.name, layout: d.layout });
    Object.assign(d, saved);
  }

  function renderDashboards() {
    const d = active();
    const tabs = el("div", { class: "tabs", role: "tablist" },
      state.dashboards.map((x) => el("button", {
        class: "tab" + (x.id === state.activeId ? " active" : ""), role: "tab", type: "button",
        "aria-selected": String(x.id === state.activeId),
        onclick: () => { state.activeId = x.id; renderDashboards(); },
      }, x.name)),
      el("button", {
        class: "tab", type: "button", title: "New dashboard",
        onclick: async () => {
          const created = await Api.post("/api/dashboards", { name: "New dashboard", layout: [{ widget: "kpis", size: "full" }] });
          state.dashboards.push(created);
          state.activeId = created.id;
          state.editing = true;
          renderDashboards();
        },
      }, "+ New"));

    const rangeSelect = el("select", { "aria-label": "Date range", onchange: (e) => { state.period = e.target.value; localStorage.setItem("financeAgent.range", state.period); refreshGrid(); } },
      RANGES.map((r) => el("option", { value: r.id, selected: r.id === state.period ? true : null }, r.label)));

    const toolbar = el("div", { class: "toolbar" },
      el("label", { class: "field" }, "Date range (trend and breakdown widgets)", rangeSelect),
      el("div", { class: "spacer" }),
      d ? el("button", { class: "btn" + (state.editing ? " btn-primary" : ""), type: "button", onclick: () => { state.editing = !state.editing; renderDashboards(); } }, state.editing ? "Done" : "Edit dashboard") : null);

    const page = [el("div", { class: "page-head" }, el("h1", { text: "Dashboards" }), el("span", { class: "page-sub", text: `What you see depends on your role (${roleName(me.role)}).` })), tabs, toolbar];
    if (!d) {
      page.push(el("p", { class: "muted", text: "No dashboards yet. Click + New to make one." }));
      main().replaceChildren(...page);
      return;
    }
    if (state.editing) page.push(editBar(d));
    page.push(el("div", { class: "grid", id: "grid" }));
    main().replaceChildren(...page);
    refreshGrid();
  }

  function editBar(d) {
    const used = new Set(d.layout.map((l) => l.widget));
    const add = el("select", { "aria-label": "Add a widget" },
      el("option", { value: "" }, "Add a widget…"),
      widgetCatalog.filter((w) => !used.has(w.id)).map((w) => el("option", { value: w.id }, `${w.title} — ${w.description}`)));
    add.addEventListener("change", async () => {
      const w = widgetCatalog.find((x) => x.id === add.value);
      if (!w) return;
      d.layout.push({ widget: w.id, size: w.defaultSize });
      await save(d);
      renderDashboards();
    });
    const name = el("input", { type: "text", value: d.name, "aria-label": "Dashboard name", maxlength: 60 });
    name.addEventListener("change", async () => { d.name = name.value.trim() || d.name; await save(d); renderDashboards(); });
    return el("div", { class: "edit-bar" },
      el("label", { class: "field" }, "Name", name),
      el("label", { class: "field" }, "Widgets you can add (only ones your role can see)", add),
      el("div", { class: "spacer", style: "flex:1" }),
      el("button", {
        class: "btn btn-danger", type: "button",
        onclick: async () => {
          if (!confirm(`Delete the dashboard "${d.name}"?`)) return;
          await Api.del(`/api/dashboards/${d.id}`);
          state.dashboards = state.dashboards.filter((x) => x.id !== d.id);
          state.activeId = state.dashboards[0]?.id ?? null;
          state.editing = false;
          renderDashboards();
        },
      }, "Delete dashboard"));
  }

  async function refreshGrid() {
    const grid = document.getElementById("grid");
    const d = active();
    if (!grid || !d) return;
    grid.classList.add("loading");
    const cache = new Map();
    const ctx = {
      period: state.period,
      get: (url) => { if (!cache.has(url)) cache.set(url, Api.get(url)); return cache.get(url); },
    };
    const cards = d.layout.map((item, index) => {
      const def = widgetCatalog.find((w) => w.id === item.widget);
      if (!def) return null;
      const body = el("div", { class: "card-body" });
      const actions = state.editing ? el("div", { class: "card-actions" },
        el("button", { class: "btn btn-icon", type: "button", title: "Move earlier", "aria-label": `Move ${def.title} earlier`, disabled: index === 0 ? true : null, onclick: () => move(d, index, -1) }, "↑"),
        el("button", { class: "btn btn-icon", type: "button", title: "Move later", "aria-label": `Move ${def.title} later`, disabled: index === d.layout.length - 1 ? true : null, onclick: () => move(d, index, 1) }, "↓"),
        el("button", { class: "btn btn-icon", type: "button", title: "Change width", onclick: async () => { item.size = item.size === "full" ? "half" : "full"; await save(d); renderDashboards(); } }, item.size === "full" ? "Half width" : "Full width"),
        el("button", { class: "btn btn-icon btn-danger", type: "button", title: "Remove", "aria-label": `Remove ${def.title}`, onclick: async () => { d.layout.splice(index, 1); await save(d); renderDashboards(); } }, "✕")) : null;
      const card = el("section", { class: `card ${item.size}` + (state.editing ? " editing" : ""), "aria-label": def.title },
        el("div", { class: "card-head" }, el("div", { class: "card-title" }, el("h2", { text: def.title }), el("div", { class: "card-sub", text: def.description })), actions),
        body);
      return { card, body, def };
    }).filter(Boolean);

    grid.replaceChildren(...cards.map((c) => c.card));
    await Promise.all(cards.map(async ({ body, def }) => {
      try {
        await Widgets.render[def.id](body, ctx);
      } catch (e) {
        body.replaceChildren(el("p", { class: "error", text: e.message }));
      }
    }));
    grid.classList.remove("loading");
  }

  async function move(d, index, delta) {
    const [item] = d.layout.splice(index, 1);
    d.layout.splice(index + delta, 0, item);
    await save(d);
    renderDashboards();
  }

  // ---------- ask the agent ----------
  let tools = null;
  const chat = { messages: [], context: null, busy: false };

  async function askPage() {
    const cfg = Api.config;
    const parts = [el("div", { class: "page-head" }, el("h1", { text: "Ask the agent" }))];
    if (cfg.copilotEmbedUrl) {
      parts.push(el("iframe", { class: "agent-frame", src: cfg.copilotEmbedUrl, title: "Finance agent chat" }));
      if (cfg.copilotTeamsUrl) parts.push(el("p", {}, el("a", { href: cfg.copilotTeamsUrl, target: "_blank", rel: "noopener" }, "Open the agent in Teams")));
    } else {
      parts.push(chatPanel());
    }
    const testerCard = el("details", { class: "card tester" },
      el("summary", {}, el("strong", { text: "Try the agent's tools directly" }), el("span", { class: "card-sub", text: " · the raw data the agent receives" })));
    parts.push(testerCard);
    main().replaceChildren(...parts);
    if (!cfg.copilotEmbedUrl) {
      if (chat.messages.length === 0) {
        try { addAgentMessage(await Api.get("/api/agent/welcome")); } catch (e) { addError(e.message); }
      } else renderMessages();
      document.getElementById("chat-input")?.focus();
    }
    await toolTester(testerCard);
  }

  function chatPanel() {
    const input = el("textarea", { id: "chat-input", class: "chat-input", rows: 1, placeholder: "Ask about results, cash, receivables, projects, the pipeline…", "aria-label": "Your question", maxlength: 1000 });
    input.addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.shiftKey) { e.preventDefault(); send(input.value); } });
    const form = el("form", { class: "chat-form", onsubmit: (e) => { e.preventDefault(); send(input.value); } },
      input, el("button", { class: "btn btn-primary", type: "submit" }, "Send"));
    return el("section", { class: "card chat" },
      el("div", { class: "chat-head" },
        el("div", {}, el("h2", { text: "Finance agent" }), el("div", { class: "card-sub", text: "Demo agent running on this computer. It stands in for the Copilot Studio agent: same tools, same access rules, no AI service." })),
        el("button", { class: "btn btn-ghost", type: "button", onclick: async () => { chat.messages = []; chat.context = null; renderMessages(); addAgentMessage(await Api.get("/api/agent/welcome")); } }, "New chat")),
      el("div", { class: "chat-log", id: "chat-log", "aria-live": "polite" }),
      el("div", { class: "chips", id: "chat-chips" }),
      form);
  }

  async function send(text) {
    text = (text || "").trim();
    if (!text || chat.busy) return;
    const input = document.getElementById("chat-input");
    if (input) input.value = "";
    chat.messages.push({ role: "user", text });
    chat.busy = true;
    renderMessages();
    try {
      const reply = await Api.post("/api/agent/chat", { message: text, context: chat.context });
      chat.busy = false;
      addAgentMessage(reply);
    } catch (e) {
      chat.busy = false;
      addError(e.message);
    }
  }

  function addAgentMessage(reply) {
    chat.context = reply.context;
    chat.messages.push({ role: "agent", reply });
    renderMessages();
  }
  function addError(message) {
    chat.messages.push({ role: "agent", reply: { blocks: [{ type: "text", text: "Something went wrong: " + message }], toolCalls: [], suggestions: [] } });
    renderMessages();
  }

  function renderMessages() {
    const log = document.getElementById("chat-log");
    if (!log) return;
    log.replaceChildren(...chat.messages.map((m) => m.role === "user"
      ? el("div", { class: "msg msg-user" }, el("div", { class: "bubble", text: m.text }))
      : el("div", { class: "msg msg-agent" }, el("div", { class: "bubble" }, renderBlocks(m.reply.blocks), renderToolCalls(m.reply.toolCalls)))));
    if (chat.busy) log.append(el("div", { class: "msg msg-agent" }, el("div", { class: "bubble typing", text: "Looking that up…" })));
    log.scrollTop = log.scrollHeight;
    const last = [...chat.messages].reverse().find((m) => m.role === "agent");
    const chips = document.getElementById("chat-chips");
    chips.replaceChildren(...((!chat.busy && last?.reply.suggestions) || []).map((s) =>
      el("button", { class: "chip", type: "button", onclick: () => send(s) }, s)));
  }

  function renderBlocks(blocks) {
    return el("div", { class: "blocks" }, blocks.map((b) => {
      if (b.type === "heading") return el("h3", { class: "msg-heading", text: b.text });
      if (b.type === "list") return el("ul", {}, b.items.map((i) => el("li", { text: i })));
      if (b.type === "table") return el("div", { class: "table-wrap" }, el("table", {},
        el("thead", {}, el("tr", {}, b.columns.map((c, i) => el("th", { class: i > 0 && /^[-+$\d–]/.test(b.rows[0]?.[i] ?? "") ? "num" : null, text: c })))),
        el("tbody", {}, b.rows.map((r) => el("tr", {}, r.map((c, i) => el("td", { class: i > 0 && /^[-+$\d–]/.test(c) ? "num" : null, text: c })))))));
      return el("p", { text: b.text });
    }));
  }

  function renderToolCalls(calls) {
    if (!calls || !calls.length) return null;
    const label = { ok: "", denied: " · access denied", error: " · error" };
    return el("details", { class: "tools-used" },
      el("summary", { text: `Tools used (${calls.length})` }),
      el("ul", {}, calls.map((c) => el("li", {},
        el("code", { text: `${c.tool}(${Object.entries(c.args).map(([k, v]) => `${k}: "${v}"`).join(", ")})` }),
        label[c.status] || ""))));
  }

  async function toolTester(card) {
    card.append(el("p", { class: "card-sub", text: `These are the tools the agent calls. Running one shows exactly what the agent would get for ${me.name}: the same data and the same access limits.` }));
    if (!tools) {
      const swagger = await (await fetch("/connector/swagger.json")).json();
      tools = Object.entries(swagger.paths).map(([path, ops]) => ({ path, ...ops.get }));
    }
    const pick = el("select", { "aria-label": "Tool" }, tools.map((t) => el("option", { value: t.operationId }, `${t.operationId} — ${t.summary}`)));
    const params = el("div", { class: "tool-form" });
    const out = el("pre", { class: "json", "aria-live": "polite" });
    const desc = el("p", { class: "note" });
    const drawParams = () => {
      const t = tools.find((x) => x.operationId === pick.value);
      desc.textContent = t.description;
      params.replaceChildren(...t.parameters.map((p) => {
        const input = p.enum
          ? el("select", { name: p.name }, el("option", { value: "" }, "(default)"), p.enum.map((v) => el("option", { value: v }, v)))
          : el("input", { name: p.name, type: p.type === "integer" ? "number" : "text", placeholder: p.default !== undefined ? String(p.default) : "" });
        return el("label", { class: "field", title: p.description }, p.name + (p.required ? " (required)" : ""), input);
      }), el("button", { class: "btn btn-primary", type: "button", onclick: run }, "Run"));
    };
    async function run() {
      const t = tools.find((x) => x.operationId === pick.value);
      const q = new URLSearchParams();
      params.querySelectorAll("[name]").forEach((i) => { if (i.value) q.set(i.name, i.value); });
      out.textContent = "Running…";
      try {
        out.textContent = JSON.stringify(await Api.get(t.path + (q.toString() ? "?" + q : "")), null, 2);
      } catch (e) {
        out.textContent = `Error ${e.status ?? ""}: ${e.message}`;
      }
    }
    pick.addEventListener("change", () => { drawParams(); out.textContent = ""; });
    card.append(el("label", { class: "field" }, "Tool", pick), desc, params, out);
    drawParams();
  }

  // ---------- users & access ----------
  async function usersPage() {
    main().replaceChildren(el("p", { class: "muted", text: "Loading…" }));
    let data;
    try { data = await Api.get("/api/admin/users"); } catch (e) { main().replaceChildren(el("div", { class: "banner", text: e.message })); return; }

    const roles = data.roles.map((r) => r.role);
    const roleSelect = (value) => el("select", { "aria-label": "Role" }, roles.map((r) => el("option", { value: r, selected: r === value ? true : null }, roleName(r))));

    const matrix = el("section", { class: "card" },
      el("h2", { text: "What each role can see" }),
      el("p", { class: "card-sub", text: "Enforced on the server for the dashboards and for the agent. Changing someone's role takes effect on their next request." }),
      Widgets.table([
        { label: "Role", value: (r) => roleName(r.role) },
        { label: "Can see", value: (r) => r.permissions.join(", ") },
        { label: "Projects", value: (r) => r.projectScope },
      ], data.roles));

    const rows = data.users.map((u) => {
      const name = el("input", { type: "text", value: u.name, "aria-label": "Name" });
      const email = el("input", { type: "email", value: u.email, "aria-label": "Email" });
      const title = el("input", { type: "text", value: u.title, "aria-label": "Title" });
      const role = roleSelect(u.role);
      const activeBox = el("input", { type: "checkbox", checked: u.active ? true : null, "aria-label": "Active" });
      const msg = el("span", { class: "status-msg" });
      const saveBtn = el("button", {
        class: "btn btn-icon", type: "button",
        onclick: async () => {
          msg.textContent = ""; msg.className = "status-msg";
          try {
            await Api.put(`/api/admin/users/${u.id}`, { name: name.value, email: email.value, title: title.value, role: role.value, active: activeBox.checked });
            msg.textContent = "Saved"; msg.classList.add("ok");
          } catch (e) { msg.textContent = e.message; msg.classList.add("err"); }
        },
      }, "Save");
      return el("tr", {}, el("td", {}, name), el("td", {}, email), el("td", {}, title), el("td", {}, role), el("td", {}, activeBox), el("td", {}, saveBtn, msg));
    });

    const nName = el("input", { type: "text", placeholder: "Full name", "aria-label": "New user name" });
    const nEmail = el("input", { type: "email", placeholder: "work email", "aria-label": "New user email" });
    const nTitle = el("input", { type: "text", placeholder: "Job title", "aria-label": "New user title" });
    const nRole = roleSelect("Sales");
    const nMsg = el("span", { class: "status-msg" });

    const users = el("section", { class: "card" },
      el("h2", { text: "Users" }),
      el("p", { class: "card-sub", text: Api.isDemo()
        ? "In production, each person's email must match the work account they sign in with."
        : "Each person's email must match the work account they sign in with." }),
      el("div", { class: "table-wrap" }, el("table", {},
        el("thead", {}, el("tr", {}, ["Name", "Email", "Title", "Role", "Active", ""].map((h) => el("th", { text: h })))),
        el("tbody", {}, rows))),
      el("div", { class: "users-actions" },
        el("label", { class: "field" }, "Name", nName), el("label", { class: "field" }, "Email", nEmail),
        el("label", { class: "field" }, "Title", nTitle), el("label", { class: "field" }, "Role", nRole),
        el("button", {
          class: "btn btn-primary", type: "button",
          onclick: async () => {
            nMsg.textContent = ""; nMsg.className = "status-msg";
            try { await Api.post("/api/admin/users", { name: nName.value, email: nEmail.value, title: nTitle.value, role: nRole.value }); usersPage(); }
            catch (e) { nMsg.textContent = e.message; nMsg.classList.add("err"); }
          },
        }, "Add user"), nMsg));

    main().replaceChildren(el("div", { class: "page-head" }, el("h1", { text: "Users & access" })), matrix, el("div", { style: "height:16px" }), users);
  }

  return { start };
})();

App.start();
