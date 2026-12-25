"use strict";
/* Small markdown: headings, lists, tasks, quotes, code, links, bold, italic, strike. Everything is escaped first. */
const esc = (s) => String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

function inline(text) {
  const kept = [];
  const keep = (html) => `\u0000${kept.push(html) - 1}\u0000`;
  const link = (url, name) => keep(`<a href="${url}" target="_blank" rel="noreferrer">${name}</a>`);
  let s = esc(text.replaceAll("\u0000", ""))
    .replace(/(`+)(.+?)\1/g, (_, t, code) => keep(`<code>${code}</code>`))
    .replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, (_, name, url) => link(url, name))
    .replace(/https?:\/\/(?:(?!&quot;|&lt;|&gt;|&#39;)[^\s\u0000])+/g, (url) => { const end = url.match(/[.,;:!?)]+$/)?.[0] ?? ""; const u = url.slice(0, url.length - end.length); return link(u, u) + end; })
    .replace(/\*\*(.+?)\*\*/g, "<strong>$1</strong>").replace(/~~(.+?)~~/g, "<s>$1</s>")
    .replace(/(^|[^\w*])\*(?!\s)([^*]+?)\*(?!\w)/g, "$1<em>$2</em>").replace(/(^|[^\w_])_(?!\s)([^_]+?)_(?!\w)/g, "$1<em>$2</em>");
  while (/\u0000\d+\u0000/.test(s)) s = s.replace(/\u0000(\d+)\u0000/g, (_, n) => kept[n]);
  return s;
}

const ITEM = /^(\s*)([-*+]|\d+[.)])\s+(.*)$/, TASK = /^\[([ xX])\]\s+(.*)$/;

function markdown(source) {
  const lines = source.split("\n");
  let html = "", i = 0;
  const special = (l) => /^\s*$|^#{1,6}\s|^```|^>|^\s*([-*_])(\s*\1){2,}\s*$/.test(l) || ITEM.test(l);

  function list(indent) {
    const ordered = /\d/.test(ITEM.exec(lines[i])[2]);
    let out = ordered ? `<ol start="${parseInt(ITEM.exec(lines[i])[2])}">` : "<ul>";
    while (i < lines.length) {
      const m = ITEM.exec(lines[i]);
      if (!m || m[1].length < indent || /\d/.test(m[2]) !== ordered) break;
      const task = TASK.exec(m[3]);
      out += task ? `<li class="task"><input type="checkbox" data-line="${i}" ${task[1] === " " ? "" : "checked"}>${inline(task[2])}` : `<li>${inline(m[3])}`;
      i++;
      while (i < lines.length && !special(lines[i])) out += "<br>" + inline(lines[i++].trim());
      const next = i < lines.length && ITEM.exec(lines[i]);
      if (next && next[1].length > m[1].length) out += list(next[1].length);
      out += "</li>";
    }
    return out + (ordered ? "</ol>" : "</ul>");
  }

  while (i < lines.length) {
    const l = lines[i];
    let m;
    if (/^\s*$/.test(l)) i++;
    else if (l.startsWith("```")) {
      const code = [];
      for (i++; i < lines.length && !lines[i].startsWith("```"); i++) code.push(lines[i]);
      i++;
      html += `<pre><code>${esc(code.join("\n"))}</code></pre>`;
    }
    else if ((m = /^(#{1,6})\s+(.*)$/.exec(l))) { const n = Math.min(m[1].length, 4); html += `<h${n}>${inline(m[2])}</h${n}>`; i++; }
    else if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(l)) { html += "<hr>"; i++; }
    else if (l.startsWith(">")) {
      const quote = [];
      while (i < lines.length && lines[i].startsWith(">")) quote.push(inline(lines[i++].replace(/^>\s?/, "")));
      html += `<blockquote>${quote.join("<br>")}</blockquote>`;
    }
    else if ((m = ITEM.exec(l))) html += list(m[1].length);
    else {
      const text = [inline(l)];
      for (i++; i < lines.length && !special(lines[i]); i++) text.push(inline(lines[i]));
      html += `<p>${text.join("<br>")}</p>`;
    }
  }
  return html;
}

/* Ticks or unticks the task on one line of the source. */
const toggleTask = (source, line) => source.split("\n").map((l, n) => n === line ? l.replace(/\[([ xX])\]/, (_, x) => x === " " ? "[x]" : "[ ]") : l).join("\n");
