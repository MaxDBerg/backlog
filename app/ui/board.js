"use strict";
/* Profiles, top bar, board, list, dragging and shortcuts. */
const LIMIT = 100; // cards drawn per column before "Show all"

/* ---- loading ---- */

let refreshing = null, refreshAgain = false;
/** Loads everything again and draws it. Calls during a load are joined into one more. */
function refresh() {
  if (refreshing) { refreshAgain = true; return refreshing; }
  return refreshing = (async () => {
    do {
      refreshAgain = false;
      const id = state.board?.profile.id;
      const profiles = await call("profiles");
      const board = profiles.some((p) => p.id === id) ? await call("board", { id }) : null;
      if (state.board?.profile.id !== id) { refreshAgain = true; continue; } // switched meanwhile
      Object.assign(state, { profiles, board });
    } while (refreshAgain);
  })().finally(() => { refreshing = null; }).then(async () => {
    if (!state.board && state.profiles.length) return showProfile(state.profiles[0].id);
    render();
  });
}

async function showProfile(id) {
  finishBody();
  const profiles = await call("profiles");
  const p = profiles.find((x) => x.id === id) ?? profiles[0];
  const board = p ? await call("board", { id: p.id }) : null;
  Object.assign(state, { profiles, board, open: null, compose: null, filter: noFilter() });
  state.all.clear();
  if (p) localStorage.profile = p.id;
  call("title", { text: p?.name ?? "" });
  $("#main").replaceChildren();
  render();
}

/* ---- drawing ---- */

function render() {
  if (drag) { drag.redraw = true; return; }
  renderSide();
  renderMain();
  renderPanel();
}

function renderSide() {
  $("#side").replaceChildren(el("h2", {}, "Profiles"),
    ...state.profiles.map((p) => el("button", { class: "profile", color: p.color, "aria-current": String(p.id === state.board?.profile.id), title: `${p.name} (${p.key}), ${p.open} open`, onclick: () => showProfile(p.id) },
      el("span", { class: "swatch" }), el("span", { class: "name" }, p.name), el("span", { class: "count" }, String(p.open)))),
    el("button", { class: "quiet new", onclick: newProfileDialog }, "+ New profile"), el("span", { class: "space" }), gitButton());
}

function gitButton() {
  const g = state.git;
  if (!g) return "";
  const [text, title] = !g.on ? ["Git copy: off", "Keep a copy with full history in a Git repository"] : g.busy ? ["Git copy: saving…", ""]
    : g.error ? ["Git copy: problem", g.error] : [`Git copy: ${when(g.saved)}`, g.remote || "On this PC only"];
  return el("button", { class: "quiet new git" + (g.on && g.error && !g.busy ? " danger" : ""), title, onclick: gitDialog }, text);
}

function matches(item) {
  const f = state.filter;
  if (f.type && String(item.typeId ?? 0) !== f.type) return false;
  if (f.priority && item.priority < +f.priority) return false;
  if (f.label && !item.labels.includes(+f.label)) return false;
  const text = `${item.ref} ${item.title} ${item.body}`.toLowerCase();
  return f.text.toLowerCase().split(/\s+/).every((w) => text.includes(w));
}
const filtering = () => ["text", "type", "priority", "label"].some((k) => state.filter[k]);

