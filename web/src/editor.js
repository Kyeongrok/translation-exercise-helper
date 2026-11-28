// 번역을 쓰는 에디터. CodeMirror 6 + Vim 확장.
// 호스트(WPF)와는 chrome.webview 메시지로만 주고받는다.
//   호스트 → 에디터: load {text, line}, saved, focus, toast {text}, request-check, request-save, ime {korean}
//   에디터 → 호스트: ready, save {text, line}, check {text, section, line}, mode {mode}, dirty {dirty}, ime-off,
//                    open-file, new-file (빈 화면의 버튼)
import { EditorView, keymap, lineNumbers, highlightActiveLine, highlightActiveLineGutter, drawSelection } from "@codemirror/view";
import { EditorState, Prec } from "@codemirror/state";
import { defaultKeymap, history, historyKeymap } from "@codemirror/commands";
import { markdown } from "@codemirror/lang-markdown";
import { syntaxHighlighting, defaultHighlightStyle } from "@codemirror/language";
import { searchKeymap, highlightSelectionMatches } from "@codemirror/search";
import { oneDark } from "@codemirror/theme-one-dark";
import { vim, Vim, getCM } from "@replit/codemirror-vim";

const webview = window.chrome?.webview;
const post = (msg) => webview?.postMessage(msg);

let view = null;
let savedText = "";
let dirty = false;
let mode = "normal";
let pendingSave = null; // 저장 요청한 내용. 호스트가 saved 로 답하면 이것이 저장본이 된다.

// ── 보낼 줄 찾기 ────────────────────────────────────────────
// 제목(#)과 빈 줄은 번역이 아니다.
const isTextLine = (doc, n) => {
  const t = doc.line(n).text.trim();
  return t !== "" && !t.startsWith("#");
};

function sectionAbove(doc, n) {
  for (let i = n; i >= 1; i--) {
    const t = doc.line(i).text.trim();
    if (t.startsWith("#")) return t.replace(/^#+\s*/, "");
  }
  return "";
}

/** 커서 줄. 빈 줄이면 바로 위 줄(방금 쓴 줄)을 쓴다. 한 줄 = 원문 한 덩어리의 번역으로 본다. */
function lineAround(doc, n) {
  if (isTextLine(doc, n)) return n;
  let i = n - 1;
  while (i >= 1 && doc.line(i).text.trim() === "") i--;
  return i >= 1 && isTextLine(doc, i) ? i : null;
}

function linesText(doc, from, to) {
  const out = [];
  for (let i = from; i <= to; i++) out.push(doc.line(i).text);
  return out.join("\n").trim();
}

/** 보낼 번역: 범위를 주면 그 줄들, 선택(비주얼)이 있으면 선택, 없으면 커서 줄. */
function pickTranslation(range) {
  const { state } = view;
  const doc = state.doc;
  const sel = state.selection.main;
  if (range) {
    return { text: linesText(doc, range.from, range.to), line: range.from };
  }
  if (!sel.empty) {
    return { text: state.sliceDoc(sel.from, sel.to).trim(), line: doc.lineAt(sel.from).number };
  }
  const n = lineAround(doc, doc.lineAt(sel.head).number);
  if (n == null) return null;
  return { text: doc.line(n).text.trim(), line: n };
}

function check(range) {
  if (!view) return;
  const picked = pickTranslation(range);
  if (!picked || !picked.text) {
    toast("커서를 번역한 줄에 두세요");
    return;
  }
  save(); // 교정 전에 저장해 둔다.
  post({ type: "check", text: picked.text, section: sectionAbove(view.state.doc, picked.line), line: picked.line });
}

function cursorLine() {
  return view ? view.state.doc.lineAt(view.state.selection.main.head).number : 1;
}

function save() {
  if (!view) return;
  pendingSave = view.state.doc.toString();
  post({ type: "save", text: pendingSave, line: cursorLine() });
}

function setDirty(value) {
  if (dirty === value) return;
  dirty = value;
  post({ type: "dirty", dirty });
}

let toastTimer = 0;
function toast(text) {
  const el = document.getElementById("toast");
  el.textContent = text;
  el.classList.add("show");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.classList.remove("show"), 1400);
}

// ── Vim 설정 ────────────────────────────────────────────
// 줄바꿈된 긴 문단에서는 화면 줄 단위로 움직이는 편이 편하다.
Vim.map("j", "gj", "normal");
Vim.map("k", "gk", "normal");
Vim.map("j", "gj", "visual");
Vim.map("k", "gk", "visual");
Vim.defineEx("write", "w", () => save());
Vim.defineEx("check", "ch", (_cm, params) => {
  // :'<,'>check 처럼 범위를 주면 그 줄들을 보낸다(0부터 세므로 +1).
  if (params.line != null && params.lineEnd != null && params.lineEnd !== params.line) {
    check({ from: params.line + 1, to: params.lineEnd + 1 });
  } else {
    check();
  }
});

