"use strict";
/* The open item, on the right. Every field saves itself. */
let editing = null; // { id, rev, text, saved, timer, busy } while the description is being written

function openItem(id) {
  if (state.open === id) return;
  finishBody();
  state.open = id;
  render();
  $(`.card[data-id="${id}"]`)?.scrollIntoView({ block: "nearest", inline: "nearest" });
}

function closeItem() {
  finishBody();
  state.open = null;
  render();
}

async function change(id, c) {
  try { await call("updateItem", { id, change: c }); }
  finally { await refresh(); }
}

/* ---- description: saved while typing ---- */

function saveBody(force = false) {
  const e = editing;
  if (!e) return Promise.resolve();
  clearTimeout(e.timer);
  if (e.busy) return e.busy.then(() => saveBody(force));
  if (e.text === e.saved || (e.conflict && !force)) return Promise.resolve();
  const text = e.text;
  e.busy = call("updateItem", { id: e.id, change: { body: text, basedOn: force ? null : e.rev } }).then((item) => {
    Object.assign(e, { rev: item.rev, saved: text, conflict: false });
    Object.assign(itemById(e.id) ?? {}, item);
  }, (x) => {
    if (!x.conflict) { toast("The description isn't saved: " + x.message); return; }
    e.conflict = true;
    if (editing === e) showConflict();
    else toast(`The description of an item was changed elsewhere, so your text wasn't saved.`, "Copy my text", () => navigator.clipboard.writeText(text));
  }).finally(() => { e.busy = null; });
  return e.busy;
}

function startBody(item) {
  editing = { id: item.id, rev: item.rev, text: item.body, saved: item.body };
  renderPanel();
  const t = $("#panel textarea.body");
  t.focus();
  t.setSelectionRange(t.value.length, t.value.length);
}

/** Leaves writing mode; the last words are still saved. */
function finishBody() {
  if (!editing) return;
  if (editing.conflict) {
    const { id, text } = editing;
    toast("Your text wasn't saved: the item was changed elsewhere.", "Save mine anyway", () => change(id, { body: text }));
    editing = null;
    return;
  }
  const done = saveBody();
  editing = null;
  done.then(refresh);
}

function showConflict() {
  const box = $("#panel .conflict");
  if (!box) return;
  box.replaceChildren(el("div", { class: "notice" }, "This item was changed somewhere else while you were writing.",
    el("button", { onclick: async () => { await saveBody(true); box.replaceChildren(); $("#panel textarea.body")?.focus(); } }, "Keep mine"),
    el("button", { onclick: async () => { editing = null; await refresh(); } }, "Take theirs")));
}

// Called by the program right before the window closes.
window.flush = () => { document.activeElement?.blur?.(); saveBody(); };

/* ---- the panel ---- */