function renderMain() {
  const main = $("#main"), b = state.board;
  if (!b) {
    main.replaceChildren(el("div", { class: "empty" }, el("h2", {}, "No profiles yet"), el("p", {}, "A profile is one game or application, with its own columns, types and labels."), el("button", { class: "main", onclick: newProfileDialog }, "New profile")));
    return;
  }
  // The search box stays the same element, so typing is never interrupted.
  if (!$("#content", main)) {
    main.replaceChildren(el("header", { class: "top" }), el("div", { class: "filters" }, el("input", { type: "search", id: "search", placeholder: "Search (Ctrl+F)", "aria-label": "Search", oninput: (e) => { state.filter.text = e.target.value; renderMain(); } }), el("span", { id: "selects", style: "display: contents" })), el("div", { id: "content", style: "display: contents" }));
  }
  const view = (v, name) => el("button", { "aria-pressed": String(state.view === v), onclick: () => { state.view = v; keep("view"); renderMain(); } }, name);
  $("header.top", main).replaceChildren(el("h1", {}, b.profile.name), el("button", { class: "quiet", onclick: settingsDialog }, "Settings"), el("span", { class: "space" }),
    el("div", { class: "switch" }, view("board", "Board"), view("list", "List")), el("button", { class: "main", title: "Ctrl+N", onclick: newItemDialog }, "New item"));

  $("#search").value = state.filter.text;
  const select = (key, name, list) => el("select", { "aria-label": name, "data-key": key, class: state.filter[key] ? "on" : "", onchange: (e) => { state.filter[key] = e.target.value; renderMain(); $(`#selects [data-key=${key}]`).focus(); } }, options(list, state.filter[key], ["", name]));
  const status = el("select", { "aria-label": "Status", "data-key": "status", onchange: (e) => { state.filter.status = e.target.value; renderMain(); } }, options([["open", "Open items"], ["done", "Done items"], ["all", "Open and done"], ["deleted", "Deleted items"]], state.filter.status));
  if (!$("#selects").contains(document.activeElement) || document.activeElement.tagName !== "SELECT" || !document.activeElement.matches(":open")) $("#selects").replaceChildren(...[
    state.view === "list" && status,
    b.types.length > 0 && select("type", "Any type", [...b.types.map((t) => [t.id, t.name]), [0, "No type"]]),
    select("priority", "Any priority", [[4, "Urgent"], [3, "High and up"], [2, "Medium and up"], [1, "Low and up"]]),
    b.labels.length > 0 && select("label", "Any label", b.labels.map((l) => [l.id, l.name])),
    filtering() && el("button", { class: "quiet", onclick: () => { state.filter = { ...noFilter(), status: state.filter.status }; renderMain(); } }, "Clear filters"),
  ].filter(Boolean));
  if (state.view === "board") renderBoard(); else renderList();
}

function renderBoard() {
  const old = $("#board"), scroll = {}, b = state.board;
  old?.querySelectorAll(".cards").forEach((c) => { scroll[c.dataset.id] = c.scrollTop; });
  const left = old?.scrollLeft ?? 0, composing = $(".compose textarea"), typed = composing?.value ?? "", composeFocus = composing && document.activeElement === composing;
  const focusId = document.activeElement?.closest?.(".card")?.dataset.id;
  const board = el("div", { id: "board" }, b.columns.map((c) => {
    const items = b.items.filter((i) => i.columnId === c.id && !i.deleted), shown = items.filter(matches);
    const cut = state.all.has(c.id) ? shown : shown.slice(0, LIMIT);
    return el("section", { class: "column" + (c.done ? " done" : ""), "aria-label": c.name },
      el("header", {}, el("h2", {}, c.name), el("span", { class: "dim" }, filtering() ? `${shown.length} of ${items.length}` : String(items.length)),
        el("button", { class: "quiet", "aria-label": `Add to ${c.name}`, title: `Add to ${c.name}`, onclick: () => { state.compose = c.id; renderBoard(); $(".compose textarea").focus(); } }, "+")),
      el("div", { class: "cards", "data-id": c.id }, state.compose === c.id && composer(c, typed), cut.map(card),
        shown.length > cut.length && el("button", { class: "quiet more", onclick: () => { state.all.add(c.id); renderBoard(); } }, `Show all ${shown.length}`)));
  }));
  $("#content").replaceChildren(board);
  board.scrollLeft = left;
  board.querySelectorAll(".cards").forEach((c) => { c.scrollTop = scroll[c.dataset.id] ?? 0; });
  if (composeFocus) $(".compose textarea")?.focus();
  else if (focusId) $(`.card[data-id="${focusId}"]`)?.focus({ preventScroll: true });
}

function card(i) {
  return el("article", { class: "card" + (i.id === state.open ? " open" : ""), "data-id": i.id, tabindex: 0, role: "button", onpointerdown: startDrag,
    onkeydown: (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); openItem(i.id); } } },
  el("div", { class: "title" }, i.title), el("div", { class: "facts" }, el("span", { class: "ref" }, i.ref), typeMark(typeOf(i)), labelsOf(i).map(labelMark), bars(i.priority)));
}

