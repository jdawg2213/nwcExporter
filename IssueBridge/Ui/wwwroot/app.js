"use strict";

// ---------------------------------------------------------------- basics

const $ = (sel, root = document) => root.querySelector(sel);
const $$ = (sel, root = document) => [...root.querySelectorAll(sel)];
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

const key = (() => {
  const fromUrl = new URLSearchParams(location.search).get("key");
  if (fromUrl) { sessionStorage.setItem("ib-key", fromUrl); history.replaceState(null, "", "/"); }
  return sessionStorage.getItem("ib-key") || "";
})();

async function api(path, { method = "GET", body } = {}) {
  const res = await fetch(path, {
    method,
    headers: { "X-IssueBridge-Key": key, ...(body !== undefined ? { "Content-Type": "application/json" } : {}) },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  if (res.status === 403) throw new Error("This window has lost its connection to IssueBridge. Close it and start IssueBridge again.");
  const text = await res.text();
  const data = text ? JSON.parse(text) : null;
  if (!res.ok) throw new Error((data && data.error) || `Request failed (${res.status})`);
  return data;
}

/** Starts a background job and follows it until it finishes. */
async function runJob(startPath, body, { onLog } = {}) {
  const { jobId } = await api(startPath, { method: "POST", body });
  let shown = 0;
  for (;;) {
    await new Promise(r => setTimeout(r, 400));
    const job = await api(`/api/jobs/${jobId}`);
    for (; shown < job.log.length; shown++) {
      logLine(job.log[shown]);
      onLog && onLog(job.log[shown]);
    }
    if (job.state === "done") return job.result;
    if (job.state === "failed") throw new Error(job.error || "Something went wrong.");
  }
}

// Keep the program running while this window is open.
setInterval(() => api("/api/ping", { method: "POST" }).catch(() => {}), 15000);
api("/api/ping", { method: "POST" }).catch(() => {});

// ---------------------------------------------------------------- state

const state = {
  source: "procore",
  status: null,
  parents: { procore: null, acc: null },     // companies / hubs
  projects: { procore: [], acc: [] },
  issues: { procore: null, acc: null },      // loaded rows
  loadedProject: { procore: null, acc: null },// {id, name}
  selected: { procore: new Set(), acc: new Set() },
  statusFilter: { procore: new Set(), acc: new Set() },
  search: "",
  sort: { key: "number", desc: false },
  pickerError: { procore: null, acc: null },
};

const SERVICE_NAME = { procore: "Procore", acc: "ACC" };

// ---------------------------------------------------------------- status bar, log, toast

function setStatus(text, working = false) {
  $("#status-text").textContent = text;
  $(".statusbar").classList.toggle("working", working);
}

function logLine(line) {
  const log = $("#log");
  const time = new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", second: "2-digit" });
  log.textContent += `${time}  ${line}\n`;
  log.scrollTop = log.scrollHeight;
}

let toastTimer;
function toast(message, isError = false) {
  const t = $("#toast");
  t.textContent = message;
  t.classList.toggle("error", isError);
  t.classList.remove("hidden");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.add("hidden"), isError ? 9000 : 5000);
}

$("#toggle-log").onclick = () => $("#log-panel").classList.toggle("hidden");
$("#close-log").onclick = () => $("#log-panel").classList.add("hidden");

function busy(button, on) {
  button.classList.toggle("busy", on);
  button.disabled = on;
}

// ---------------------------------------------------------------- connections

async function refreshStatus() {
  state.status = await api("/api/status");
  for (const service of ["procore", "acc"]) {
    const s = state.status[service];
    const pill = $(`#conn-${service}`);
    pill.classList.toggle("ok", s.configured && s.signedIn);
    pill.classList.toggle("needs", !(s.configured && s.signedIn));
    pill.querySelector(".conn-state").textContent =
      !s.configured ? "Set up" : s.signedIn ? (service === "procore" && s.serviceAccount ? "Service account" : "Signed in") : "Sign in";
    pill.title = !s.configured ? `Add your ${SERVICE_NAME[service]} app in Settings`
      : s.signedIn ? `Click to sign out of ${SERVICE_NAME[service]}` : `Sign in to ${SERVICE_NAME[service]}`;
  }
}

async function signIn(service) {
  setStatus(`Waiting for you to sign in to ${SERVICE_NAME[service]} in your browser…`, true);
  try {
    await runJob(`/api/login/${service}`);
    await refreshStatus();
    state.parents[service] = null;
    state.pickerError[service] = null;
    toast(`Signed in to ${SERVICE_NAME[service]}.`);
    setStatus("Ready");
    return true;
  } catch (e) {
    setStatus("Ready");
    toast(e.message, true);
    return false;
  }
}

for (const pill of $$(".conn")) {
  pill.onclick = async () => {
    const service = pill.dataset.service;
    const s = state.status[service];
    if (!s.configured) return openSettings(service === "acc" ? "pane-acc" : "pane-procore");
    if (s.signedIn && !(service === "procore" && s.serviceAccount)) {
      if (!confirm(`Sign out of ${SERVICE_NAME[service]}?`)) return;
      await api(`/api/logout/${service}`, { method: "POST" });
      state.parents[service] = null;
      state.projects[service] = [];
      await refreshStatus();
      return render();
    }
    if (!s.signedIn && await signIn(service)) render();
  };
}

// ---------------------------------------------------------------- source tabs & pickers

for (const tab of $$(".tab")) {
  tab.onclick = () => {
    state.source = tab.dataset.source;
    $$(".tab").forEach(t => t.classList.toggle("active", t === tab));
    $("#search").value = state.search = "";
    render();
  };
}

function showNotice({ title, text, icon = "info", error = false, action }) {
  const n = $("#notice");
  const icons = {
    info: '<svg viewBox="0 0 24 24" width="22" height="22"><path fill="currentColor" d="M12 2a10 10 0 1 1 0 20 10 10 0 0 1 0-20Zm1 8h-2v7h2v-7Zm0-4h-2v2h2V6Z"/></svg>',
    key: '<svg viewBox="0 0 24 24" width="22" height="22"><path fill="currentColor" d="M7 14a3 3 0 1 1 0-6 3 3 0 0 1 0 6Zm5.6-4A6 6 0 1 0 12.6 14H15v3h3v-3h3v-4h-8.4Z"/></svg>',
    list: '<svg viewBox="0 0 24 24" width="22" height="22"><path fill="currentColor" d="M4 6h2v2H4V6Zm4 0h12v2H8V6Zm-4 5h2v2H4v-2Zm4 0h12v2H8v-2Zm-4 5h2v2H4v-2Zm4 0h12v2H8v-2Z"/></svg>',
    warn: '<svg viewBox="0 0 24 24" width="22" height="22"><path fill="currentColor" d="M12 2 1 21h22L12 2Zm1 15h-2v2h2v-2Zm0-7h-2v5h2v-5Z"/></svg>',
  };
  n.className = "notice" + (error ? " error" : "");
  n.innerHTML = `<div class="notice-icon">${icons[icon]}</div>
    <div class="grow"><h3>${esc(title)}</h3><p>${esc(text)}</p></div>
    ${action ? `<button class="btn primary" id="notice-action">${esc(action.label)}</button>` : ""}`;
  if (action) $("#notice-action").onclick = action.run;
  $("#workspace").classList.add("hidden");
}

function hideNotice() { $("#notice").classList.add("hidden"); }

function fillSelect(select, items, selectedId, placeholder) {
  select.innerHTML = `<option value="">${esc(placeholder)}</option>` +
    items.map(i => `<option value="${esc(i.id)}"${String(i.id) === String(selectedId) ? " selected" : ""}>${esc(i.name)}</option>`).join("");
}

async function render() {
  const source = state.source;
  const s = state.status[source];
  const parentSel = $("#parent-select"), projectSel = $("#project-select");
  $("#parent-label").textContent = source === "procore" ? "Company" : "ACC account";
  $("#copy-btn").classList.toggle("hidden", source !== "procore");

  const disablePickers = () => {
    parentSel.disabled = projectSel.disabled = $("#load-btn").disabled = true;
    fillSelect(parentSel, [], "", "—");
    fillSelect(projectSel, [], "", "—");
  };

  if (!s.configured) {
    disablePickers();
    return showNotice({
      icon: "key", title: `Connect ${SERVICE_NAME[source]}`,
      text: source === "procore"
        ? "Add your Procore app's client ID and secret in Settings. You only do this once."
        : "Add your Autodesk (APS) app's client ID in Settings. You only do this once.",
      action: { label: "Open settings", run: () => openSettings(source === "acc" ? "pane-acc" : "pane-procore") },
    });
  }
  if (!s.signedIn) {
    disablePickers();
    return showNotice({
      icon: "key", title: `Sign in to ${SERVICE_NAME[source]}`,
      text: "Your browser opens so you can sign in with your own account. IssueBridge remembers it after that.",
      action: { label: `Sign in to ${SERVICE_NAME[source]}`, run: async () => { if (await signIn(source)) render(); } },
    });
  }

  parentSel.disabled = false;
  if (!state.parents[source] && !state.pickerError[source]) {
    fillSelect(parentSel, [], "", "Loading…");
    try {
      state.parents[source] = await api(source === "procore" ? "/api/procore/companies" : "/api/acc/hubs");
    } catch (e) {
      state.pickerError[source] = e.message;
    }
    if (state.source !== source) return;
  }
  if (state.pickerError[source]) {
    disablePickers();
    return showNotice({
      icon: "warn", error: true, title: `Couldn't read your ${SERVICE_NAME[source]} ${source === "procore" ? "companies" : "accounts"}`,
      text: state.pickerError[source],
      action: { label: "Sign in again", run: async () => { state.pickerError[source] = null; if (await signIn(source)) render(); } },
    });
  }

  const ui = state.status.ui || {};
  const parents = state.parents[source];
  const rememberedParent = source === "procore" ? ui.procoreCompanyId : ui.accHubId;
  const parentId = parentSel.dataset.source === source && parentSel.value
    ? parentSel.value
    : (parents.some(p => String(p.id) === String(rememberedParent)) ? rememberedParent : parents.length === 1 ? parents[0].id : "");
  fillSelect(parentSel, parents, parentId, parents.length ? `Choose ${source === "procore" ? "a company" : "an account"}` : "None found");
  parentSel.dataset.source = source;
  await loadProjects(parentId);

  if (state.issues[source]) {
    hideNotice();
    $("#workspace").classList.remove("hidden");
    renderTable();
  } else {
    showNotice({
      icon: "list", title: "Choose a project",
      text: `Pick the ${source === "procore" ? "company" : "account"} and project above, then click Load issues.`,
    });
  }
}

async function loadProjects(parentId) {
  const source = state.source;
  const projectSel = $("#project-select");
  if (!parentId) {
    fillSelect(projectSel, [], "", "—");
    projectSel.disabled = true;
    $("#load-btn").disabled = true;
    return;
  }
  projectSel.disabled = true;
  fillSelect(projectSel, [], "", "Loading projects…");
  try {
    const url = source === "procore" ? `/api/procore/projects?companyId=${encodeURIComponent(parentId)}` : `/api/acc/projects?hubId=${encodeURIComponent(parentId)}`;
    state.projects[source] = await api(url);
  } catch (e) {
    state.projects[source] = [];
    toast(e.message, true);
  }
  if (state.source !== source) return;
  const ui = state.status.ui || {};
  const remembered = state.loadedProject[source]?.id || (source === "procore" ? ui.procoreProjectId : ui.accProjectId);
  const list = state.projects[source];
  fillSelect(projectSel, list, list.some(p => String(p.id) === String(remembered)) ? remembered : "", list.length ? "Choose a project" : "No projects found");
  projectSel.disabled = false;
  $("#load-btn").disabled = !projectSel.value;
}

$("#parent-select").onchange = e => {
  state.status.ui = { ...(state.status.ui || {}), [state.source === "procore" ? "procoreCompanyId" : "accHubId"]: e.target.value };
  loadProjects(e.target.value);
};
$("#project-select").onchange = e => { $("#load-btn").disabled = !e.target.value; };

$("#load-btn").onclick = async () => {
  const source = state.source;
  const projectSel = $("#project-select");
  const project = { id: projectSel.value, name: projectSel.selectedOptions[0]?.textContent || projectSel.value };
  const btn = $("#load-btn");
  busy(btn, true);
  setStatus(`Loading issues from ${project.name}…`, true);
  try {
    const rows = await runJob("/api/issues/load", {
      source, projectId: project.id, companyId: source === "procore" ? $("#parent-select").value : null,
    }, { onLog: line => setStatus(line, true) });
    state.issues[source] = rows;
    state.loadedProject[source] = project;
    state.selected[source].clear();
    state.statusFilter[source].clear();
    const withView = rows.filter(r => r.view !== "none").length;
    setStatus(`${rows.length} issues loaded from ${project.name} · ${withView} with a 3D viewpoint`);
    if (state.source === source) render();
  } catch (e) {
    setStatus("Couldn't load issues");
    toast(e.message, true);
  } finally {
    busy(btn, false);
  }
};

// ---------------------------------------------------------------- table

const STATUS_CLASS = s => {
  const v = (s || "").toLowerCase().replace(/ /g, "_");
  if (["open", "new", "initiated"].includes(v)) return "open";
  if (["closed", "resolved", "completed", "void", "done", "work_completed"].includes(v)) return "done";
  if (["draft"].includes(v)) return "draft";
  if (["not_approved", "in_dispute"].includes(v)) return "bad";
  return "active";
};
const prettyStatus = s => s ? s.replace(/_/g, " ").replace(/^./, c => c.toUpperCase()) : "No status";

const VIEW_ICON = {
  camera: '<svg viewBox="0 0 24 24" width="15" height="15"><path fill="currentColor" d="M9 4h6l1.8 2H20a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h3.2L9 4Zm3 4a5 5 0 1 0 0 10 5 5 0 0 0 0-10Zm0 2a3 3 0 1 1 0 6 3 3 0 0 1 0-6Z"/></svg> Camera',
  pushpin: '<svg viewBox="0 0 24 24" width="15" height="15"><path fill="currentColor" d="M12 2a7 7 0 0 1 7 7c0 5-7 13-7 13S5 14 5 9a7 7 0 0 1 7-7Zm0 4.5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5Z"/></svg> Pin only',
  none: "No 3D location",
};

function visibleRows() {
  const source = state.source;
  const rows = state.issues[source] || [];
  const filter = state.statusFilter[source];
  const q = state.search.trim().toLowerCase();
  const out = rows.filter(r =>
    (filter.size === 0 || filter.has(prettyStatus(r.status))) &&
    (!q || [r.number, r.title, r.assignee, r.location, r.description, r.type, r.trade].some(v => String(v || "").toLowerCase().includes(q))));
  const { key: k, desc } = state.sort;
  const num = v => (v === "" || v == null || isNaN(+v)) ? Infinity : +v;
  out.sort((a, b) => {
    let c = k === "number" ? num(a.number) - num(b.number) : String(a[k] || "￿").localeCompare(String(b[k] || "￿"), undefined, { numeric: true });
    if (c === 0) c = num(a.number) - num(b.number);
    return desc ? -c : c;
  });
  return out;
}

/** Issues an action applies to: the selected ones, or else every issue in view. */
function targetRows() {
  const sel = state.selected[state.source];
  const visible = visibleRows();
  return sel.size ? (state.issues[state.source] || []).filter(r => sel.has(r.id)) : visible;
}

function renderChips() {
  const source = state.source;
  const counts = new Map();
  for (const r of state.issues[source] || []) counts.set(prettyStatus(r.status), (counts.get(prettyStatus(r.status)) || 0) + 1);
  const filter = state.statusFilter[source];
  const total = (state.issues[source] || []).length;
  $("#status-chips").innerHTML =
    `<button class="chip${filter.size === 0 ? " on" : ""}" data-status="">All <b>${total}</b></button>` +
    [...counts].sort((a, b) => b[1] - a[1]).map(([s, n]) =>
      `<button class="chip${filter.has(s) ? " on" : ""}" data-status="${esc(s)}">${esc(s)} <b>${n}</b></button>`).join("");
  for (const chip of $$(".chip", $("#status-chips"))) {
    chip.onclick = () => {
      const s = chip.dataset.status;
      if (!s) filter.clear(); else filter.has(s) ? filter.delete(s) : filter.add(s);
      renderTable();
    };
  }
}

function renderTable() {
  const source = state.source;
  const rows = visibleRows();
  const sel = state.selected[source];
  const today = new Date().toISOString().slice(0, 10);
  renderChips();

  $("#issue-rows").innerHTML = rows.map(r => {
    const overdue = r.dueDate && r.dueDate < today && STATUS_CLASS(r.status) !== "done";
    const meta = [r.type, r.trade, r.priority && `${r.priority} priority`, r.comments ? `${r.comments} comment${r.comments > 1 ? "s" : ""}` : ""].filter(Boolean).join(" · ");
    return `<tr data-id="${esc(r.id)}" class="${sel.has(r.id) ? "selected" : ""}">
      <td class="check"><input type="checkbox" ${sel.has(r.id) ? "checked" : ""} aria-label="Select"></td>
      <td class="num">${esc(r.number)}</td>
      <td><div class="title">${esc(r.title || "(no title)")}</div>
        ${r.description ? `<div class="desc">${esc(r.description)}</div>` : ""}
        ${meta ? `<div class="meta">${esc(meta)}</div>` : ""}</td>
      <td><span class="pill ${STATUS_CLASS(r.status)}">${esc(prettyStatus(r.status))}</span></td>
      <td>${esc(r.assignee) || '<span class="muted">—</span>'}</td>
      <td class="nowrap ${overdue ? "overdue" : ""}">${esc(formatDate(r.dueDate)) || '<span class="muted">—</span>'}</td>
      <td>${esc(r.location) || '<span class="muted">—</span>'}</td>
      <td><span class="view ${r.view}">${VIEW_ICON[r.view]}</span></td>
    </tr>`;
  }).join("");
  $("#table-empty").classList.toggle("hidden", rows.length > 0);

  for (const th of $$("th.sortable")) {
    th.classList.toggle("sorted", th.dataset.sort === state.sort.key);
    th.classList.toggle("desc", th.dataset.sort === state.sort.key && state.sort.desc);
  }
  const allSel = rows.length > 0 && rows.every(r => sel.has(r.id));
  $("#select-all").checked = allSel;
  $("#select-all").indeterminate = !allSel && rows.some(r => sel.has(r.id));
  updateActions();
}

function updateActions() {
  const sel = state.selected[state.source];
  const targets = targetRows();
  const n = targets.length;
  const withView = targets.filter(r => r.view !== "none").length;
  $("#selection-count").textContent = sel.size ? `${sel.size} selected` : "";
  const exp = $("#export-btn");
  exp.lastChild.textContent = ` Export ${!sel.size && n === (state.issues[state.source] || []).length ? "all " + n : n} to Navisworks`;
  exp.disabled = withView === 0;
  exp.title = withView === 0 ? "None of these issues has a 3D location" : `${withView} of ${n} have a 3D viewpoint`;
  const copy = $("#copy-btn");
  copy.lastChild.textContent = ` Copy ${n} to ACC…`;
  copy.disabled = n === 0;
}

function formatDate(d) {
  if (!d) return "";
  const dt = new Date(d.length === 10 ? d + "T00:00:00" : d);
  return isNaN(dt) ? d : dt.toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" });
}

$("#issue-rows").onclick = e => {
  const tr = e.target.closest("tr");
  if (!tr) return;
  const sel = state.selected[state.source];
  const id = tr.dataset.id;
  sel.has(id) ? sel.delete(id) : sel.add(id);
  renderTable();
};
$("#select-all").onchange = e => {
  const sel = state.selected[state.source];
  for (const r of visibleRows()) e.target.checked ? sel.add(r.id) : sel.delete(r.id);
  renderTable();
};
$("#search").oninput = e => { state.search = e.target.value; renderTable(); };
for (const th of $$("th.sortable")) {
  th.onclick = () => {
    state.sort = { key: th.dataset.sort, desc: state.sort.key === th.dataset.sort ? !state.sort.desc : false };
    renderTable();
  };
}

// ---------------------------------------------------------------- export

let lastDownload = null;

function download(url) {
  const a = document.createElement("a");
  a.href = url;
  a.download = "";
  document.body.appendChild(a);
  a.click();
  a.remove();
}

$("#export-btn").onclick = async () => {
  const source = state.source;
  const project = state.loadedProject[source];
  const btn = $("#export-btn");
  busy(btn, true);
  try {
    const res = await api("/api/export", {
      method: "POST",
      body: { source, projectId: project.id, projectName: project.name, ids: targetRows().map(r => r.id) },
    });
    lastDownload = res.url;
    download(res.url);
    logLine(`Exported ${res.written} viewpoints to ${res.fileName}`);
    $("#export-body").innerHTML = `
      <p><span class="filename">${esc(res.fileName)}</span> is in your Downloads folder with <b>${res.written}</b> viewpoint${res.written === 1 ? "" : "s"}.</p>
      ${res.approximate ? `<p class="muted">${res.approximate} of them only had a pushpin, so their camera looks at the pin from a set distance.</p>` : ""}
      ${res.skipped.length ? `<p class="muted">${res.skipped.length} issue${res.skipped.length === 1 ? " has" : "s have"} no 3D location and ${res.skipped.length === 1 ? "was" : "were"} left out:</p>
        <div class="skipped">${res.skipped.map(esc).join("<br>")}</div>` : ""}
      <p><b>In Navisworks</b></p>
      <ol>
        <li>Open <b>View → Windows → Saved Viewpoints</b>.</li>
        <li>Right-click in the window and choose <b>Import Viewpoints</b>.</li>
        <li>Pick the file. The issues appear in a folder, grouped by status, with their details in each viewpoint's comments.</li>
      </ol>`;
    $("#export-dialog").showModal();
    setStatus(`Exported ${res.written} viewpoints`);
  } catch (e) {
    toast(e.message, true);
  } finally {
    busy(btn, false);
    updateActions();
  }
};
$("#export-again").onclick = e => { e.preventDefault(); if (lastDownload) download(lastDownload); };
$("#export-ok").onclick = $("#export-close").onclick = () => $("#export-dialog").close();

// ---------------------------------------------------------------- copy to ACC

const copy = { rows: [], preview: null };

$("#copy-btn").onclick = async () => {
  copy.rows = targetRows();
  copy.preview = null;
  if (!copy.rows.length) return;
  const acc = state.status.acc;
  if (!acc.configured) return openSettings("pane-acc");
  if (!acc.signedIn && !(await signIn("acc"))) return;

  $("#copy-summary").textContent = `${copy.rows.length} Procore issue${copy.rows.length === 1 ? "" : "s"} from ${state.loadedProject.procore.name}. Choose where they go in ACC, then preview before anything is created.`;
  $("#copy-results").classList.add("hidden");
  $("#copy-run").disabled = true;
  $("#copy-run").textContent = "Create issues";
  $("#copy-dialog").showModal();

  const hubSel = $("#copy-hub");
  if (!state.parents.acc) {
    fillSelect(hubSel, [], "", "Loading…");
    try { state.parents.acc = await api("/api/acc/hubs"); }
    catch (e) { toast(e.message, true); return; }
  }
  const ui = state.status.ui || {};
  const hubs = state.parents.acc;
  const hubId = hubs.some(h => h.id === ui.accHubId) ? ui.accHubId : hubs.length === 1 ? hubs[0].id : "";
  fillSelect(hubSel, hubs, hubId, "Choose an account");
  await copyLoadProjects(hubId);
};

async function copyLoadProjects(hubId) {
  const sel = $("#copy-project");
  resetPreview();
  if (!hubId) { fillSelect(sel, [], "", "—"); sel.disabled = true; return copyLoadTypes(""); }
  sel.disabled = true;
  fillSelect(sel, [], "", "Loading projects…");
  let projects = [];
  try { projects = await api(`/api/acc/projects?hubId=${encodeURIComponent(hubId)}`); }
  catch (e) { toast(e.message, true); }
  // Prefer the ACC project with the same name as the Procore project, then the last one used.
  const norm = s => String(s || "").toLowerCase().replace(/[^a-z0-9]+/g, " ").trim();
  const procoreName = norm(state.loadedProject.procore?.name);
  const remembered = (state.status.ui || {}).accProjectId;
  const pick = projects.find(p => norm(p.name) && (procoreName === norm(p.name) || procoreName.endsWith(" " + norm(p.name)) || norm(p.name).endsWith(" " + procoreName)))
    || projects.find(p => p.id === remembered || p.id === "b." + remembered || p.id.replace(/^b\./, "") === remembered);
  fillSelect(sel, projects, pick ? pick.id : "", "Choose a project");
  sel.disabled = false;
  await copyLoadTypes(sel.value);
}

async function copyLoadTypes(projectId) {
  const sel = $("#copy-type");
  resetPreview();
  if (!projectId) { fillSelect(sel, [], "", "Choose a project first"); sel.disabled = true; return; }
  sel.disabled = true;
  fillSelect(sel, [], "", "Loading issue types…");
  let types = [];
  try { types = await api(`/api/acc/issue-types?projectId=${encodeURIComponent(projectId)}`); }
  catch (e) { toast(e.message, true); }
  const settings = await api("/api/settings");
  const wanted = (settings.settings.sync.accIssueType || "").toLowerCase();
  const pick = types.find(t => t.id.toLowerCase() === wanted || t.title.toLowerCase() === wanted || t.name.toLowerCase() === wanted)
    || types.find(t => t.title.toLowerCase() === "clash") || types[0];
  fillSelect(sel, types, pick ? pick.id : "", types.length ? "Choose a type" : "No issue types");
  sel.disabled = false;
  $("#copy-preview").disabled = !sel.value;
}

function resetPreview() {
  copy.preview = null;
  $("#copy-results").classList.add("hidden");
  $("#copy-run").disabled = true;
  $("#copy-run").textContent = "Create issues";
  $("#copy-preview").disabled = !$("#copy-type").value;
}

$("#copy-hub").onchange = e => copyLoadProjects(e.target.value);
$("#copy-project").onchange = e => copyLoadTypes(e.target.value);
$("#copy-type").onchange = () => resetPreview();
$("#copy-close").onclick = () => $("#copy-dialog").close();

const ACTION_LABEL = {
  Create: ['<span class="pill open">Will create</span>', 0],
  Created: ['<span class="pill done">Created</span>', 0],
  AlreadyInAcc: ['<span class="pill draft">Already in ACC</span>', 1],
  Failed: ['<span class="pill bad">Problem</span>', 2],
};

function renderCopyResults(outcome, dryRun) {
  const items = outcome.items;
  const count = a => items.filter(i => i.action === a).length;
  const create = count("Create") + count("Created"), already = count("AlreadyInAcc"), failed = count("Failed");
  $("#copy-result-summary").innerHTML =
    `<span class="pill ${dryRun ? "open" : "done"}">${create} ${dryRun ? "to create" : "created"}</span>` +
    (already ? `<span class="pill draft">${already} already in ACC</span>` : "") +
    (failed ? `<span class="pill bad">${failed} with problems</span>` : "") +
    `<span class="muted small" style="align-self:center">Type: ${esc(outcome.issueTypeName)}</span>`;
  $("#copy-rows").innerHTML = items.map(i => `<tr>
      <td>${esc(i.name)}</td>
      <td>${ACTION_LABEL[i.action][0]}${i.accNumber ? ` <span class="muted">#${esc(i.accNumber)}</span>` : ""}</td>
      <td>${esc(prettyStatus(i.status))}</td>
      <td>${i.assigned ? "Yes" : '<span class="muted">—</span>'}</td>
      <td class="muted small">${esc(i.message)}</td></tr>`).join("");
  $("#copy-results").classList.remove("hidden");
  return create;
}

async function copyRun(dryRun) {
  const btn = dryRun ? $("#copy-preview") : $("#copy-run");
  busy(btn, true);
  const projectSel = $("#copy-project");
  setStatus(dryRun ? "Checking what's already in ACC…" : "Creating issues in ACC…", true);
  try {
    const outcome = await runJob("/api/copy-to-acc", {
      procoreProjectId: state.loadedProject.procore.id,
      accProjectId: projectSel.value,
      ids: copy.rows.map(r => r.id),
      dryRun,
      issueTypeId: $("#copy-type").value,
    }, { onLog: line => setStatus(line, true) });
    const create = renderCopyResults(outcome, dryRun);
    if (dryRun) {
      copy.preview = outcome;
      $("#copy-run").textContent = create ? `Create ${create} issue${create === 1 ? "" : "s"} in ACC` : "Nothing new to create";
      $("#copy-run").disabled = create === 0;
      setStatus(`Preview ready: ${create} to create`);
    } else {
      $("#copy-run").textContent = "Done";
      $("#copy-run").disabled = true;
      const failed = outcome.items.filter(i => i.action === "Failed").length;
      setStatus(`Created ${create} issue${create === 1 ? "" : "s"} in ${projectSel.selectedOptions[0].textContent}`);
      toast(failed ? `Created ${create}. ${failed} had problems; run it again to retry them.` : `Created ${create} issue${create === 1 ? "" : "s"} in ACC.`, failed > 0);
    }
  } catch (e) {
    setStatus("Copy to ACC stopped");
    toast(e.message, true);
  } finally {
    btn.classList.remove("busy");
    if (dryRun) btn.disabled = false;
  }
}
$("#copy-preview").onclick = () => copyRun(true);
$("#copy-run").onclick = () => copyRun(false);

// ---------------------------------------------------------------- settings

const getPath = (obj, path) => path.split(".").reduce((o, k) => o?.[k], obj);
function setPath(obj, path, value) {
  const keys = path.split(".");
  const last = keys.pop();
  const target = keys.reduce((o, k) => (o[k] ??= {}), obj);
  target[last] = value;
}

let loadedSettings = null;

async function openSettings(pane = "pane-procore") {
  const { settings, path } = await api("/api/settings");
  loadedSettings = settings;
  const form = $("#settings-form");
  for (const el of $$("[name]", form)) {
    const v = getPath(settings, el.name);
    if (el.name === "sync.statusMap") el.value = Object.entries(v || {}).map(([k, val]) => `${k} = ${val}`).join("\n");
    else if (el.type === "checkbox") el.checked = !!v;
    else el.value = v ?? "";
  }
  $("#settings-path").textContent = path ? `Saved in ${path}` : "";
  showPane(pane);
  $("#settings-dialog").showModal();
}

function showPane(id) {
  for (const b of $$(".settings-nav button")) b.classList.toggle("active", b.dataset.pane === id);
  for (const p of $$(".pane")) p.classList.toggle("hidden", p.id !== id);
}
for (const b of $$(".settings-nav button")) b.onclick = () => showPane(b.dataset.pane);
$("#open-settings").onclick = () => openSettings();

$("#settings-form").onsubmit = async e => {
  if (e.submitter?.value !== "save") return; // Cancel / ✕ just close
  e.preventDefault();
  const s = structuredClone(loadedSettings);
  for (const el of $$("[name]", e.target)) {
    if (el.name === "sync.statusMap") {
      const map = {};
      for (const line of el.value.split("\n")) {
        const [k, v] = line.split("=").map(x => x && x.trim());
        if (k && v) map[k] = v;
      }
      setPath(s, el.name, map);
    } else if (el.type === "checkbox") setPath(s, el.name, el.checked);
    else if (el.type === "number") setPath(s, el.name, el.value === "" ? 0 : Number(el.value));
    else setPath(s, el.name, el.value.trim());
  }
  const btn = $("#save-settings");
  busy(btn, true);
  try {
    state.status = await api("/api/settings", { method: "PUT", body: s });
    // Coordinates or connections may have changed: start fresh.
    state.issues = { procore: null, acc: null };
    state.parents = { procore: null, acc: null };
    state.pickerError = { procore: null, acc: null };
    $("#settings-dialog").close();
    await refreshStatus();
    toast("Settings saved.");
    render();
  } catch (err) {
    toast(err.message, true);
  } finally {
    busy(btn, false);
  }
};

// ---------------------------------------------------------------- start

(async () => {
  try {
    await refreshStatus();
    await render();
  } catch (e) {
    showNotice({ icon: "warn", error: true, title: "IssueBridge isn't responding", text: e.message });
  }
})();