function renderPanel() {
  const panel = $("#panel"), item = itemById(state.open);
  panel.hidden = !item;
  if (!item) { state.open = null; editing = null; panel.replaceChildren(); return; }
  const b = state.board, writing = editing?.id === item.id;

  // Loading again must not disturb someone who is typing.
  const focus = panel.contains(document.activeElement) ? document.activeElement : null;
  if (panel.dataset.id === String(item.id) && focus && (focus.matches("textarea.title") || (writing && focus.matches("textarea.body")))) {
    if (writing && !editing.busy && item.rev !== editing.rev) {
      if (item.body === editing.saved) editing.rev = item.rev; // only another field changed
      else { editing.conflict = true; showConflict(); }
    }
    return;
  }
  const focusName = panel.dataset.id === String(item.id) ? focus?.dataset.name : null;
  const scroll = panel.dataset.id === String(item.id) ? $(".scroll", panel)?.scrollTop ?? 0 : 0;
  panel.dataset.id = item.id;

  const title = el("textarea", { class: "title", rows: 1, "aria-label": "Title", spellcheck: "false", value: item.title });
  const fit = () => { title.style.height = "auto"; title.style.height = title.scrollHeight + 2 + "px"; };
  title.addEventListener("input", fit);
  title.addEventListener("keydown", (e) => {
    if (e.key === "Enter") { e.preventDefault(); title.blur(); }
    if (e.key === "Escape") { e.stopPropagation(); title.value = itemById(item.id)?.title ?? item.title; title.blur(); }
  });
  title.addEventListener("blur", () => {
    const now = itemById(item.id)?.title ?? item.title;
    if (!title.value.trim()) { title.value = now; fit(); }
    else if (title.value.trim() !== now) change(item.id, { title: title.value });
  });

  const pick = (name, list, value, first, save) => [el("span", {}, name), el("select", { "aria-label": name, "data-name": name, onchange: (e) => save(+e.target.value) }, options(list, value, first))];
  const labels = new Set(item.labels);

  let body;
  if (writing) {
    body = [el("div", { class: "conflict" }), el("textarea", { class: "body", "aria-label": "Description", value: editing.text,
      oninput: (e) => { editing.text = e.target.value; clearTimeout(editing.timer); editing.timer = setTimeout(saveBody, 700); },
      onkeydown: (e) => { if (e.key === "Escape" || (e.key === "Enter" && e.ctrlKey)) { e.preventDefault(); e.stopPropagation(); finishBody(); renderPanel(); } } }),
    el("p", { class: "hint" }, "Saves while you type. Lists: \"- text\", tasks: \"- [ ] text\", **bold**, `code`. Esc when done.")];
  } else if (item.body.trim()) {
    const md = el("div", { class: "md" });
    md.innerHTML = markdown(item.body);
    md.addEventListener("click", (e) => {
      if (e.target.closest("a") || getSelection().toString()) return;
      if (e.target.matches("input[data-line]")) { change(item.id, { body: toggleTask(item.body, +e.target.dataset.line), basedOn: item.rev }); return; }
      if (!item.deleted) startBody(item);
    });
    body = [md];
  } else body = [el("button", { class: "quiet dim", style: "margin-left: -12px", onclick: () => startBody(item) }, "Add a description…")];

  panel.replaceChildren(
    el("header", {}, el("span", { class: "ref" }, item.ref), el("button", { class: "quiet", title: "Copy the number", onclick: () => navigator.clipboard.writeText(item.ref).then(() => toast(`Copied ${item.ref}`)) }, "Copy"), el("span", { class: "space" }),
      !item.deleted && el("button", { class: "quiet danger", onclick: () => removeItem(item) }, "Delete"),
      el("button", { class: "quiet", "aria-label": "Close", title: "Close (Esc)", onclick: closeItem }, "✕")),
    el("div", { class: "scroll" },
      item.deleted && el("div", { class: "notice" }, "This item is deleted.", el("button", { onclick: () => call("deleteItem", { id: item.id, deleted: false }).then(refresh) }, "Restore")),
      title,
      el("div", { class: "fields" },
        pick("Column", b.columns.map((c) => [c.id, c.name]), item.columnId, null, (v) => call("moveItem", { id: item.id, columnId: v }).finally(refresh)),
        pick("Type", b.types.map((t) => [t.id, t.name]), item.typeId, [0, "No type"], (v) => change(item.id, { typeId: v })),
        pick("Priority", PRIORITY.map((p, n) => [n, p]), item.priority, null, (v) => change(item.id, { priority: v })),
        b.labels.length > 0 && [el("span", {}, "Labels"), labelPicks(labels, () => change(item.id, { labels: [...labels] }))]),
      el("div", { class: "bodyhead" }, el("h3", {}, "Description"), !writing && item.body.trim() && !item.deleted && el("button", { class: "quiet", onclick: () => startBody(item) }, "Edit"),
        writing && el("button", { class: "quiet", onclick: () => { finishBody(); renderPanel(); } }, "Done")),
      body,
      el("p", { class: "times" }, `Created ${when(item.created)}, changed ${when(item.updated)}` + (item.closed ? `, done ${when(item.closed)}` : ""))));
  fit();
  $(".scroll", panel).scrollTop = scroll;
  if (writing && editing.conflict) showConflict();
  if (focusName) $(`[data-name="${focusName}"]`, panel)?.focus();
}

async function removeItem(item) {
  closeItem();
  await call("deleteItem", { id: item.id, deleted: true });
  await refresh();
  toast(`Deleted ${item.ref}`, "Undo", () => call("deleteItem", { id: item.id, deleted: false }).then(refresh));
}
