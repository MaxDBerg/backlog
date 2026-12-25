// Drives the real program (release\Backlog.exe, or the folder in BACKLOG_PROGRAM) on a throwaway database, on a hidden desktop. Needs node 22 and python.
//   node tests/ui.mjs [folder for screenshots]
import { spawn, execFileSync } from "node:child_process";
import { mkdtempSync, writeFileSync, mkdirSync, rmSync, existsSync, readdirSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url)), root = dirname(here), shots = process.argv[2];
const dir = mkdtempSync(join(tmpdir(), "backlog-ui-")), PORT = 9471;
const program = process.env.BACKLOG_PROGRAM ?? join(root, "release");
const env = { ...process.env, BACKLOG_DB: join(dir, "backlog.db"), BACKLOG_DEBUG_PORT: String(PORT) };
const bl = (...a) => execFileSync(join(program, "bl.exe"), a, { env, encoding: "utf8" }).trim();
const wait = (ms) => new Promise((r) => setTimeout(r, ms));
let checks = 0, app, ws;
const is = (got, want, what) => { checks++; if (JSON.stringify(got) !== JSON.stringify(want)) throw new Error(`${what}: got ${JSON.stringify(got)}, want ${JSON.stringify(want)}`); };
if (shots) mkdirSync(shots, { recursive: true });

async function start() {
  app = spawn("python", [join(here, "hidden.py"), join(program, "Backlog.exe")], { env, stdio: ["pipe", "inherit", "inherit"] });
  let page;
  for (let n = 0; n < 100 && !page; n++) { await wait(200); try { page = (await (await fetch(`http://127.0.0.1:${PORT}/json`)).json()).find((t) => t.url.includes("app.backlog")); } catch {} }
  if (!page) throw new Error("the window did not start");
  ws = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((r) => { ws.onopen = r; });
  ws.onmessage = ({ data }) => { const m = JSON.parse(data); if (m.id) { pending.get(m.id)(m.result ?? m); pending.delete(m.id); } else if (m.method === "Runtime.exceptionThrown") errors.push(m.params.exceptionDetails.exception?.description ?? m.params.exceptionDetails.text); };
  await cmd("Runtime.enable");
}
/** Closes the window the way the X button does. */
async function stop() { const gone = new Promise((r) => app.on("exit", r)); app.stdin.write("close\n"); await Promise.race([gone, wait(8000).then(() => { throw new Error("the window did not close"); })]); }
const pending = new Map(), errors = []; let id = 0;
const cmd = (method, params = {}) => new Promise((r) => { pending.set(++id, r); ws.send(JSON.stringify({ id, method, params })); });
const ev = async (expression) => { const r = await cmd("Runtime.evaluate", { expression, returnByValue: true, awaitPromise: true, userGesture: true }); if (r.exceptionDetails) throw new Error(expression + ": " + r.exceptionDetails.exception?.description); return r.result?.value; };
const until = async (x, what = x) => { for (let n = 0; n < 60; n++) { if (await ev(x)) { checks++; return; } await wait(80); } throw new Error("waited in vain for: " + what); };
const mouse = (type, x, y, more = {}) => cmd("Input.dispatchMouseEvent", { type, x, y, button: "left", buttons: type === "mouseReleased" ? 0 : 1, clickCount: 1, ...more });
const at = async (sel, fy = 0.5) => { const p = await ev(`(() => { const e = ${sel.startsWith("(") ? sel : `document.querySelector(${JSON.stringify(sel)})`}; e.scrollIntoView({ block: "nearest", inline: "nearest" }); const r = e.getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height * ${fy}]; })()`); return p; };
const click = async (sel) => { const [x, y] = await at(sel); await mouse("mousePressed", x, y); await mouse("mouseReleased", x, y); };
const button = (text) => `([...document.querySelectorAll("dialog button, button")].find((b) => b.textContent === ${JSON.stringify(text)}))`;
const type = (text) => cmd("Input.insertText", { text });
const KEYS = { Enter: 13, Escape: 27, n: 78, f: 70 };
const key = async (k, modifiers = 0) => { await cmd("Input.dispatchKeyEvent", { type: "keyDown", key: k, windowsVirtualKeyCode: KEYS[k], modifiers, text: k === "Enter" ? "\r" : undefined }); await cmd("Input.dispatchKeyEvent", { type: "keyUp", key: k, windowsVirtualKeyCode: KEYS[k], modifiers }); };
const shot = async (name) => shots && writeFileSync(join(shots, name + ".png"), Buffer.from((await cmd("Page.captureScreenshot", { format: "png" })).data, "base64"));
const choose = (sel, text) => ev(`(() => { const s = document.querySelector(${JSON.stringify(sel)}); s.value = [...s.options].find((o) => o.text === ${JSON.stringify(text)}).value; s.dispatchEvent(new Event("change", { bubbles: true })); })()`);
const column = (n) => ev(`[...document.querySelectorAll(".column")][${n}].innerText && [...document.querySelectorAll(".column")[${n}].querySelectorAll(".card .title")].map((t) => t.textContent)`);
const card = (title) => `([...document.querySelectorAll(".card")].find((c) => c.querySelector(".title").textContent === ${JSON.stringify(title)}))`;
const drag = async (title, target, fy) => { await at(target); const [x, y] = await at(card(title)); const [tx, ty] = await at(target, fy); await mouse("mousePressed", x, y); for (let n = 1; n <= 6; n++) { await mouse("mouseMoved", x + (tx - x) * n / 6, y + (ty - y) * n / 6); await wait(20); } await wait(60); await shot("drag"); await mouse("mouseReleased", tx, ty); await wait(250); };

