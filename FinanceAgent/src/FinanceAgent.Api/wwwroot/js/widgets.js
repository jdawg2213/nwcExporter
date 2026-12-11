// Dashboard widgets. Each one fetches from the same endpoints the agent uses and draws into a card body.
// ctx.period is the dashboard's date range; ctx.get() de-duplicates identical requests in one refresh.
"use strict";

const Widgets = (() => {
  const enc = encodeURIComponent;

  function table(columns, rows) {
    return el("div", { class: "table-wrap" },
      el("table", {},
        el("thead", {}, el("tr", {}, columns.map((c) => el("th", { class: c.num ? "num" : null, text: c.label })))),
        el("tbody", {}, rows.map((r) => el("tr", {}, columns.map((c) => {
          const v = c.value(r);
          return el("td", { class: c.num ? "num" : null }, v instanceof Node ? v : (v ?? "–"));
        }))))));
  }

  // A chart with a "Table view" toggle that shows the same numbers.
  function withTable(body, draw, columns, rows) {
    const chartBox = el("div");
    const tableBox = el("div", { hidden: true }, table(columns, rows));
    const btn = el("button", { class: "btn btn-ghost table-toggle", type: "button", "aria-pressed": "false" }, "Table view");
    btn.addEventListener("click", () => {
      const showTable = tableBox.hidden;
      tableBox.hidden = !showTable;
      chartBox.hidden = showTable;
      btn.textContent = showTable ? "Chart view" : "Table view";
      btn.setAttribute("aria-pressed", String(showTable));
    });
    body.append(chartBox, tableBox, el("div", {}, btn));
    draw(chartBox);
  }

  function badge(level, text) {
    return el("span", { class: "badge" }, el("span", { class: `dot ${level}`, "aria-hidden": "true" }), text);
  }
  const severityBadge = (s) => badge(s === "high" ? "critical" : s === "medium" ? "warning" : "neutral", s === "high" ? "High" : s === "medium" ? "Medium" : "Low");
  const flagBadges = (flags) => el("span", {}, (flags || []).map((f) => badge(/over budget/i.test(f) ? "critical" : "warning", f)));
  const statusBadge = (s) => badge(s === "Completed" ? "good" : s === "OnHold" ? "warning" : s === "Upcoming" ? "neutral" : "good",
    s === "OnHold" ? "On hold" : s === "Active" ? "In progress" : s);

  const R = {};

  R["kpis"] = async (body, ctx) => {
    const data = await ctx.get("/api/metrics");
    body.append(el("div", { class: "kpis" }, data.metrics.map((k) => {
      let delta = null;
      if (k.change !== undefined && k.change !== null) {
        const up = k.change >= 0;
        const good = up === k.goodWhenUp;
        const text = (up ? "+" : "") + k.change + (k.changeUnit === "pts" ? " pts" : "%");
        delta = el("div", { class: "kpi-delta" }, el("span", { class: (up ? "up-" : "down-") + (good ? "good" : "bad") }, (up ? "▲ " : "▼ ") + text), " ", k.changeLabel);
      }
      return el("div", { class: "kpi" },
        el("div", { class: "kpi-label", text: k.label }),
        el("div", { class: "kpi-value", title: k.format === "currency" ? Fmt.money(k.value) : null, text: Fmt.value(k.value, k.format) }),
        delta,
        k.trend ? Charts.sparkline(k.trend) : null);
    })));
  };

  async function monthly(ctx) { return ctx.get(`/api/financials/monthly?period=${enc(ctx.period)}`); }
  const monthCols = (extra) => [{ label: "Month", value: (r) => Fmt.monthLong(r.month) }, ...extra];

  R["revenue-trend"] = async (body, ctx) => {
    const d = await monthly(ctx);
    withTable(body, (box) => Charts.line(box, {
      labels: d.months.map((m) => m.month),
      series: [
        { name: "Revenue", values: d.months.map((m) => m.revenue), color: "series-1" },
        { name: "Gross profit", values: d.months.map((m) => m.grossProfit), color: "series-2" },
      ],
    }), monthCols([
      { label: "Revenue", num: true, value: (r) => Fmt.money(r.revenue) },
      { label: "Job cost", num: true, value: (r) => Fmt.money(r.costOfRevenue) },
      { label: "Gross profit", num: true, value: (r) => Fmt.money(r.grossProfit) },
      { label: "Margin", num: true, value: (r) => Fmt.pct(r.grossMarginPct) },
    ]), d.months);
  };

  R["net-income-trend"] = async (body, ctx) => {
    const d = await monthly(ctx);
    withTable(body, (box) => Charts.columns(box, {
      labels: d.months.map((m) => m.month), values: d.months.map((m) => m.netIncome),
      labelFor: (i) => Fmt.month(d.months[i].month), titleFor: (i) => Fmt.monthLong(d.months[i].month), valueLabels: false,
    }), monthCols([
      { label: "Gross profit", num: true, value: (r) => Fmt.money(r.grossProfit) },
      { label: "Overhead", num: true, value: (r) => Fmt.money(r.overhead) },
      { label: "Net income", num: true, value: (r) => Fmt.money(r.netIncome) },
    ]), d.months);
  };

  R["cash-trend"] = async (body, ctx) => {
    const d = await monthly(ctx);
    withTable(body, (box) => Charts.line(box, {
      labels: d.months.map((m) => m.month),
      series: [{ name: "Month-end cash", values: d.months.map((m) => m.endingCash), color: "series-1" }],
      height: 220,
    }), monthCols([
      { label: "Collected", num: true, value: (r) => Fmt.money(r.cashCollected) },
      { label: "Month-end cash", num: true, value: (r) => Fmt.money(r.endingCash) },
    ]), d.months);
  };

  R["results-by-year"] = async (body, ctx) => {
    const d = await ctx.get("/api/financials/by-year");
    body.append(table([
      { label: "Year", value: (y) => y.isPartial ? `${y.year} (${y.monthsIncluded} mo)` : String(y.year) },
      { label: "Revenue", num: true, value: (y) => Fmt.money(y.results.revenue) },
      { label: "Growth", num: true, value: (y) => y.revenueGrowthPct === undefined ? "–" : Fmt.pct(y.revenueGrowthPct) },
      { label: "Gross margin", num: true, value: (y) => Fmt.pct(y.results.grossMarginPct) },
      { label: "Overhead", num: true, value: (y) => Fmt.money(y.results.overhead) },
      { label: "Net income", num: true, value: (y) => Fmt.money(y.results.netIncome) },
    ], d.years));
    body.append(el("p", { class: "note", text: "Partial years aren't compared for growth." }));
  };

  R["expenses"] = async (body, ctx) => {
    const d = await ctx.get(`/api/financials/expenses?period=${enc(ctx.period)}&compareTo=prior-year`);
    body.append(el("div", { class: "card-sub", text: `${d.period.label}: ${Fmt.money(d.total)} total` }));
    withTable(body, (box) => Charts.hbars(box, { labels: d.lines.map((l) => l.category), values: d.lines.map((l) => l.amount) }), [
      { label: "Category", value: (l) => l.category },
      { label: "Amount", num: true, value: (l) => Fmt.money(l.amount) },
      { label: "Year before", num: true, value: (l) => Fmt.money(l.comparisonAmount) },
      { label: "Change", num: true, value: (l) => Fmt.pct(l.changePct) },
    ], d.lines);
  };

  R["top-customers"] = async (body, ctx) => {
    const d = await ctx.get(`/api/customers?period=${enc(ctx.period)}&top=10`);
    withTable(body, (box) => Charts.hbars(box, { labels: d.customers.map((c) => c.name), values: d.customers.map((c) => c.revenue) }), [
      { label: "Customer", value: (c) => c.name },
      { label: "Revenue", num: true, value: (c) => Fmt.money(c.revenue) },
      { label: "Open AR", num: true, value: (c) => Fmt.money(c.openReceivables) },
      { label: "Days late (6 mo)", num: true, value: (c) => c.avgDaysLateRecent ?? "–" },
    ], d.customers);
  };

  R["ar-aging"] = async (body, ctx) => {
    const d = await ctx.get("/api/receivables/aging");
    const t = d.totals;
    const labels = ["Not due", "1–30", "31–60", "61–90", "90+"];
    const values = [t.current, t.days1To30, t.days31To60, t.days61To90, t.over90];
    body.append(el("div", { class: "card-sub", text: `${Fmt.money(t.total)} open · ${d.scope}` }));
    withTable(body, (box) => Charts.columns(box, { labels, values, titleFor: (i) => i === 0 ? "Not yet due" : `${labels[i]} days past due` }), [
      { label: "Customer", value: (c) => c.customer },
      { label: "Not due", num: true, value: (c) => Fmt.money(c.buckets.current) },
      { label: "1–30", num: true, value: (c) => Fmt.money(c.buckets.days1To30) },
      { label: "31–90", num: true, value: (c) => Fmt.money(c.buckets.days31To60 + c.buckets.days61To90) },
      { label: "90+", num: true, value: (c) => Fmt.money(c.buckets.over90) },
      { label: "Total", num: true, value: (c) => Fmt.money(c.buckets.total) },
    ], d.customers.slice(0, 10));
  };

  R["overdue-invoices"] = async (body, ctx) => {
    const d = await ctx.get("/api/receivables/overdue?top=15");
    body.append(el("div", { class: "card-sub", text: `${d.count} overdue, ${Fmt.money(d.totalAmount)} · ${d.scope}` }));
    if (!d.invoices.length) { body.append(el("p", { class: "muted", text: "Nothing overdue." })); return; }
    body.append(table([
      { label: "Invoice", value: (i) => i.number },
      { label: "Customer", value: (i) => i.customer },
      { label: "Project", value: (i) => `${i.projectCode} ${i.projectName}` },
      { label: "Due", value: (i) => Fmt.date(i.dueDate) },
      { label: "Days late", num: true, value: (i) => i.daysPastDue > 90 ? badge("critical", String(i.daysPastDue)) : String(i.daysPastDue) },
      { label: "Amount", num: true, value: (i) => Fmt.money(i.amount) },
      { label: "Note", value: (i) => i.note ?? "" },
    ], d.invoices));
  };

  R["ap-upcoming"] = async (body, ctx) => {
    const d = await ctx.get("/api/payables/upcoming?days=30");
    body.append(el("div", { class: "card-sub", text: `${Fmt.money(d.dueInWindowTotal)} due in 30 days · ${Fmt.money(d.overdueTotal)} past due` }));
    body.append(table([
      { label: "Bill", value: (b) => b.number },
      { label: "Vendor", value: (b) => b.vendor },
      { label: "Category", value: (b) => b.category },
      { label: "Project", value: (b) => b.projectCode },
      { label: "Due", value: (b) => Fmt.date(b.dueDate) },
      { label: "When", value: (b) => b.daysUntilDue < 0 ? badge("critical", `${-b.daysUntilDue} days late`) : `in ${b.daysUntilDue} days` },
      { label: "Amount", num: true, value: (b) => Fmt.money(b.amount) },
    ], d.bills.slice(0, 20)));
    if (d.bills.length > 20) body.append(el("p", { class: "note", text: `Showing 20 of ${d.bills.length}.` }));
  };

  R["projects"] = async (body, ctx) => {
    const d = await ctx.get("/api/projects?status=active");
    body.append(el("div", { class: "card-sub", text: `${d.count} active · ${Fmt.money(d.totalBacklog)} backlog · ${d.scope}` }));
    const cols = [
      { label: "Code", value: (p) => p.code },
      { label: "Project", value: (p) => p.name },
      { label: "Customer", value: (p) => p.customer },
      { label: "PM", value: (p) => p.projectManager },
      { label: "Status", value: (p) => statusBadge(p.status) },
      { label: "Contract", num: true, value: (p) => Fmt.compact(p.contractValue) },
      { label: "Complete", num: true, value: (p) => Fmt.pct(p.percentComplete, 0) },
      { label: "Backlog", num: true, value: (p) => Fmt.compact(p.backlog) },
    ];
    if (d.costsVisible) cols.push(
      { label: "Margin (proj. / plan)", num: true, value: (p) => p.projectedMarginPct === undefined ? `– / ${Fmt.pct(p.plannedMarginPct)}` : `${Fmt.pct(p.projectedMarginPct)} / ${Fmt.pct(p.plannedMarginPct)}` },
      { label: "Flags", value: (p) => flagBadges(p.flags) });
    else body.append(el("p", { class: "note", text: "Job costs and margins aren't shown for your role." }));
    body.append(table(cols, d.projects));
  };

  R["job-costs"] = async (body, ctx) => {
    const d = await ctx.get(`/api/projects/job-costs?period=${enc(ctx.period)}`);
    body.append(el("div", { class: "card-sub", text: `${d.period.label}: ${Fmt.money(d.total)} · ${d.scope}` }));
    const prior = Object.fromEntries((d.priorYear || []).map((c) => [c.category, c.sharePct]));
    withTable(body, (box) => Charts.hbars(box, { labels: d.categories.map((c) => c.category), values: d.categories.map((c) => c.amount), labelWidth: 110 }), [
      { label: "Category", value: (c) => c.category },
      { label: "Amount", num: true, value: (c) => Fmt.money(c.amount) },
      { label: "Share", num: true, value: (c) => Fmt.pct(c.sharePct) },
      { label: "Share a year earlier", num: true, value: (c) => Fmt.pct(prior[c.category]) },
    ], d.categories);
  };

  R["pipeline"] = async (body, ctx) => {
    const d = await ctx.get("/api/pipeline");
    body.append(el("div", { class: "card-sub", text: `${d.openCount} open · ${Fmt.money(d.openValue)} · ${Fmt.money(d.weightedValue)} weighted` }));
    withTable(body, (box) => Charts.columns(box, { labels: d.stages.map((s) => s.stage), values: d.stages.map((s) => s.value) }), [
      { label: "Stage", value: (s) => s.stage },
      { label: "Deals", num: true, value: (s) => String(s.count) },
      { label: "Value", num: true, value: (s) => Fmt.money(s.value) },
      { label: "Weighted", num: true, value: (s) => Fmt.money(s.weightedValue) },
    ], d.stages);
  };

  R["open-deals"] = async (body, ctx) => {
    const d = await ctx.get("/api/pipeline");
    body.append(table([
      { label: "Opportunity", value: (o) => o.name },
      { label: "Customer", value: (o) => o.customer },
      { label: "Owner", value: (o) => o.owner },
      { label: "Stage", value: (o) => `${o.stage} (${o.probability}%)` },
      { label: "Expected close", value: (o) => o.pastExpectedClose ? badge("warning", Fmt.date(o.expectedCloseDate) + " · past due") : Fmt.date(o.expectedCloseDate) },
      { label: "Value", num: true, value: (o) => Fmt.money(o.estimatedValue) },
      { label: "Weighted", num: true, value: (o) => Fmt.money(o.weightedValue) },
    ], d.opportunities.slice(0, 12)));
  };

  R["insights"] = async (body, ctx) => {
    const d = await ctx.get("/api/insights");
    if (!d.insights.length) { body.append(el("p", { class: "muted", text: "Nothing needs attention right now." })); return; }
    body.append(el("div", { class: "insights" }, d.insights.slice(0, 10).map((i) => el("div", { class: "insight" },
      severityBadge(i.severity),
      el("div", { class: "insight-title", text: i.title }),
      el("div", { class: "insight-detail", text: i.detail }),
      i.suggestion ? el("div", { class: "insight-suggestion", text: i.suggestion }) : null))));
    if (d.insights.length > 10) body.append(el("p", { class: "note", text: `Showing 10 of ${d.insights.length}. Ask the agent for the rest.` }));
  };

  return { render: R, table, badge };
})();