// ── 에디터 만들기 ────────────────────────────────────────
function extensions() {
  return [
    vim({ status: true }),
    Prec.highest(keymap.of([
      { key: "Mod-Enter", run: () => { check(); return true; } },
      { key: "Mod-s", run: () => { save(); return true; } },
    ])),
    lineNumbers(),
    highlightActiveLineGutter(),
    highlightActiveLine(),
    drawSelection(),
    history(),
    highlightSelectionMatches(),
    keymap.of([...defaultKeymap, ...historyKeymap, ...searchKeymap]),
    markdown(),
    syntaxHighlighting(defaultHighlightStyle, { fallback: true }),
    oneDark,
    EditorView.lineWrapping,
    EditorView.updateListener.of((u) => {
      if (u.docChanged) setDirty(u.state.doc.toString() !== savedText);
    }),
  ];
}

function hookVim() {
  const cm = getCM(view);
  if (!cm) return;
  cm.on("vim-mode-change", (e) => {
    mode = e.mode;
    post({ type: "mode", mode });
  });
}

function load(text, line) {
  savedText = text;
  dirty = false;
  const state = EditorState.create({ doc: text, extensions: extensions() });
  if (!view) {
    view = new EditorView({ state, parent: document.getElementById("editor") });
    window.__view = view; // 개발자 도구(F12)에서 들여다볼 때 쓴다.
  } else {
    view.setState(state);
  }
  document.getElementById("empty").style.display = "none";
  hookVim();
  mode = "normal";
  const n = Math.min(Math.max(line || 1, 1), view.state.doc.lines);
  const pos = view.state.doc.line(n).from;
  view.dispatch({ selection: { anchor: pos }, effects: EditorView.scrollIntoView(pos, { y: "center" }) });
  view.focus();
  post({ type: "mode", mode });
}

// 파일이 없을 때 보이는 빈 화면의 버튼
document.getElementById("open-file").addEventListener("click", () => post({ type: "open-file" }));
document.getElementById("new-file").addEventListener("click", () => post({ type: "new-file" }));

// 한글 입력기가 켜진 채로 노멀 모드에서 키를 누르면(조합 중 = keyCode 229) 입력기를 끄게 한다.
document.addEventListener("keydown", (e) => {
  if (mode !== "insert" && mode !== "replace" && (e.isComposing || e.keyCode === 229)) {
    post({ type: "ime-off" });
  }
}, true);

// 노멀 모드에서 Ctrl+W w(또는 Ctrl+W Ctrl+W): 교정 화면으로 옮겨 간다.
let ctrlW = false;
document.addEventListener("keydown", (e) => {
  if (["Control", "Shift", "Alt", "Meta"].includes(e.key)) return;
  if (ctrlW) {
    ctrlW = false;
    if (e.code === "KeyW" && !e.altKey && !e.metaKey) {
      e.preventDefault();
      e.stopPropagation();
      post({ type: "switch-pane" });
    }
    return;
  }
  if (e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey && e.code === "KeyW"
      && mode === "normal" && view && !e.target.closest?.("input, textarea")) {
    e.preventDefault();
    e.stopPropagation();
    ctrlW = true;
  }
}, true);

// 노멀 모드에서 Space: 오디오 재생/일시정지. ←/→: 설정에서 켰을 때만 앞뒤 이동(아니면 Vim 커서 이동).
// f<Space>, d<Space> 처럼 이어지는 키를 기다리는 중이거나 : 명령 줄 같은 입력칸에서는 Vim 에 그대로 넘긴다.
document.addEventListener("keydown", (e) => {
  const action = { " ": "toggle", ArrowLeft: "back", ArrowRight: "forward" }[e.key];
  if (!action || e.ctrlKey || e.altKey || e.shiftKey || e.metaKey || e.isComposing) return;
  if (action !== "toggle" && !window.__arrowKeys) return;
  if (mode !== "normal" || !view) return;
  if (e.target.closest?.("input, textarea")) return;
  const input = getCM(view)?.state?.vim?.inputState;
  if (input && (input.keyBuffer?.length || input.operator || input.motion || input.prefixRepeat?.length
      || input.motionRepeat?.length || input.selectedCharacter)) return;
  e.preventDefault();
  e.stopPropagation();
  post({ type: "media", action });
}, true);

window.addEventListener("focus", () => post({ type: "mode", mode }));

webview?.addEventListener("message", (e) => {
  const msg = e.data;
  switch (msg?.type) {
    case "load":
      load(msg.text ?? "", msg.line);
      break;
    case "saved":
      if (view) {
        savedText = pendingSave ?? view.state.doc.toString();
        setDirty(view.state.doc.toString() !== savedText);
      }
      toast("저장됨");
      break;
    case "focus":
      view?.focus();
      break;
    case "request-check":
      check();
      break;
    case "request-save":
      save();
      break;
    case "toast":
      toast(msg.text);
      break;
    case "ime":
      document.body.classList.toggle("ime-ko", !!msg.korean);
      break;
  }
});

post({ type: "ready" });