try {
  await start();
  await until(`document.querySelector(".empty")`);
  await shot("empty");

  // first profile, from the empty screen
  await wait(500); // the window may still be taking its size
  await click(".empty button"); await until(`document.activeElement.name === "name"`); await type("Test Game"); is(await ev(`document.querySelector("[name=key]").value`), "TG", "short name suggested");
  await ev(`document.querySelector("[name=key]").select()`); await type("GAME"); await shot("new-profile"); await click(button("Create profile"));
  await until(`document.querySelectorAll(".column").length === 6`);

  // quick adding in a column
  await click(`([...document.querySelectorAll(".column header button")][0])`);
  for (const t of ["First idea", "Second idea", "Third idea"]) { await type(t); await key("Enter"); await until(card(t)); }
  is(await column(0), ["Third idea", "Second idea", "First idea"], "added on top"); await key("Escape"); is(await ev(`!!document.querySelector(".compose")`), false, "composer closed");

  // dragging: within a column, to another, to an empty one
  await drag("Third idea", card("First idea"), 0.9); is(await column(0), ["Second idea", "First idea", "Third idea"], "dragged down");
  await drag("First idea", `([...document.querySelectorAll(".column")][1])`); is(await column(1), ["First idea"], "dragged to an empty column");
  await drag("Second idea", card("First idea"), 0.1); is(await column(1), ["Second idea", "First idea"], "dragged above");
  await drag("Second idea", `([...document.querySelectorAll(".column")][5])`); is(await ev(`document.querySelector(".profile .count").textContent`), "2", "done isn't open");
  is(JSON.parse(bl("show", "GAME-2", "--json")).closed !== null, true, "closed in the database");

  // new item dialog
  await key("n", 2); await until(`document.querySelector("dialog[open]")`); await click(button("Add item")); await until(`document.querySelector("dialog .error:not([hidden])")`, "title needed");
  await ev(`document.querySelector("dialog [name=title]").focus()`); await type("Fireball leaves burning ground <b>");
  await ev(`document.querySelector("dialog [name=body]").focus()`); await type("Burns for **3 s**.\n\n- [ ] effect\n- [x] damage\n\nSee https://example.com/a_b_c. <img src=x onerror=alert(1)>");
  await choose("dialog [name=type]", "Feature"); await choose("dialog [name=priority]", "High"); await click(`([...document.querySelectorAll("dialog .picks button")][0])`); await shot("new-item"); await key("Enter", 2);
  await until(card("Fireball leaves burning ground <b>"));

  // the panel
  await click(card("Fireball leaves burning ground <b>")); await until(`document.querySelector("#panel .md")`);
  is(await ev(`document.querySelectorAll("#panel .md img").length`), 0, "html is escaped"); is(await ev(`document.querySelector("#panel .md a").href`), "https://example.com/a_b_c", "link");
  await click("#panel .md input"); await until(`document.querySelectorAll("#panel .md input:checked").length === 2`, "task ticked"); await shot("panel");
  await choose('#panel [data-name="Priority"]', "Urgent"); await until(`document.querySelector(".card .bars.p4")`);
  await click(`([...document.querySelectorAll("#panel .picks button")][1])`); await until(`document.querySelectorAll(".card .label").length === 2`);
  await ev(`document.querySelector("#panel textarea.title").select()`); await type("Fireball burns the ground"); await key("Enter"); await until(card("Fireball burns the ground"));

  // writing, while the command line changes the same item
  await click(button("Edit")); await until(`document.querySelector("#panel textarea.body")`); await type("\nmore"); await wait(1100);
  is(JSON.parse(bl("show", "GAME-4", "--json")).body.endsWith("\nmore"), true, "saved while typing");
  bl("edit", "GAME-4", "--priority", "low"); await until(`document.querySelector(".card .bars.p1")`, "change from the command line shows up");
  await type(" words"); await wait(1100); is(JSON.parse(bl("show", "GAME-4", "--json")).body.endsWith("more words"), true, "still saving after another field changed");
  bl("edit", "GAME-4", "--body", "theirs"); await until(`document.querySelector("#panel .conflict .notice")`); await type("!"); await wait(900); is(JSON.parse(bl("show", "GAME-4", "--json")).body, "theirs", "not overwritten"); await shot("conflict");
  await click(button("Keep mine")); await wait(300); is(JSON.parse(bl("show", "GAME-4", "--json")).body.endsWith("words!"), true, "kept mine");
  await key("Escape"); await until(`document.querySelector("#panel .md")`);

  // delete and undo
  await click(button("Delete")); await until(`!document.querySelector('.card[data-id="4"]')`); await click(button("Undo")); await until(card("Fireball burns the ground"));

  // filters and the list
  await key("f", 2); await type("fire GROUND"); await until(`document.querySelectorAll(".card").length === 1`); await key("Escape"); await until(`document.querySelectorAll(".card").length === 4`);
  await click(button("List")); await until(`document.querySelectorAll("#list tbody tr").length === 3`); await choose("[data-key=status]", "Open and done"); await until(`document.querySelectorAll("#list tbody tr").length === 4`); await shot("list"); await click(button("Board"));

  // settings: remove a column that has items
  await click(button("Settings")); await click(`([...document.querySelectorAll(".entries")][0].children[1].querySelector("[title=Remove]"))`); await until(`!document.querySelector("dialog label.field[hidden]")`, "asks where the items go");
  await choose("dialog fieldset + label select", "Ideas"); await shot("settings"); await click(button("Save")); await until(`document.querySelectorAll(".column").length === 5`); is(await column(0), ["Fireball burns the ground", "Third idea", "First idea"], "items moved along");

  // closing with unsaved words, and opening again
  await click(card("First idea")); await click(button("Add a description…")); await type("last words"); await stop();
  is(JSON.parse(bl("show", "GAME-1", "--json")).body, "last words", "saved on closing");
  bl("profile", "Other app", "APP"); is(readdirSync(join(dir, "backups")).length, 1, "backup made");
  await start(); await until(`document.querySelectorAll(".profile").length === 2`); is(await ev(`document.querySelector(".profile[aria-current=true] .name").textContent`), "Test Game", "last profile opens");

  // the Git copy: a wrong address, then a good one, a change, and the last change before closing
  const bare = join(dir, "remote.git"), git = (...a) => execFileSync("git", ["-C", bare, ...a], { encoding: "utf8" }).trim(); mkdirSync(bare); git("init", "-q", "--bare", "-b", "main");
  await click("#side .git"); await click("dialog [name=on]"); await click("dialog [name=remote]"); await type(join(dir, "nowhere")); await click(button("Save and copy now")); await until(`document.querySelector("dialog .error:not([hidden])")?.textContent.startsWith("Git can't upload")`); await shot("git");
  await ev(`document.querySelector("dialog [name=remote]").select()`); await type(bare); await click(button("Save and copy now")); await until(`!document.querySelector("dialog")`); is(git("show", "main:GAME/GAME-1.md").endsWith("last words"), true, "copied to Git");
  bl("edit", "GAME-1", "--title", "Renamed by bl"); for (let n = 0; n < 45 && !git("log", "-1", "--format=%s", "main").includes("Renamed"); n++) await wait(500); is(git("log", "-1", "--format=%s", "main"), "GAME-1: Renamed by bl", "the window copies changes from the command line");
  bl("edit", "GAME-1", "--title", "First idea"); await until(card("First idea")); await stop(); for (let n = 0; n < 30 && !git("log", "-1", "--format=%s", "main").includes("First"); n++) await wait(300); is(git("log", "-1", "--format=%s", "main"), "GAME-1: First idea", "copied after closing");
  bl("move", "GAME-1", "Testing"); for (let n = 0; n < 40 && !git("show", "main:GAME/GAME-1.md").includes('"Testing"'); n++) await wait(300); is(git("show", "main:GAME/GAME-1.md").includes('"Testing"'), true, "bl copies when no window is open"); bl("move", "GAME-1", "Ideas");
  await start(); await until(card("First idea"));

  // a full board, in dark and light
  if (shots) {
    const words = ["Staff slam knocks back", "Dungeon door stays open after a wipe", "Footsteps on stone too loud", "Healing circle radius unclear", "Boss health bar over the minimap", "Respawn timer shown to the team", "Dodge cancels the wrong attack", "Ice wall blocks allies"];
    const cols = ["Ideas", "Next up", "In progress", "Testing", "Done"], types = ["Idea", "Feature", "Bug", "Balance", "Content"], labels = ["Gameplay", "Art", "Audio", "UI"], pr = ["none", "low", "medium", "high", "urgent"];
    words.forEach((w, n) => bl("add", "GAME", w, "--column", cols[n % 5], "--type", types[(n * 3) % 5], "--label", labels[n % 4], "--priority", pr[(n * 2) % 5]));
    await wait(1300); await click(card("Healing circle radius unclear"));
    for (const v of ["dark", "light"]) { await cmd("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: v }] }); await wait(200); await shot("board-" + v); }
  }
  // speed with many items
  await ev(`(async () => { for (let n = 0; n < 600; n++) await call("addItem", { profileId: 1, title: "Item number " + n, priority: n % 5, body: "Some text ".repeat(30) }); })()`);
  const ms = await ev(`(async () => { const t = performance.now(); await refresh(); return Math.round(performance.now() - t); })()`); console.log(`loading and drawing 600+ items: ${ms} ms`); is(ms < 500, true, "fast enough");
  await stop();
  is(errors, [], "no script errors");
  console.log(`${checks} checks passed`);
} catch (e) { console.error("FAILED after", checks, "checks:", e.message, errors); await Promise.race([shot("failed"), wait(1500)]); process.exitCode = 1; app?.stdin.write("kill\n"); await wait(800); }
finally { ws?.close(); for (let n = 0; n < 10 && existsSync(dir); n++) { try { rmSync(dir, { recursive: true, force: true }); } catch { await wait(300); } } process.exit(); }