/** Type a title, Enter, type the next one. */
function composer(column, typed) {
  const text = el("textarea", { rows: 2, "aria-label": `New item in ${column.name}`, placeholder: "What needs doing?", value: typed });
  const close = () => { state.compose = null; renderBoard(); };
  text.addEventListener("keydown", async (e) => {
    if (e.key === "Escape") { e.stopPropagation(); close(); }
    if (e.key !== "Enter" || e.isComposing) return;
    e.preventDefault();
    const title = text.value;
    if (!title.trim()) return close();
    text.value = "";
    try { await call("addItem", { profileId: state.board.profile.id, columnId: column.id, title, priority: 0 }); }
    catch (x) { const t = $(".compose textarea") ?? text; if (!t.value) t.value = title; throw x; }
    await refresh();
  });
  text.addEventListener("blur", () => setTimeout(() => { if (text.isConnected && !text.value.trim() && document.activeElement !== text && document.hasFocus()) close(); }, 150));
  return el("div", { class: "compose" }, text, el("p", {}, "Enter adds it, Esc closes"));
}

const SORTS = {
  ref: (a, b) => a.number - b.number, title: (a, b) => a.title.localeCompare(b.title), priority: (a, b) => a.priority - b.priority,
  type: (a, b) => (typeOf(a)?.name ?? "").localeCompare(typeOf(b)?.name ?? ""), updated: (a, b) => (a.updated < b.updated ? -1 : a.updated > b.updated ? 1 : 0),
  column: (a, b) => state.board.columns.findIndex((c) => c.id === a.columnId) - state.board.columns.findIndex((c) => c.id === b.columnId),
};

function renderList() {
  const { by, down } = state.sort, st = state.filter.status, scroll = $("#list")?.scrollTop ?? 0;
  const items = state.board.items.filter((i) => (st === "deleted" ? i.deleted : !i.deleted && (st === "all" || (st === "done") === !!i.closed)) && matches(i))
    .sort((a, b) => (SORTS[by](a, b) || a.number - b.number) * (down ? -1 : 1));
  const head = (key, name) => el("th", { "aria-sort": by === key ? (down ? "descending" : "ascending") : "none" }, el("button", { onclick: () => { state.sort = { by: key, down: by === key ? !down : ["priority", "updated", "ref"].includes(key) }; keep("sort"); renderList(); } }, name + (by === key ? (down ? " ↓" : " ↑") : "")));
  const columnName = (i) => state.board.columns.find((c) => c.id === i.columnId).name;
  $("#content").replaceChildren(el("div", { id: "list" }, items.length === 0
    ? el("div", { class: "empty" }, el("h2", {}, "Nothing here"), el("p", {}, filtering() ? "No item matches these filters." : st === "deleted" ? "Deleted items show up here and can be restored." : "Items you add show up here."))
    : el("table", {}, el("thead", {}, el("tr", {}, head("ref", "Number"), head("title", "Title"), head("type", "Type"), head("column", "Column"), head("priority", "Priority"), el("th", {}, el("span", {}, "Labels")), head("updated", "Changed"))),
      el("tbody", {}, items.map((i) => el("tr", { class: i.id === state.open ? "open" : "", tabindex: 0, onclick: () => openItem(i.id), onkeydown: (e) => { if (e.key === "Enter") openItem(i.id); } },
        el("td", { class: "ref" }, i.ref), el("td", { class: "title" }, i.title), el("td", {}, typeMark(typeOf(i))), el("td", {}, columnName(i)), el("td", {}, bars(i.priority)), el("td", {}, labelsOf(i).map(labelMark)), el("td", { class: "dim" }, when(i.updated))))))));
  $("#list").scrollTop = scroll;
}

/* ---- dragging cards ---- */

let drag = null;

