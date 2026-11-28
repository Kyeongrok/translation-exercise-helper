// PDF.js 뷰어(viewer.html)에 끼워 넣는 스크립트. 드래그한 원문과 현재 쪽을 호스트(WPF)로 보낸다.
//   뷰어 → 호스트: selection {text, page}, page {page}, loaded {pages, title}, check
(() => {
  const post = (msg) => window.chrome?.webview?.postMessage(msg);

  // 뷰어 설정은 PDF.js 가 읽기 전에 넣어야 한다.
  document.addEventListener("webviewerloaded", () => {
    const opts = window.PDFViewerApplicationOptions;
    if (!opts) return;
    opts.set("viewerCssTheme", 2); // 도구 모음은 어둡게(쪽은 흰 바탕 그대로)
    opts.set("disablePreferences", true);
  });

  // PDF 글자 층에서 고른 글은 줄마다 줄바꿈이 끼어 있다. 한 문단으로 이어 붙인다.
  function normalize(text) {
    return text
      .replace(/­/g, "")                       // 소프트 하이픈
      .replace(/([a-z])-[ \t]*\r?\n[ \t]*([a-z])/g, "$1$2") // 줄 끝에서 끊긴 낱말
      .replace(/[ \t]*\r?\n[ \t]*/g, " ")
      .replace(/[  ]{2,}/g, " ")
      .trim();
  }

  let last = "";
  function report() {
    const sel = window.getSelection();
    if (!sel || sel.isCollapsed) return;
    const text = normalize(sel.toString());
    if (!text || text === last) return;
    last = text;
    const node = sel.anchorNode?.nodeType === 1 ? sel.anchorNode : sel.anchorNode?.parentElement;
    const page = node?.closest?.(".page")?.dataset?.pageNumber;
    post({ type: "selection", text, page: page ? Number(page) : null });
  }

  document.addEventListener("mouseup", () => setTimeout(report, 0));
  document.addEventListener("keyup", (e) => {
    if (e.key === "Shift" || e.shiftKey) setTimeout(report, 0);
  });
  // PDF 쪽에 초점이 있어도 Ctrl+Enter 로 교정을 보낼 수 있게 한다.
  document.addEventListener("keydown", (e) => {
    if (e.ctrlKey && e.key === "Enter") {
      e.preventDefault();
      post({ type: "check" });
    }
    // Space: 오디오 재생/일시정지, ←/→: 설정에서 켰을 때만 앞뒤 이동(찾기 칸 등 입력칸에서는 원래대로).
    const action = { " ": "toggle", ArrowLeft: "back", ArrowRight: "forward" }[e.key];
    if (action && (action === "toggle" || window.__arrowKeys) && !e.ctrlKey && !e.altKey && !e.shiftKey && !e.metaKey && !e.isComposing
        && !e.target.closest?.("input, textarea, select, [contenteditable='true']")) {
      e.preventDefault();
      e.stopPropagation();
      post({ type: "media", action });
    }
  }, true);

  function hook() {
    const app = window.PDFViewerApplication;
    if (!app?.eventBus) {
      setTimeout(hook, 200);
      return;
    }
    app.eventBus.on("pagechanging", (e) => post({ type: "page", page: e.pageNumber }));
    // 탭 제목에는 내부 파일 이름(토큰)이 섞이므로 PDF 메타데이터의 제목을 쓴다.
    app.eventBus.on("documentloaded", async () => {
      let title = "";
      try {
        title = (await app.pdfDocument.getMetadata())?.info?.Title || "";
      } catch { /* 제목 없음 */ }
      post({ type: "loaded", pages: app.pagesCount, title });
    });
  }
  hook();
})();
