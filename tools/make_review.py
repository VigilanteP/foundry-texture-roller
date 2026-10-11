#!/usr/bin/env python3
"""Local PR-style review page for the mod source.

Usage: make_review.py [out.html]   (run from the mod root)

Generates review.html: sidebar file list, line-numbered source, click a
line number to select (shift-click extends a range), write a note, and
"Copy questions" exports every note as "file:start-end — text" markdown
for pasting into the Claude session. Notes persist in localStorage keyed
by file+line, so the page survives regeneration after code edits (stale
line numbers after big edits are on you — regenerate and re-anchor).
"""
import glob
import html
import json
import os
import sys

FILES = sorted(glob.glob("src/*.cs"))

page = ["""<!doctype html><meta charset="utf-8"><title>TR Code Review</title><style>
body{margin:0;display:flex;height:100vh;font:13px/1.45 ui-monospace,monospace;background:#14141a;color:#ccc}
#side{width:200px;min-width:200px;background:#0e0e12;padding:12px;overflow-y:auto}
#side a{display:block;color:#8ac;text-decoration:none;padding:3px 6px;border-radius:4px}
#side a:hover{background:#1c1c26}
#side .cnt{color:#666;font-size:11px}
#main{flex:1;overflow-y:auto;padding:0 20px 60vh 0}
h2{color:#ddd;font:600 15px system-ui;background:#1a1a22;padding:8px 14px;margin:26px 0 0;
   border-radius:6px 6px 0 0;position:sticky;top:0}
.file{border:1px solid #26262e;border-top:none;border-radius:0 0 6px 6px;margin-bottom:8px}
.ln{display:flex}
.ln:hover{background:#191922}
.ln.sel{background:#2a2a14}
.ln.noted{background:#1e2a1e}
.no{width:52px;min-width:52px;text-align:right;padding-right:10px;color:#555;cursor:pointer;user-select:none}
.no:hover{color:#d98019}
.code{white-space:pre;flex:1}
.c-comment{color:#6a9955}.c-str{color:#ce9178}.c-kw{color:#569cd6}
.c-num{color:#b5cea8}.c-type{color:#4ec9b0}.c-attr{color:#c586c0}
.note{margin:2px 0 6px 62px;background:#232314;border:1px solid #4a4a22;border-radius:4px;padding:6px 8px}
.note textarea{width:95%;background:#1a1a10;color:#dc9;border:none;font:inherit;resize:vertical}
.note .meta{color:#886;font-size:11px}
#bar{position:fixed;bottom:0;left:200px;right:0;background:#0e0e12;padding:8px 16px;
     border-top:1px solid #333;display:flex;gap:12px;align-items:center;font-family:system-ui}
#bar button{background:#d98019;border:none;color:#000;padding:6px 14px;border-radius:4px;cursor:pointer;font-weight:600}
#count{color:#888}
</style><div id=side><b style="color:#ddd">Files</b>"""]

file_lines = {}
for f in FILES:
    n = sum(1 for _ in open(f))
    file_lines[f] = n
    page.append(f'<a href="#{html.escape(os.path.basename(f))}">{html.escape(os.path.basename(f))} <span class=cnt>{n}</span></a>')
page.append('</div><div id=main>')


KEYWORDS = set("""abstract as base bool break byte case catch char checked class const
continue decimal default delegate do double else enum event explicit extern false finally
fixed float for foreach goto if implicit in int interface internal is lock long namespace
new null object operator out override params private protected public readonly ref return
sbyte sealed short sizeof stackalloc static string struct switch this throw true try
typeof uint ulong unchecked unsafe ushort using var virtual void volatile while get set
partial where yield when nameof""".split())

import re as _re
IDENT = _re.compile(r"[A-Za-z_][A-Za-z0-9_]*")
NUM = _re.compile(r"\d[\dxXa-fA-F_.]*[fFuUlL]*")


def _span(cls, text):
    return f'<span class={cls}>{html.escape(text)}</span>'


def _plain(seg):
    """keywords / numbers / PascalCase types inside a non-string segment"""
    out, i = [], 0
    while i < len(seg):
        m = IDENT.match(seg, i)
        if m:
            w = m.group(0)
            if w in KEYWORDS: out.append(_span("c-kw", w))
            elif w[0].isupper() and any(c.islower() for c in w): out.append(_span("c-type", w))
            else: out.append(html.escape(w))
            i = m.end(); continue
        m = NUM.match(seg, i)
        if m and (i == 0 or not seg[i-1].isalnum()):
            out.append(_span("c-num", m.group(0))); i = m.end(); continue
        out.append(html.escape(seg[i])); i += 1
    return "".join(out)


