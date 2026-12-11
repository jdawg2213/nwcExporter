// Small SVG chart kit: line, column, horizontal bar and sparkline.
// Marks: 2px lines, bars at most 24px thick with 4px rounded data ends, hairline grid, one y-axis.
// Every chart has a hover/keyboard tooltip; widgets also offer a table view of the same numbers.
"use strict";

const Charts = (() => {
  const NS = "http://www.w3.org/2000/svg";
  const tip = () => document.getElementById("tooltip");

  function s(tag, attrs) {
    const n = document.createElementNS(NS, tag);
    for (const [k, v] of Object.entries(attrs || {})) if (v !== null && v !== undefined) n.setAttribute(k, v);
    return n;
  }
  const color = (name) => `var(--${name || "series-1"})`;

  // ---------- tooltip ----------
  function showTip(clientX, clientY, title, rows) {
    const t = tip();
    t.replaceChildren(el("div", { class: "tt-title", text: title }));
    for (const r of rows) {
      const key = el("span", { class: "tt-key" });
      key.style.background = color(r.color);
      t.append(el("div", { class: "tt-row" }, r.color ? key : null, el("span", { class: "tt-value", text: r.value }), r.name ? el("span", { class: "tt-name", text: r.name }) : null));
    }
    t.hidden = false;
    const pad = 14, w = t.offsetWidth, h = t.offsetHeight;
    let x = clientX + pad, y = clientY - h - pad;
    if (x + w > window.innerWidth - 8) x = clientX - w - pad;
    if (y < 8) y = clientY + pad;
    t.style.left = `${x}px`;
    t.style.top = `${y}px`;
  }
  function hideTip() { tip().hidden = true; }

  // ---------- scales ----------
  function niceStep(range, count) {
    const raw = range / Math.max(1, count);
    const mag = Math.pow(10, Math.floor(Math.log10(raw)));
    const n = raw / mag;
    return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5 ? 2.5 : n <= 5 ? 5 : 10) * mag;
  }
  function yScale(values, height, top, ticks = 4) {
    let min = Math.min(0, ...values), max = Math.max(0, ...values);
    if (min === max) max = min + 1;
    const step = niceStep(max - min, ticks);
    min = Math.floor(min / step) * step;
    max = Math.ceil(max / step) * step;
    const scale = (v) => top + (max - v) / (max - min) * height;
    const tickValues = [];
    for (let v = min; v <= max + step / 2; v += step) tickValues.push(Math.round(v * 1e6) / 1e6);
    return { scale, ticks: tickValues, min, max };
  }
  const axisLabel = (v, format) => format === "percent" ? `${v}%` : Fmt.compact(v);

  // Re-render when the card changes width.
  function responsive(container, draw) {
    let last = 0;
    const render = () => {
      const w = Math.floor(container.clientWidth);
      if (w > 0 && w !== last) { last = w; container.replaceChildren(); draw(w); }
    };
    new ResizeObserver(render).observe(container);
    render();
  }

  function legend(items, shape) {
    return el("div", { class: "legend" }, items.map((i) => {
      const key = el("span", { class: "legend-key" + (shape === "rect" ? " rect" : "") });
      key.style.background = color(i.color);
      return el("span", { class: "legend-item" }, key, i.name);
    }));
  }

  // ---------- line chart ----------
  function line(container, { labels, series, format, height = 240, titleFor }) {
    const wrap = el("div", { class: "chart" });
    if (series.length > 1) container.append(legend(series));
    container.append(wrap);
    responsive(wrap, (width) => {
      const m = { l: 52, r: 14, t: 10, b: 24 };
      const ih = height - m.t - m.b, iw = width - m.l - m.r;
      const all = series.flatMap((x) => x.values);
      const y = yScale(all, ih, m.t);
      const x = (i) => m.l + (labels.length === 1 ? iw / 2 : i * iw / (labels.length - 1));
      const svg = s("svg", { viewBox: `0 0 ${width} ${height}`, height, role: "img", "aria-label": series.map((x) => x.name).join(", ") + " by month" });

      for (const t of y.ticks) {
        svg.append(s("line", { class: t === 0 ? "baseline" : "gridline", x1: m.l, x2: width - m.r, y1: y.scale(t), y2: y.scale(t) }));
        const lbl = s("text", { x: m.l - 8, y: y.scale(t) + 4, "text-anchor": "end" });
        lbl.textContent = axisLabel(t, format);
        svg.append(lbl);
      }
      const every = Math.max(1, Math.ceil(labels.length / Math.max(2, Math.floor(iw / 64))));
      labels.forEach((l, i) => {
        if (i % every !== 0 && i !== labels.length - 1) return;
        if (i !== labels.length - 1 && labels.length - 1 - i < every) return; // keep the last label clear
        const t = s("text", { x: x(i), y: height - 6, "text-anchor": "middle" });
        t.textContent = Fmt.month(l);
        svg.append(t);
      });

      for (const ser of series) {
        const d = ser.values.map((v, i) => `${i ? "L" : "M"}${x(i).toFixed(1)},${y.scale(v).toFixed(1)}`).join("");
        svg.append(s("path", { d, fill: "none", stroke: color(ser.color), "stroke-width": 2, "stroke-linejoin": "round", "stroke-linecap": "round" }));
        const li = ser.values.length - 1;
        svg.append(s("circle", { cx: x(li), cy: y.scale(ser.values[li]), r: 4, fill: color(ser.color), stroke: "var(--surface)", "stroke-width": 2 }));
      }

      // Crosshair + tooltip; arrow keys work too.
      const cross = s("line", { class: "crosshair", y1: m.t, y2: m.t + ih, visibility: "hidden" });
      const dots = series.map((ser) => s("circle", { r: 4, fill: color(ser.color), stroke: "var(--surface)", "stroke-width": 2, visibility: "hidden" }));
      svg.append(cross, ...dots);
      const hit = s("rect", { x: m.l, y: m.t, width: iw, height: ih, fill: "transparent", tabindex: 0 });
      let idx = labels.length - 1;
      const show = (i, cx, cy) => {
        idx = Math.max(0, Math.min(labels.length - 1, i));
        cross.setAttribute("x1", x(idx)); cross.setAttribute("x2", x(idx)); cross.setAttribute("visibility", "visible");
        dots.forEach((d, k) => { d.setAttribute("cx", x(idx)); d.setAttribute("cy", y.scale(series[k].values[idx])); d.setAttribute("visibility", "visible"); });
        const r = svg.getBoundingClientRect();
        showTip(cx ?? r.left + x(idx) * r.width / width, cy ?? r.top + m.t, titleFor ? titleFor(idx) : Fmt.monthLong(labels[idx]),
          series.map((ser) => ({
            name: ser.name,
            value: format === "percent" ? Fmt.pct(ser.values[idx]) : Fmt.money(ser.values[idx]),
            color: ser.color,
          })));
      };
      const clear = () => { cross.setAttribute("visibility", "hidden"); dots.forEach((d) => d.setAttribute("visibility", "hidden")); hideTip(); };
      hit.addEventListener("pointermove", (e) => {
        const r = svg.getBoundingClientRect();
        const px = (e.clientX - r.left) * width / r.width;
        show(Math.round((px - m.l) / (iw / Math.max(1, labels.length - 1))), e.clientX, e.clientY);
      });
      hit.addEventListener("pointerleave", clear);
      hit.addEventListener("focus", () => show(idx));
      hit.addEventListener("blur", clear);
      hit.addEventListener("keydown", (e) => {
        if (e.key === "ArrowLeft") { show(idx - 1); e.preventDefault(); }
        if (e.key === "ArrowRight") { show(idx + 1); e.preventDefault(); }
      });
      svg.append(hit);
      wrap.append(svg);
    });
  }

  // ---------- rounded bar paths (data end rounded, baseline end square) ----------
  function vBar(x, y0, y1, w) {
    const top = Math.min(y0, y1), h = Math.abs(y1 - y0), r = Math.min(4, w / 2, h);
    if (h === 0) return "";
    return y1 <= y0
      ? `M${x},${top + h}V${top + r}Q${x},${top} ${x + r},${top}H${x + w - r}Q${x + w},${top} ${x + w},${top + r}V${top + h}Z`
      : `M${x},${top}V${top + h - r}Q${x},${top + h} ${x + r},${top + h}H${x + w - r}Q${x + w},${top + h} ${x + w},${top + h - r}V${top}Z`;
  }
  function hBar(x, y, w, h) {
    const r = Math.min(4, h / 2, w);
    if (w <= 0) return "";
    return `M${x},${y}H${x + w - r}Q${x + w},${y} ${x + w},${y + r}V${y + h - r}Q${x + w},${y + h} ${x + w - r},${y + h}H${x}Z`;
  }

  // ---------- column chart ----------
  function columns(container, { labels, values, format, colorName, height = 220, labelFor, titleFor, valueLabels }) {
    const wrap = el("div", { class: "chart" });
    container.append(wrap);
    responsive(wrap, (width) => {
      const m = { l: 52, r: 8, t: 18, b: 24 };
      const ih = height - m.t - m.b, iw = width - m.l - m.r;
      const y = yScale(values, ih, m.t);
      const band = iw / values.length, bw = Math.min(24, band * 0.6);
      const svg = s("svg", { viewBox: `0 0 ${width} ${height}`, height, role: "img" });
      for (const t of y.ticks) {
        svg.append(s("line", { class: t === 0 ? "baseline" : "gridline", x1: m.l, x2: width - m.r, y1: y.scale(t), y2: y.scale(t) }));
        const lbl = s("text", { x: m.l - 8, y: y.scale(t) + 4, "text-anchor": "end" });
        lbl.textContent = axisLabel(t, format);
        svg.append(lbl);
      }
      const showLabels = valueLabels ?? values.length <= 8;
      const every = Math.max(1, Math.ceil(values.length / Math.max(2, Math.floor(iw / 56))));
      values.forEach((v, i) => {
        const cx = m.l + band * i + band / 2;
        const p = s("path", { class: "bar", d: vBar(cx - bw / 2, y.scale(0), y.scale(v), bw), fill: color(colorName), tabindex: 0, "aria-label": `${titleFor ? titleFor(i) : labels[i]}: ${Fmt.money(v)}` });
        const show = (e) => {
          const r = p.getBoundingClientRect();
          showTip(e?.clientX ?? r.left + r.width / 2, e?.clientY ?? r.top, titleFor ? titleFor(i) : labels[i], [{ value: format === "percent" ? Fmt.pct(v) : Fmt.money(v) }]);
        };
        p.addEventListener("pointermove", show);
        p.addEventListener("focus", () => show());
        p.addEventListener("pointerleave", hideTip);
        p.addEventListener("blur", hideTip);
        // Wider invisible hit target than the bar itself.
        const hit = s("rect", { x: m.l + band * i, y: m.t, width: band, height: ih, fill: "transparent" });
        hit.addEventListener("pointermove", show);
        hit.addEventListener("pointerleave", hideTip);
        svg.append(hit, p);
        if (showLabels) {
          const t = s("text", { class: "value-label", x: cx, y: v >= 0 ? y.scale(v) - 5 : y.scale(v) + 13, "text-anchor": "middle" });
          t.textContent = axisLabel(Math.round(v * 10) / 10, format);
          svg.append(t);
        }
        if (i % every === 0 || i === values.length - 1) {
          if (i !== values.length - 1 && values.length - 1 - i < every) return;
          const t = s("text", { x: cx, y: height - 6, "text-anchor": "middle" });
          t.textContent = labelFor ? labelFor(i) : labels[i];
          svg.append(t);
        }
      });
      wrap.append(svg);
    });
  }

  // ---------- horizontal bars ----------
  function hbars(container, { labels, values, format, colorName, labelWidth = 170 }) {
    const wrap = el("div", { class: "chart" });
    container.append(wrap);
    responsive(wrap, (width) => {
      const row = 30, bh = 16, valueRoom = 64;
      const height = labels.length * row + 4;
      const max = Math.max(...values.map(Math.abs), 1);
      const lw = Math.min(labelWidth, width * 0.42);
      const iw = width - lw - valueRoom;
      const svg = s("svg", { viewBox: `0 0 ${width} ${height}`, height, role: "img" });
      svg.append(s("line", { class: "baseline", x1: lw, x2: lw, y1: 0, y2: height }));
      labels.forEach((l, i) => {
        const y = i * row + (row - bh) / 2;
        const name = s("text", { x: lw - 8, y: y + bh / 2 + 4, "text-anchor": "end" });
        name.textContent = l.length > 28 ? l.slice(0, 27) + "…" : l;
        const title = s("title"); title.textContent = l; name.append(title);
        const w = Math.max(0, values[i]) / max * iw;
        const p = s("path", { class: "bar", d: hBar(lw, y, w, bh), fill: color(colorName), tabindex: 0, "aria-label": `${l}: ${Fmt.money(values[i])}` });
        const show = (e) => { const r = p.getBoundingClientRect(); showTip(e?.clientX ?? r.right, e?.clientY ?? r.top, l, [{ value: format === "percent" ? Fmt.pct(values[i]) : Fmt.money(values[i]) }]); };
        const hit = s("rect", { x: 0, y: i * row, width, height: row, fill: "transparent" });
        for (const n of [p, hit]) { n.addEventListener("pointermove", show); n.addEventListener("pointerleave", hideTip); }
        p.addEventListener("focus", () => show()); p.addEventListener("blur", hideTip);
        const v = s("text", { class: "value-label", x: lw + w + 6, y: y + bh / 2 + 4 });
        v.textContent = format === "percent" ? Fmt.pct(values[i]) : Fmt.compact(values[i]);
        svg.append(name, hit, p, v);
      });
      wrap.append(svg);
    });
  }

  // ---------- sparkline ----------
  function sparkline(values, colorName = "series-1", w = 160, h = 30) {
    const svg = s("svg", { width: w, height: h, viewBox: `0 0 ${w} ${h}`, "aria-hidden": "true" });
    if (!values || values.length < 2) return svg;
    const min = Math.min(...values), max = Math.max(...values), span = max - min || 1;
    const pts = values.map((v, i) => [i * (w - 6) / (values.length - 1) + 3, h - 4 - (v - min) / span * (h - 8)]);
    svg.append(s("path", { d: pts.map((p, i) => `${i ? "L" : "M"}${p[0].toFixed(1)},${p[1].toFixed(1)}`).join(""), fill: "none", stroke: "var(--axis)", "stroke-width": 1.5, "stroke-linejoin": "round" }));
    const last = pts[pts.length - 1];
    svg.append(s("circle", { cx: last[0], cy: last[1], r: 3, fill: color(colorName) }));
    return svg;
  }

  return { line, columns, hbars, sparkline, legend, hideTip };
})();