function startDrag(e) {
  if (e.button !== 0) return;
  const source = e.currentTarget, box = source.getBoundingClientRect(), id = +source.dataset.id;
  const from = { x: e.clientX, y: e.clientY };
  const slot = el("div", { class: "slot" });
  let ghost = null, frame = 0, at = from;

  const place = () => {
    ghost.style.left = at.x - (from.x - box.left) + "px";
    ghost.style.top = at.y - (from.y - box.top) + "px";
    const board = $("#board"), edge = board.getBoundingClientRect();
    if (at.x > edge.right - 50) board.scrollLeft += 12; else if (at.x < edge.left + 50) board.scrollLeft -= 12;
    const cards = [...document.querySelectorAll(".column")].find((c) => { const r = c.getBoundingClientRect(); return at.x >= r.left - 5 && at.x < r.right + 5; })?.querySelector(".cards");
    if (cards) {
      const r = cards.getBoundingClientRect();
      if (at.y > r.bottom - 40) cards.scrollTop += 10; else if (at.y < r.top + 40) cards.scrollTop -= 10;
      const next = [...cards.querySelectorAll(".card")].find((c) => { const q = c.getBoundingClientRect(); return at.y < q.top + q.height / 2; });
      if (next) { if (slot.nextSibling !== next) next.before(slot); }
      else if (slot.parentNode !== cards || slot.nextElementSibling?.matches(".card")) { const last = [...cards.querySelectorAll(".card")].at(-1); if (last) last.after(slot); else cards.append(slot); }
    }
    frame = requestAnimationFrame(place);
  };
  const move = (m) => {
    at = { x: m.clientX, y: m.clientY };
    if (ghost || Math.hypot(at.x - from.x, at.y - from.y) < 5) return;
    drag = {};
    ghost = source.cloneNode(true);
    ghost.classList.add("ghost");
    ghost.style.width = box.width + "px";
    document.body.append(ghost);
    source.classList.add("source");
    place();
  };
  const end = async (drop) => {
    cancelAnimationFrame(frame);
    removeEventListener("pointermove", move); removeEventListener("pointerup", up); removeEventListener("pointercancel", cancel); removeEventListener("blur", cancel); removeEventListener("keydown", escape, true);
    if (!ghost) { if (drop) openItem(id); return; }
    const cards = slot.closest(".cards");
    const near = (dir) => { let c = slot; do c = c[dir]; while (c && (!c.matches(".card") || c === source)); return c ? +c.dataset.id : null; };
    const target = drop && cards && { id, columnId: +cards.dataset.id, before: near("nextElementSibling"), after: near("previousElementSibling") };
    ghost.remove();
    if (target) source.replaceWith(), slot.replaceWith(source); else slot.remove();
    source.classList.remove("source");
    drag = null;
    try { if (target) await call("moveItem", target); }
    finally { await refresh(); }
  };
  const up = () => end(true), cancel = () => end(false);
  const escape = (k) => { if (k.key === "Escape") { k.stopPropagation(); cancel(); } };
  addEventListener("pointermove", move); addEventListener("pointerup", up); addEventListener("pointercancel", cancel); addEventListener("blur", cancel); addEventListener("keydown", escape, true);
}

/* ---- keys ---- */

addEventListener("keydown", (e) => {
  if ($("dialog[open]")) return;
  const ctrl = e.ctrlKey && !e.altKey && !e.shiftKey;
  if (ctrl && e.key === "n") { e.preventDefault(); if (state.board) newItemDialog(); else newProfileDialog(); }
  else if (ctrl && e.key === "f") { e.preventDefault(); $("#search")?.select(); }
  else if (e.key === "Escape") {
    if (document.activeElement?.id === "search" && state.filter.text) { state.filter.text = ""; renderMain(); }
    else if (editing) { finishBody(); renderPanel(); }
    else if (state.open) closeItem();
  }
});
// The browser's own menu only helps in text.
addEventListener("contextmenu", (e) => { if (!e.target.closest("input, textarea, .md, a") && !getSelection().toString()) e.preventDefault(); });
addEventListener("dragstart", (e) => e.preventDefault());

sendTheme();
call("git").then((g) => { state.git = g; renderSide(); });
setInterval(() => { if (state.git?.on) $("#side .git")?.replaceWith(gitButton()); }, 60000);
showProfile(+localStorage.profile || null);