def hl(line):
    """single-pass state machine: strings and comments win over everything"""
    out, i, n = [], 0, len(line)
    plain_start = 0
    def flush(upto):
        if upto > plain_start:
            out.append(_plain(line[plain_start:upto]))
    while i < n:
        c = line[i]
        if c == "/" and i + 1 < n and line[i+1] == "/":
            flush(i)
            out.append(_span("c-comment", line[i:]))
            return "".join(out)
        if c == '"' or (c == "@" and i + 1 < n and line[i+1] == '"'):
            flush(i)
            j = i + (2 if c == "@" else 1)
            verbatim = c == "@"
            while j < n:
                if line[j] == '"':
                    if verbatim and j + 1 < n and line[j+1] == '"': j += 2; continue
                    j += 1; break
                if not verbatim and line[j] == "\\": j += 2; continue
                j += 1
            out.append(_span("c-str", line[i:j]))
            i = j; plain_start = i; continue
        if c == "'":
            flush(i)
            j = i + 1
            while j < n:
                if line[j] == "\\": j += 2; continue
                if line[j] == "'": j += 1; break
                j += 1
            out.append(_span("c-str", line[i:j]))
            i = j; plain_start = i; continue
        i += 1
    flush(n)
    return "".join(out)


for f in FILES:
    base = os.path.basename(f)
    page.append(f'<h2 id="{html.escape(base)}">{html.escape(f)}</h2><div class=file data-file="{html.escape(f)}">')
    for i, line in enumerate(open(f), 1):
        page.append(f'<div class=ln data-l={i}><span class=no>{i}</span><span class=code>{hl(line.rstrip(chr(10)))}</span></div>')
    page.append('</div>')

page.append("""</div>
<div id=bar><button onclick=copyAll()>Copy questions</button><span id=count></span>
<span style="color:#666">click a line number = note · shift-click = range · notes autosave</span></div>
<script>
const KEY = "tr-review-notes";
let notes = JSON.parse(localStorage.getItem(KEY) || "{}");   // id -> {file,a,b,text}
let anchor = null;

function save(){ localStorage.setItem(KEY, JSON.stringify(notes)); refresh(); }
function refresh(){
  document.querySelectorAll(".note").forEach(n => n.remove());
  document.querySelectorAll(".ln.noted").forEach(n => n.classList.remove("noted"));
  let c = 0;
  for (const id in notes){
    const n = notes[id]; c++;
    const fileDiv = document.querySelector(`.file[data-file="${n.file}"]`);
    if (!fileDiv) continue;
    for (let l = n.a; l <= n.b; l++){
      const ln = fileDiv.querySelector(`.ln[data-l="${l}"]`);
      if (ln) ln.classList.add("noted");
    }
    const at = fileDiv.querySelector(`.ln[data-l="${n.b}"]`);
    if (!at) continue;
    const box = document.createElement("div");
    box.className = "note";
    box.innerHTML = `<div class=meta>${n.file}:${n.a}${n.b>n.a?"-"+n.b:""}
      <a href=# style="color:#a66;float:right" onclick="delete notes['${id}'];save();return false">delete</a></div>`;
    const ta = document.createElement("textarea");
    ta.value = n.text; ta.rows = Math.max(2, n.text.split("\\n").length);
    ta.addEventListener("input", () => { notes[id].text = ta.value; localStorage.setItem(KEY, JSON.stringify(notes)); });
    box.appendChild(ta);
    at.after(box);
    if (!n.text) ta.focus();
  }
  document.getElementById("count").textContent = c + " question" + (c==1?"":"s");
}
document.querySelectorAll(".no").forEach(no => no.addEventListener("click", ev => {
  const ln = no.parentElement, file = ln.closest(".file").dataset.file, l = +ln.dataset.l;
  if (ev.shiftKey && anchor && anchor.file === file){
    const a = Math.min(anchor.l, l), b = Math.max(anchor.l, l);
    delete notes[anchor.id];
    const id = file + ":" + a + "-" + b;
    notes[id] = {file, a, b, text: (anchor.text || "")};
    anchor = null; save(); return;
  }
  const id = file + ":" + l + "-" + l;
  if (notes[id] && !ev.shiftKey){ anchor = null; return; }   // exists: edit in place
  notes[id] = {file, a: l, b: l, text: ""};
  anchor = {file, l, id, text: ""};
  save();
}));
function copyAll(){
  const parts = [];
  const sorted = Object.values(notes).sort((x,y)=> x.file.localeCompare(y.file) || x.a - y.a);
  for (const n of sorted)
    if (n.text.trim())
      parts.push(`${n.file}:${n.a}${n.b>n.a?"-"+n.b:""} — ${n.text.trim()}`);
  navigator.clipboard.writeText(parts.join("\\n\\n"));
  document.getElementById("count").textContent = "copied " + parts.length + " to clipboard";
}
refresh();
</script>""")

out = sys.argv[1] if len(sys.argv) > 1 else "review.html"
open(out, "w").write("\n".join(page))
total = sum(file_lines.values())
print(f"{out}: {len(FILES)} files, {total} lines")
