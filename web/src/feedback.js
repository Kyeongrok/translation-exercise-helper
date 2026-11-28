// 교정 결과 화면. 호스트가 보내는 마크다운 조각을 이어 붙여 그린다.
//   호스트 → 화면: show {entry}, delta {text}, ask-start {question}, done, error {message}, busy {busy}
//   화면 → 호스트: ready, ask {text}, cancel
//   entry = { source, translation, section, page, feedback, followUps: [{question, answer}] }
import { marked } from "marked";

const webview = window.chrome?.webview;
const post = (msg) => webview?.postMessage(msg);

marked.setOptions({ gfm: true, breaks: true });

let entry = null;
let busy = false;
let error = "";

const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? "").replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

function render() {
  const content = $("content");
  if (!entry) {
    updateAsk();
    return;
  }
  const meta = [entry.section, entry.page ? `p.${entry.page}` : ""].filter(Boolean).join(" · ");
  const hasSource = !!(entry.source && entry.source.trim());
  let html = `
    <div class="card ${hasSource ? "" : "nosrc"}">
      <span class="meta">${esc(meta)}</span>
      <div class="label">원문</div>
      <div class="src">${hasSource ? esc(entry.source) : "원문 없음 — 번역만 보고 교정합니다"}</div>
    </div>
    <div class="card">
      <div class="label">내 번역</div>
      <div class="mine">${esc(entry.translation)}</div>
    </div>`;

  const ups = entry.followUps || [];
  const streamingMain = busy && ups.length === 0;
  html += `<div class="md ${streamingMain ? "cursor" : ""}">${marked.parse(entry.feedback || "")}</div>`;
  ups.forEach((f, i) => {
    const streaming = busy && i === ups.length - 1;
    html += `<div class="q">${esc(f.question)}</div><div class="md ${streaming ? "cursor" : ""}">${marked.parse(f.answer || "")}</div>`;
  });
  if (error) html += `<div class="err">${esc(error)}</div>`;

  const scroll = $("scroll");
  const nearBottom = scroll.scrollHeight - scroll.scrollTop - scroll.clientHeight < 80;
  content.innerHTML = html;
  if (busy && nearBottom) scroll.scrollTop = scroll.scrollHeight;
  updateAsk();
}

let frame = 0;
function scheduleRender() {
  if (frame) return;
  frame = requestAnimationFrame(() => { frame = 0; render(); });
}

function updateAsk() {
  const q = $("question");
  const b = $("send");
  q.disabled = !entry || busy;
  b.disabled = !entry && !busy;
  b.textContent = busy ? "중지" : "질문";
  b.classList.toggle("stop", busy);
}

function send() {
  if (busy) { post({ type: "cancel" }); return; }
  const q = $("question");
  const text = q.value.trim();
  if (!text || !entry) return;
  q.value = "";
  post({ type: "ask", text });
}

$("send").addEventListener("click", send);
$("question").addEventListener("keydown", (e) => {
  if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
    e.preventDefault();
    send();
  }
});

// Ctrl+W w(또는 Ctrl+W Ctrl+W): 번역(에디터) 화면으로 옮겨 간다.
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
  if (e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey && e.code === "KeyW") {
    e.preventDefault();
    e.stopPropagation();
    ctrlW = true;
  }
}, true);

// 질문 칸 밖에서는 Space: 오디오 재생/일시정지. ←/→: 설정에서 켰을 때만 앞뒤 이동.
document.addEventListener("keydown", (e) => {
  const action = { " ": "toggle", ArrowLeft: "back", ArrowRight: "forward" }[e.key];
  if (action && (action === "toggle" || window.__arrowKeys) && !e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey && !e.isComposing
      && !e.target.closest?.("input, textarea, select, button")) {
    e.preventDefault();
    post({ type: "media", action });
  }
}, true);

webview?.addEventListener("message", (e) => {
  const msg = e.data;
  switch (msg?.type) {
    case "focus":
      // Ctrl+W w 로 넘어오면 질문 칸에 커서를 둔다.
      window.focus();
      $("question")?.focus();
      break;
    case "show":
      entry = msg.entry;
      entry.followUps = entry.followUps || [];
      error = "";
      $("scroll").scrollTop = 0;
      render();
      break;
    case "ask-start":
      if (!entry) return;
      entry.followUps.push({ question: msg.question, answer: "" });
      error = "";
      render();
      $("scroll").scrollTop = $("scroll").scrollHeight;
      break;
    case "delta":
      if (!entry) return;
      if (entry.followUps.length) entry.followUps[entry.followUps.length - 1].answer += msg.text;
      else entry.feedback = (entry.feedback || "") + msg.text;
      scheduleRender();
      break;
    case "busy":
      busy = !!msg.busy;
      render();
      break;
    case "error":
      error = msg.message || "오류";
      render();
      break;
  }
});

post({ type: "ready" });
