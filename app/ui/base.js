"use strict";
/* Talking to the program, shared state and small helpers. */
const $ = (sel, root = document) => root.querySelector(sel);
const PRIORITY = ["None", "Low", "Medium", "High", "Urgent"];
const COLORS = ["#2b6cb0", "#2f855a", "#c53030", "#b7791f", "#6b46c1", "#b83280", "#2c7a7b", "#c05621", "#4a5568", "#0e7490"];

/** el("button", { class: "main", onclick }, "Text", child) */
function el(tag, props = {}, ...children) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (v == null || v === false) continue;
    if (k.startsWith("on")) e.addEventListener(k.slice(2), v);
    else if (k === "color") e.style.setProperty("--c", v);
    else if (k === "value" || k === "checked") e[k] = v;
    else e.setAttribute(k, v === true ? "" : v);
  }
  e.append(...children.flat().filter((c) => c != null && c !== false));
  return e;
}

const waiting = new Map();
let lastId = 0;
function call(method, args = {}) {
  return new Promise((resolve, reject) => {
    waiting.set(++lastId, { resolve, reject });
    chrome.webview.postMessage({ id: lastId, method, args });
  });
}
chrome.webview.addEventListener("message", ({ data }) => {
  if (data.event === "changed") return refresh();
  if (data.event === "git") { state.git = data.git; return renderSide(); }
  if (data.event === "warning") return toast(data.text);
  const w = waiting.get(data.id);
  waiting.delete(data.id);
  if (data.error) w.reject(Object.assign(new Error(data.error), { conflict: data.conflict }));
  else w.resolve(data.result);
});

function toast(text, action, onAction) {
  const t = el("div", { class: "toast" }, el("span", {}, text), action && el("button", { onclick: () => { t.remove(); onAction(); } }, action));
  $("#toasts").append(t);
  setTimeout(() => t.remove(), action ? 8000 : 5000);
}
addEventListener("unhandledrejection", (e) => toast(e.reason?.message ?? "Something went wrong."));

/* state: which profile, how it is shown, what is filtered */
const load = (k, d) => { try { return JSON.parse(localStorage[k]) ?? d; } catch { return d; } };
const state = { profiles: [], board: null, view: load("view", "board"), sort: load("sort", { by: "updated", down: true }), open: null, compose: null, git: null, all: new Set(), filter: null };
const noFilter = () => ({ text: "", type: "", priority: "", label: "", status: "open" });
state.filter = noFilter();
const keep = (k) => { localStorage[k] = JSON.stringify(state[k]); };

const itemById = (id) => state.board?.items.find((i) => i.id === id);
const typeOf = (item) => state.board.types.find((t) => t.id === item.typeId);
const labelsOf = (item) => state.board.labels.filter((l) => item.labels.includes(l.id));
const bars = (p) => p > 0 && el("span", { class: `bars p${p}`, role: "img", "aria-label": `Priority: ${PRIORITY[p]}`, title: `${PRIORITY[p]} priority` }, el("i"), el("i"), el("i"), el("i"));
const typeMark = (t) => t && el("span", { class: "type", color: t.color }, t.name);
const labelMark = (l) => el("span", { class: "label", color: l.color }, l.name);
const options = (list, chosen, first) => [first && el("option", { value: first[0] }, first[1]), ...list.map(([v, text]) => el("option", { value: v, selected: String(v) === String(chosen) }, text))];

function when(iso) {
  const d = new Date(iso), minutes = (Date.now() - d) / 60000;
  if (minutes < 1) return "just now";
  if (minutes < 60) return `${Math.floor(minutes)} min ago`;
  const time = d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  if (d.toDateString() === new Date().toDateString()) return `today ${time}`;
  return d.toLocaleDateString([], { day: "numeric", month: "short", year: d.getFullYear() === new Date().getFullYear() ? undefined : "numeric" });
}

const darkMode = matchMedia("(prefers-color-scheme: dark)");
const sendTheme = () => call("theme", { dark: darkMode.matches });
darkMode.addEventListener("change", sendTheme);
