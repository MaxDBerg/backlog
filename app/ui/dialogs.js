"use strict";
/* New item, new profile, profile settings. */

/** Opens a dialog. onSubmit gets the form; what it throws is shown and the dialog stays open. */
function dialog(title, content, submit, onSubmit, extra) {
  const error = el("p", { class: "error", role: "alert", hidden: true });
  const form = el("form", { method: "dialog", novalidate: true }, el("h2", {}, title), el("div", { class: "content" }, content, error),
    el("footer", {}, extra, el("span", { class: "space" }), el("button", { type: "button", onclick: () => d.close() }, "Cancel"), el("button", { class: "main" }, submit)));
  const d = el("dialog", { "aria-label": title }, form);
  let busy = false;
  form.addEventListener("input", () => { error.hidden = true; });
  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    if (busy) return;
    busy = true;
    try { if (await onSubmit(form) !== "stay") d.close(); error.hidden = true; }
    catch (x) { error.textContent = x.message; error.hidden = false; error.scrollIntoView({ block: "nearest" }); }
    finally { busy = false; }
  });
  form.addEventListener("keydown", (e) => { if (e.key === "Enter" && e.ctrlKey) { e.preventDefault(); form.requestSubmit(); } });
  d.addEventListener("close", () => d.remove());
  document.body.append(d);
  d.showModal();
  return d;
}
const field = (name, input) => el("label", { class: "field" }, el("span", {}, name), input);

/** Buttons to switch labels on and off. chosen is a Set of ids. */
function labelPicks(chosen, onChange) {
  return el("div", { class: "picks" }, state.board.labels.map((l) => el("button", { type: "button", color: l.color, "aria-pressed": String(chosen.has(l.id)), onclick: (e) => {
    if (!chosen.delete(l.id)) chosen.add(l.id);
    e.currentTarget.setAttribute("aria-pressed", String(chosen.has(l.id)));
    onChange?.();
  } }, l.name)));
}

function newItemDialog() {
  const b = state.board, labels = new Set();
  const title = el("input", { name: "title", autofocus: true, autocomplete: "off" });
  const body = el("textarea", { name: "body", placeholder: "Details, if any. Markdown works." });
  const another = el("input", { type: "checkbox" });
  dialog("New item", [
    field("Title", title), field("Description", body),
    el("div", { class: "row" },
      field("Column", el("select", { name: "column" }, options(b.columns.map((c) => [c.id, c.name]), b.columns[0].id))),
      field("Type", el("select", { name: "type" }, options(b.types.map((t) => [t.id, t.name]), "", ["", "No type"]))),
      field("Priority", el("select", { name: "priority" }, options(PRIORITY.map((p, n) => [n, p]), 0)))),
    b.labels.length > 0 && el("div", {}, el("div", { class: "dim" }, "Labels"), labelPicks(labels)),
  ], "Add item", async (form) => {
    const v = new FormData(form);
    const item = await call("addItem", { profileId: b.profile.id, title: v.get("title"), body: v.get("body"), columnId: +v.get("column"), typeId: +v.get("type") || null, priority: +v.get("priority"), labels: [...labels] });
    await refresh();
    toast(`Added ${item.ref}`, "Open", () => openItem(item.id));
    if (!another.checked) return;
    title.value = body.value = "";
    title.focus();
    return "stay";
  }, el("label", {}, another, " Add another after this"));
}

const TEMPLATES = [
  ["game", "Game", "Ideas, Backlog, Next up, In progress, Testing, Done"],
  ["application", "Application", "Ideas, Backlog, In progress, Review, Done"],
  ["simple", "Simple", "To do, Doing, Done"],
];

function newProfileDialog() {
  const key = el("input", { name: "key", maxlength: 8, autocomplete: "off", style: "text-transform: uppercase" });
  let typed = false;
  key.addEventListener("input", () => { typed = key.value !== ""; });
  const name = el("input", { name: "name", autofocus: true, autocomplete: "off", oninput: () => {
    if (typed) return;
    const words = name.value.normalize("NFD").replace(/[^A-Za-z0-9 ]/g, "").trim().split(/\s+/);
    key.value = (words.length > 1 ? words.map((w) => w[0]).join("") : words[0]).toUpperCase().slice(0, words.length > 1 ? 8 : 4);
  } });
  dialog("New profile", [
    field("Name", name),
    el("div", { class: "row" }, field("Short name, used in item numbers like GAME-12", key),
      el("label", { class: "field", style: "flex: none" }, el("span", {}, "Color"), el("input", { type: "color", name: "color", value: COLORS[state.profiles.length % COLORS.length] }))),
    el("fieldset", {}, el("legend", {}, "Start with these columns (you can change them later)"), el("div", { class: "templates" },
      TEMPLATES.map(([v, n, c], i) => el("label", {}, el("input", { type: "radio", name: "template", value: v, checked: i === 0 }), el("span", {}, n), el("small", {}, c))))),
  ], "Create profile", async (form) => {
    const p = await call("addProfile", Object.fromEntries(new FormData(form)));
    await showProfile(p.id);
  });
}

function settingsDialog() {
  const b = state.board, p = b.profile;
  const lists = {};
  function entryList(kind, title, entries, addText) {
    const box = el("div", { class: "entries" });
    const add = (x) => {
      const row = el("div", { class: "entry" },
        kind !== "columns" && el("input", { type: "color", "aria-label": "Color", value: x.color }),
        el("input", { value: x.name, "aria-label": "Name", autocomplete: "off" }),
        kind === "columns" && el("label", { title: "Items in this column count as done" }, el("input", { type: "checkbox", checked: x.done }), "Done"),
        el("button", { type: "button", class: "quiet", "aria-label": "Move up", title: "Move up", onclick: () => { row.previousElementSibling?.before(row); } }, "↑"),
        el("button", { type: "button", class: "quiet", "aria-label": "Move down", title: "Move down", onclick: () => { row.nextElementSibling?.after(row); } }, "↓"),
        el("button", { type: "button", class: "quiet", "aria-label": "Remove", title: "Remove", onclick: () => { row.remove(); showMove(); } }, "✕"));
      row.dataset.id = x.id ?? "";
      box.append(row);
      return row;
    };
    entries.forEach(add);
    lists[kind] = () => [...box.children].map((r) => ({ id: +r.dataset.id || null, name: $("input:not([type=color], [type=checkbox])", r).value, color: $("[type=color]", r)?.value, done: $("[type=checkbox]", r)?.checked ?? false }));
    return el("fieldset", {}, el("legend", {}, title), box, el("button", { type: "button", onclick: () => $("input:not([type=color])", add({ name: "", color: COLORS[box.children.length % COLORS.length] })).focus() }, addText));
  }
  const moveTo = el("select", {});
  const moveRow = el("label", { class: "field", hidden: true }, el("span", {}, "Move the items of the removed columns to"), moveTo);
  function showMove() {
    const left = lists.columns().filter((c) => c.id);
    const gone = b.columns.filter((c) => !left.some((l) => l.id === c.id));
    const chosen = moveTo.value;
    moveTo.replaceChildren(...options(left.map((c) => [c.id, c.name]), chosen));
    moveRow.hidden = !gone.some((c) => b.items.some((i) => i.columnId === c.id));
  }
  const d = dialog("Profile settings", [
    field("Name", el("input", { name: "name", value: p.name, autocomplete: "off" })),
    el("div", { class: "row" }, field("Short name (also changes the item numbers)", el("input", { name: "key", value: p.key, maxlength: 8, autocomplete: "off", style: "text-transform: uppercase" })),
      el("label", { class: "field", style: "flex: none" }, el("span", {}, "Color"), el("input", { type: "color", name: "color", value: p.color }))),
    entryList("columns", "Columns", b.columns, "Add column"), moveRow,
    entryList("types", "Types", b.types, "Add type"), entryList("labels", "Labels", b.labels, "Add label"),
  ], "Save", async (form) => {
    const v = new FormData(form);
    await call("saveProfile", { id: p.id, edit: { key: v.get("key"), name: v.get("name"), color: v.get("color"), columns: lists.columns(), types: lists.types(), labels: lists.labels(), moveTo: moveRow.hidden ? null : +moveTo.value } });
    state.filter = noFilter();
    await refresh();
  }, el("button", { type: "button", class: "quiet danger", onclick: () => { d.close(); deleteProfileDialog(); } }, "Delete profile…"));
}

function deleteProfileDialog() {
  const { profile: p, items } = state.board;
  dialog(`Delete ${p.name}?`, [
    el("p", { style: "margin: 0" }, `This removes the profile and its ${items.length} item${items.length === 1 ? "" : "s"} for good. Only the daily backups still have them.`),
    field(`Type ${p.key} to confirm`, el("input", { name: "key", autocomplete: "off", autofocus: true })),
  ], "Delete for good", async (form) => {
    if (form.elements.key.value.trim().toUpperCase() !== p.key) throw new Error(`Type ${p.key} exactly.`);
    closeItem();
    await call("deleteProfile", { id: p.id });
    await showProfile(null);
  });
}

function gitDialog() {
  const g = state.git;
  const on = el("input", { type: "checkbox", name: "on", checked: g.on, onchange: () => { remote.disabled = !on.checked; } });
  const remote = el("input", { name: "remote", value: g.remote, disabled: !g.on, autocomplete: "off", spellcheck: "false", placeholder: "https://github.com/you/my-backlog.git" });
  dialog("Git copy", [
    el("p", { style: "margin: 0" }, "Keeps every version of your backlog in a Git repository, as text files you can read. Changes are copied some seconds after you make them. Edits made in the repository don't come back here."),
    el("label", {}, on, " Copy every change to Git"),
    field("Address of an empty repository, or leave it out to keep the history on this PC only", remote),
    el("p", { class: "hint" }, "Anyone who can open the repository can read your items, so make it private."),
    g.on && (g.error ? el("p", { class: "error" }, g.error) : el("p", { class: "hint" }, `Last copied: ${when(g.saved)}`)),
  ], "Save and copy now", async (form) => {
    const button = $("button.main", form);
    button.disabled = true;
    try {
      state.git = await call("saveGit", { on: on.checked, remote: remote.value });
      renderSide();
      if (state.git.on && state.git.error) throw new Error(state.git.error);
      toast(state.git.on ? "Copied to Git" : "The Git copy is off. What is already there stays.");
    } finally { button.disabled = false; }
  });
}
