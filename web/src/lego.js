// 레고 추천 화면. 가진 부품 목록, three.js 3D 뷰어(LDraw), Claude 추천·설계를 한 화면에 둔다.
//   호스트 → 화면: init {inventory, designs, library}, library {state, progress, error},
//                   claude-start {kind}, delta {text}, claude-done {kind, text, sessionId, error, cancelled}
//   화면 → 호스트: ready, save-inventory {items}, save-designs {designs}, download-library, ask {...}, cancel
//   휴대폰의 부탁: 호스트 → 화면 phone-ask {id, kind, title, request, from, items}, phone-cancel {id}
//                  화면 → 호스트 phone-asked {id, ideas, designId, problems, error}
// 부품 파일과 색 정의는 호스트가 /ldraw/ 아래로 내준다(LDraw 공식 라이브러리 zip).
import * as THREE from "three";
import { OrbitControls } from "three/addons/controls/OrbitControls.js";
import { LDrawLoader } from "three/addons/loaders/LDrawLoader.js";
import { LDrawConditionalLineMaterial } from "three/addons/materials/LDrawConditionalLineMaterial.js";
import { RoomEnvironment } from "three/addons/environments/RoomEnvironment.js";

const webview = window.chrome?.webview;
const post = (msg) => webview?.postMessage(msg);
const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? "").replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

// ───────────────────────── 상태

let inventory = [];          // [{part, color, qty}]
let groups = [];             // [{id, name, keys: ["3001|4", ...]}] — 내 부품 중 일부를 묶은 것
let activeGroup = "";        // 고른 그룹 id. 비면 전체 부품
const picked = new Set();    // 그룹이 없을 때 체크한 부품 key
let designs = [];            // [{id, title, request, explanation, ldraw, sessionId, createdAt}]
let library = "missing";     // missing | downloading | ready
let colors = new Map();      // code → {code, name, hex}
let ideas = [];              // 마지막 아이디어 추천
let current = null;          // 지금 보는 설계
let check = null;            // current 의 검사 결과
let selectedPart = -1;       // 미리 보는 부품 줄
let busy = null;             // 진행 중인 Claude 요청 {kind, title, request, text, designId}
let build = null;            // 직접 조립 중이면 그 상태(아래 「직접 조립」)
let lastError = "";

// 부품 번호 → Promise<{description, min, max} | {missing: true}>
const partInfo = new Map();

// ───────────────────────── 색

// 한국어로 적어도 알아듣게. 값은 LDraw 색 코드.
const KOREAN_COLORS = {
  검정: 0, 검은색: 0, 까망: 0, 파랑: 1, 파란색: 1, 초록: 2, 녹색: 2, 초록색: 2, 빨강: 4, 빨간색: 4, 갈색: 70,
  회색: 71, 밝은회색: 71, 진회색: 72, 어두운회색: 72, 흰색: 15, 하양: 15, 노랑: 14, 노란색: 14, 주황: 25, 주황색: 25,
  분홍: 13, 핑크: 13, 보라: 22, 보라색: 22, 황갈색: 19, 베이지: 19, 하늘: 9, 하늘색: 9, 연두: 10, 연두색: 10, 투명: 47, 라임: 27,
};

const normName = (s) => String(s).toLowerCase().replace(/[\s_\-]/g, "");

function resolveColor(text) {
  const t = String(text ?? "").trim();
  if (!t) return null;
  const paren = t.match(/\((\d+)\)\s*$/);
  if (paren && colors.has(+paren[1])) return +paren[1];
  if (/^\d+$/.test(t)) return colors.size === 0 || colors.has(+t) ? +t : null;
  const n = normName(t);
  if (n in KOREAN_COLORS) return KOREAN_COLORS[n];
  for (const c of colors.values()) if (normName(c.name) === n) return c.code;
  // Light Gray, Bright Red 처럼 다른 이름도 조금 받아 준다.
  const alias = { lightgray: 71, lightgrey: 71, darkgray: 72, darkgrey: 72, brightred: 4, brightblue: 1, brightyellow: 14, brown: 70, gray: 71, grey: 71, beige: 19 };
  return alias[n] ?? null;
}

const colorName = (code) => colors.get(code)?.name.replace(/_/g, " ") ?? `색 ${code}`;
const colorHex = (code) => colors.get(code)?.hex ?? "#888";

async function loadColors() {
  const text = await (await fetch("/ldraw/LDConfig.ldr")).text();
  colors = new Map();
  for (const m of text.matchAll(/^0\s+!COLOUR\s+(\S+)\s+CODE\s+(\d+)\s+VALUE\s+(#[0-9A-Fa-f]{6})/gm)) {
    const code = +m[2];
    if (code === 16 || code === 24) continue; // 상속색·외곽선색
    colors.set(code, { code, name: m[1], hex: m[3] });
  }
  updateColorSwatch();
}

// ── 색 고르기 칸: 색 견본이 보이는 드롭다운. 비었을 때는 자주 쓰는 색부터.
const COMMON_COLORS = [15, 0, 4, 1, 14, 2, 71, 72, 70, 19, 25, 27, 13, 22, 10, 9, 5, 28, 47, 36, 33, 34, 46, 320, 308, 84, 85, 26];
const KOREAN_NAME = {};
for (const [k, code] of Object.entries(KOREAN_COLORS)) KOREAN_NAME[code] ??= k;

const isTrans = (code) => /^trans/i.test(colors.get(code)?.name || "");
const swatchHtml = (code) => `<span class="swatch ${isTrans(code) ? "trans" : ""}" style="--c:${colorHex(code)};${isTrans(code) ? "" : `background:${colorHex(code)}`}"></span>`;

let colorOptions = [];
let colorAct = -1;

function filterColors(text) {
  const t = text.trim();
  if (!t) {
    const common = COMMON_COLORS.filter((c) => colors.has(c));
    return { list: [...common, ...[...colors.keys()].filter((c) => !common.includes(c))], split: common.length };
  }
  const n = normName(t);
  const hits = [...colors.values()].filter((c) => normName(c.name).includes(n) || String(c.code).startsWith(t)
    || Object.entries(KOREAN_COLORS).some(([k, code]) => code === c.code && k.includes(n)));
  const rank = (c) => (String(c.code) === t ? 0 : normName(c.name).startsWith(n) || (KOREAN_NAME[c.code] || "").startsWith(n) ? 1 : 2)
    + (COMMON_COLORS.includes(c.code) ? 0 : 0.5);
  hits.sort((a, b) => rank(a) - rank(b) || a.name.length - b.name.length);
  return { list: hits.map((c) => c.code), split: 0 };
}

// all: 칸에 적힌 글과 상관없이 모든 색을 보인다(이미 고른 색이 있을 때 누르면).
function openColorPop(all = false) {
  if (!colors.size) return;
  const { list, split } = filterColors(all ? "" : $("colorIn").value);
  colorOptions = list;
  const chosen = resolveColor($("colorIn").value);
  colorAct = Math.max(0, list.indexOf(chosen));
  if (!list.length) colorAct = -1;
  $("colorPop").innerHTML = list.length
    ? list.map((code, i) => (split && i === split ? `<div class="cdiv"></div>` : "") + `
      <div class="copt ${i === colorAct ? "act" : ""}" data-code="${code}">
        ${swatchHtml(code)}<span>${esc(colorName(code))}</span>${KOREAN_NAME[code] ? `<em>${esc(KOREAN_NAME[code])}</em>` : ""}<small>${code}</small>
      </div>`).join("")
    : `<div class="copt muted">맞는 색이 없어요</div>`;
  $("colorPop").hidden = false;
  $("colorPop").querySelector(".copt.act")?.scrollIntoView({ block: "nearest" });
}

const closeColorPop = () => { $("colorPop").hidden = true; colorAct = -1; };

function pickColor(code) {
  $("colorIn").value = `${colorName(code)} (${code})`;
  closeColorPop();
  updateColorSwatch();
  $("colorIn").dispatchEvent(new Event("change"));
}

function updateColorSwatch() {
  const code = resolveColor($("colorIn").value);
  const sw = $("colorSw");
  sw.className = "swatch" + (code === null ? " empty" : isTrans(code) ? " trans" : "");
  sw.style.cssText = code === null ? "" : `--c:${colorHex(code)};${isTrans(code) ? "" : `background:${colorHex(code)}`}`;
}

// 이미 고른 색("Blue (1)")이 있으면 걸러 내지 않고 전체 목록을 보여 준다. 글자를 치면 그때부터 거른다.
const openColorPopAll = () => { if ($("colorPop").hidden) openColorPop(resolveColor($("colorIn").value) !== null); };
$("colorIn").addEventListener("focus", openColorPopAll);
$("colorIn").addEventListener("click", openColorPopAll);
$("colorIn").addEventListener("input", () => { updateColorSwatch(); openColorPop(); });
$("colorIn").addEventListener("blur", () => setTimeout(closeColorPop, 100));
$("colorIn").addEventListener("keydown", (e) => {
  const pop = $("colorPop");
  if (e.key === "ArrowDown" || e.key === "ArrowUp") {
    e.preventDefault();
    if (pop.hidden) return openColorPop(resolveColor($("colorIn").value) !== null);
    if (!colorOptions.length) return;
    colorAct = (colorAct + (e.key === "ArrowDown" ? 1 : -1) + colorOptions.length) % colorOptions.length;
    pop.querySelectorAll(".copt").forEach((el) => el.classList.toggle("act", +el.dataset.code === colorOptions[colorAct]));
    pop.querySelector(".copt.act")?.scrollIntoView({ block: "nearest" });
  } else if (e.key === "Enter" && !pop.hidden && colorAct >= 0) {
    // 목록이 열려 있으면 Enter 는 색 고르기(추가는 한 번 더 Enter).
    e.preventDefault();
    pickColor(colorOptions[colorAct]);
  } else if (e.key === "Enter" && !e.isComposing) {
    e.preventDefault();
    $("addForm").requestSubmit();
  } else if (e.key === "Escape" && !pop.hidden) {
    e.preventDefault();
    closeColorPop();
  } else if (e.key === "Tab" && !pop.hidden && colorAct >= 0 && $("colorIn").value.trim()) {
    pickColor(colorOptions[colorAct]);
  }
});
$("colorPop").addEventListener("mousedown", (e) => {
  e.preventDefault(); // 입력칸 초점을 지킨다
  const opt = e.target.closest(".copt[data-code]");
  if (opt) pickColor(+opt.dataset.code);
});

// ───────────────────────── 3D 뷰어

const wrap = $("canvasWrap");
const renderer = new THREE.WebGLRenderer({ antialias: true });
renderer.setPixelRatio(window.devicePixelRatio);
renderer.toneMapping = THREE.ACESFilmicToneMapping;
wrap.prepend(renderer.domElement);

const scene = new THREE.Scene();
scene.background = new THREE.Color(0x1e1e1e);
scene.environment = new THREE.PMREMGenerator(renderer).fromScene(new RoomEnvironment(), 0.04).texture;
const grid = new THREE.GridHelper(640, 32, 0x444444, 0x2e2e2e); // 20 LDU(스터드 하나) 칸
scene.add(grid);

const camera = new THREE.PerspectiveCamera(40, 1, 1, 20000);
camera.position.set(260, 220, 320);
const controls = new OrbitControls(camera, renderer.domElement);
controls.enableDamping = true;

const loader = new LDrawLoader();
loader.setConditionalLineMaterial(LDrawConditionalLineMaterial);
loader.setPartsLibraryPath("/ldraw/");
let materialsLoaded = null;
const ensureMaterials = () => (materialsLoaded ??= loader.preloadMaterials("/ldraw/LDConfig.ldr"));

let model = null; // 화면에 있는 그룹

function resize() {
  const w = wrap.clientWidth, h = wrap.clientHeight;
  renderer.setSize(w, h, false);
  camera.aspect = w / Math.max(h, 1);
  camera.updateProjectionMatrix();
}
new ResizeObserver(resize).observe(wrap);
resize();

renderer.setAnimationLoop(() => {
  controls.update();
  renderer.render(scene, camera);
});

function viewMessage(html) { $("viewMsg").innerHTML = html || ""; }

function parseLdraw(text) {
  return new Promise((resolve, reject) => loader.parse(text, resolve, reject));
}

function showGroup(group, title) {
  if (model) {
    scene.remove(model);
    model.traverse((o) => o.geometry?.dispose());
  }
  model = group;
  group.rotation.x = Math.PI; // LDraw 는 -Y 가 위
  scene.add(group);
  $("viewTitle").textContent = title || "";

  const steps = group.userData.numBuildingSteps || 1;
  const step = $("step");
  step.max = steps - 1;
  step.value = steps - 1;
  step.disabled = steps <= 1;
  applyStep();
  fit();
}

function applyStep() {
  const step = +$("step").value;
  const steps = model?.userData.numBuildingSteps || 1;
  $("stepLabel").textContent = steps > 1 ? `${step + 1} / ${steps}` : "";
  model?.traverse((c) => {
    if (c.isGroup && c !== model) c.visible = (c.userData.buildingStep ?? 0) <= step;
  });
}
$("step").addEventListener("input", applyStep);

function fit() {
  if (!model) return;
  const box = new THREE.Box3().setFromObject(model);
  if (box.isEmpty()) return;
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  grid.position.y = build ? -build.ground : box.min.y;
  const radius = Math.max(size.length() / 2, 30);
  const dist = radius / Math.sin(THREE.MathUtils.degToRad(camera.fov / 2)) * 1.05;
  const dir = new THREE.Vector3(0.75, 0.6, 1).normalize();
  camera.position.copy(center).addScaledVector(dir, dist);
  controls.target.copy(center);
  camera.near = dist / 100;
  camera.far = dist * 20;
  camera.updateProjectionMatrix();
}
$("fitBtn").addEventListener("click", fit);

// ───────────────────────── 썸네일

// 목록 줄마다 작은 그림. 화면에 보이는 줄만, 가장 최근에 보인 줄부터 하나씩 그린다.
// 그린 것은 localStorage 에 두어 다음 실행에도 바로 나온다.
const THUMB = 112;
const BLANK = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
const THUMB_COLOR = 71; // 부품 목록은 회색으로
const thumbRenderer = new THREE.WebGLRenderer({ antialias: true, alpha: true, preserveDrawingBuffer: true });
thumbRenderer.setPixelRatio(1);
thumbRenderer.setSize(THUMB, THUMB, false);
thumbRenderer.toneMapping = THREE.ACESFilmicToneMapping;
const thumbScene = new THREE.Scene();
thumbScene.environment = new THREE.PMREMGenerator(thumbRenderer).fromScene(new RoomEnvironment(), 0.04).texture;
const thumbCamera = new THREE.PerspectiveCamera(30, 1, 1, 10000);
const thumbDir = new THREE.Vector3(0.9, 0.75, 1.1).normalize();

const thumbUrls = new Map();   // "id|color" → dataURL ("" = 그릴 수 없음)
const thumbWanted = [];        // 그려 달라는 줄(마지막 것부터)
const onScreen = new Set();
let thumbBusy = false;

const thumbKey = (id, color) => `${id.toLowerCase()}|${color}`;
const thumbImg = (id, color) => `<img class="thumb" src="${BLANK}" alt="" data-thumb="${esc(thumbKey(id, color))}" data-id="${esc(id)}" data-color="${color}" />`;

const thumbObserver = new IntersectionObserver((entries) => {
  for (const e of entries) {
    if (e.isIntersecting) { onScreen.add(e.target); requestThumb(e.target); }
    else onScreen.delete(e.target);
  }
});

// 목록을 다시 그린 뒤 부른다.
function observeThumbs(root) {
  if (library !== "ready") return;
  root.querySelectorAll("img.thumb").forEach((img) => {
    const url = thumbUrls.get(img.dataset.thumb);
    if (url !== undefined) setThumb(img, url);
    else thumbObserver.observe(img);
  });
}

function setThumb(img, url) {
  thumbObserver.unobserve(img);
  onScreen.delete(img);
  if (url) img.src = url;
  else img.classList.add("none");
}

function requestThumb(img) {
  const key = img.dataset.thumb;
  if (!thumbUrls.has(key)) {
    const stored = localStorage.getItem("thumb1:" + key);
    if (stored !== null) thumbUrls.set(key, stored);
  }
  if (thumbUrls.has(key)) return setThumb(img, thumbUrls.get(key));
  thumbWanted.push(img);
  pumpThumbs();
}

async function pumpThumbs() {
  if (thumbBusy) return;
  thumbBusy = true;
  while (thumbWanted.length) {
    const img = thumbWanted.pop();
    if (!img.isConnected || !onScreen.has(img)) continue; // 그새 지나간 줄
    const key = img.dataset.thumb;
    if (!thumbUrls.has(key)) {
      let url = "";
      try { url = await renderThumb(img.dataset.id, +img.dataset.color); } catch { /* 빈 그림 */ }
      thumbUrls.set(key, url);
      try { localStorage.setItem("thumb1:" + key, url); } catch { /* 저장 공간이 차면 이번 실행에만 */ }
    }
    document.querySelectorAll(`img.thumb[data-thumb="${CSS.escape(key)}"]`).forEach((i) => setThumb(i, thumbUrls.get(key)));
  }
  thumbBusy = false;
}

async function renderThumb(id, color) {
  await ensureMaterials();
  const group = await parseLdraw(`1 ${color} 0 0 0 1 0 0 0 1 0 0 0 1 ${partFile(id)}\n`);
  group.rotation.x = Math.PI;
  group.updateMatrixWorld(true);
  const box = new THREE.Box3().setFromObject(group);
  if (box.isEmpty()) return "";
  const center = box.getCenter(new THREE.Vector3());
  const radius = Math.max(box.getSize(new THREE.Vector3()).length() / 2, 1);
  const dist = radius / Math.sin(THREE.MathUtils.degToRad(thumbCamera.fov / 2)) * 1.02;
  thumbCamera.position.copy(center).addScaledVector(thumbDir, dist);
  thumbCamera.near = dist / 50;
  thumbCamera.far = dist * 4;
  thumbCamera.updateProjectionMatrix();
  thumbCamera.lookAt(center);
  thumbScene.add(group);
  thumbRenderer.render(thumbScene, thumbCamera);
  const url = thumbRenderer.domElement.toDataURL("image/webp", 0.85);
  thumbScene.remove(group);
  group.traverse((o) => o.geometry?.dispose());
  return url;
}

// ───────────────────────── 부품 정보(이름, 크기)

const partFile = (id) => `${id.toLowerCase().replace(/\.dat$/, "")}.dat`;

function getPartInfo(id) {
  const key = id.toLowerCase();
  if (!partInfo.has(key)) partInfo.set(key, fetchPartInfo(key));
  return partInfo.get(key);
}

let infoQueue = Promise.resolve();
async function fetchPartInfo(id) {
  const res = await fetch(`/ldraw/parts/${partFile(id)}`);
  if (!res.ok) return { missing: true };
  const text = await res.text();
  const first = text.split(/\r?\n/)[0] || "";
  const description = first.replace(/^0\s+/, "").replace(/\s+/g, " ").trim();
  // 번호가 바뀐 부품: "0 ~Moved to 6141". 새 번호의 정보를 쓴다.
  const moved = description.match(/^~Moved to\s+(\S+)/i);
  if (moved) return { ...(await getPartInfo(moved[1].replace(/\.dat$/i, ""))), movedTo: moved[1].replace(/\.dat$/i, "") };
  // 크기는 실제로 부품을 읽어 잰다. 한 번에 하나씩(로더 캐시를 같이 쓴다).
  const measured = infoQueue.then(async () => {
    try {
      await ensureMaterials();
      const g = await parseLdraw(`1 16 0 0 0 1 0 0 0 1 0 0 0 1 ${partFile(id)}\n`);
      const box = new THREE.Box3().setFromObject(g);
      g.traverse((o) => o.geometry?.dispose());
      const r = (v) => Math.round(v * 10) / 10;
      return box.isEmpty() ? {} : { min: [r(box.min.x), r(box.min.y), r(box.min.z)], max: [r(box.max.x), r(box.max.y), r(box.max.z)] };
    } catch {
      return {};
    }
  });
  infoQueue = measured;
  return { description, ...(await measured) };
}

// ───────────────────────── 부품 목록

const itemKey = (it) => `${it.part.toLowerCase()}|${it.color}`;
const groupById = (id) => groups.find((g) => g.id === id) || null;

// 그룹에 든 부품 중 아직 가진 것만(지운 부품은 빠진다).
function groupItems(g) {
  const keys = new Set(g.keys);
  return inventory.filter((it) => keys.has(itemKey(it)));
}

// 추천·설계에 넘길 부품: 그룹을 골랐으면 그 그룹 것만.
const activeItems = () => (groupById(activeGroup) ? groupItems(groupById(activeGroup)) : inventory);

function saveGroups() {
  post({ type: "save-groups", groups });
}

function renderGroups() {
  const g = groupById(activeGroup);
  if (!g) activeGroup = "";
  const sel = $("grpSel");
  sel.innerHTML = `<option value="">전체 부품</option>` + groups.map((x) => {
    const n = groupItems(x).length;
    return `<option value="${esc(x.id)}">${esc(x.name)} (${n}종)</option>`;
  }).join("");
  sel.value = activeGroup;
  $("grpMake").hidden = !!g || picked.size === 0;
  $("grpMake").textContent = `체크한 ${picked.size}종으로 그룹 만들기`;
  $("grpClear").hidden = !!g || picked.size === 0;
  $("grpAll").hidden = !!g || !inventory.length || picked.size > 0;
  $("grpEdit").hidden = !g;
  if (g && document.activeElement !== $("grpName")) $("grpName").value = g.name;
  if (g || picked.size === 0) $("grpNew").hidden = true;

  // 추천 칸에 지금 어떤 부품으로 하는지 보여 준다.
  const note = $("grpNote");
  if (g) {
    const items = groupItems(g);
    note.innerHTML = `🧩 그룹 <b>${esc(g.name)}</b>의 부품만 써요 · ${items.length}종 ${items.reduce((s, i) => s + i.qty, 0)}개`;
    note.hidden = false;
  } else note.hidden = true;
}

$("grpSel").addEventListener("change", () => {
  activeGroup = $("grpSel").value;
  picked.clear();
  renderInventory();
});
$("grpAll").addEventListener("click", () => {
  for (const it of inventory) picked.add(itemKey(it));
  renderInventory();
});
$("grpClear").addEventListener("click", () => { picked.clear(); renderInventory(); });
$("grpMake").addEventListener("click", () => {
  $("grpNew").hidden = false;
  $("grpNewName").value = `그룹 ${groups.length + 1}`;
  $("grpNewName").select();
  $("grpNewName").focus();
});
function makeGroup() {
  const name = $("grpNewName").value.trim();
  if (!name || !picked.size) return;
  const g = { id: Date.now().toString(36), name, keys: [...picked] };
  groups.push(g);
  picked.clear();
  activeGroup = g.id;
  saveGroups();
  renderInventory();
}
$("grpNewOk").addEventListener("click", makeGroup);
$("grpNewName").addEventListener("keydown", (e) => {
  if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); makeGroup(); }
  else if (e.key === "Escape") { $("grpNew").hidden = true; }
});
$("grpName").addEventListener("change", () => {
  const g = groupById(activeGroup);
  const name = $("grpName").value.trim();
  if (!g || !name) return renderGroups();
  g.name = name;
  saveGroups();
  renderGroups();
});
$("grpName").addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.isComposing) $("grpName").blur(); });
$("grpDel").addEventListener("click", () => {
  const g = groupById(activeGroup);
  if (!g) return;
  // 확인 창 대신 두 번 누르게 한다.
  if ($("grpDel").dataset.armed !== "1") {
    $("grpDel").dataset.armed = "1";
    $("grpDel").textContent = "정말 지우기";
    setTimeout(() => { $("grpDel").dataset.armed = ""; $("grpDel").textContent = "그룹 지우기"; }, 2500);
    return;
  }
  $("grpDel").dataset.armed = "";
  $("grpDel").textContent = "그룹 지우기";
  groups = groups.filter((x) => x !== g);
  activeGroup = "";
  saveGroups();
  renderInventory();
});

function saveInventory() {
  post({ type: "save-inventory", items: inventory });
}

function addItem(part, color, qty) {
  part = part.trim().replace(/\.dat$/i, "");
  const existing = inventory.find((i) => i.part.toLowerCase() === part.toLowerCase() && i.color === color);
  if (existing) existing.qty += qty;
  else inventory.push({ part, color, qty });
}

async function renderInventory() {
  // 부품 목록의 ✓(가진 부품) 표시를 맞춘다.
  if (catalogState === "ready") {
    const owned = new Set(inventory.map((i) => i.part.toLowerCase()));
    $("catList").querySelectorAll(".cat").forEach((el) => el.classList.toggle("have", owned.has(el.dataset.id.toLowerCase())));
  }
  renderGroups();
  const total = inventory.reduce((s, i) => s + i.qty, 0);
  $("invTotal").textContent = inventory.length ? `${inventory.length}종 · ${total}개` : "";
  const list = $("invList");
  if (!inventory.length) {
    list.innerHTML = `<div id="invEmpty">위 목록에서 부품을 고르고 색·개수를 정해 추가하세요.<br/>번호를 알면 번호 칸에 바로 써도 돼요.</div>`;
    return;
  }
  const g = groupById(activeGroup);
  const inGroup = g ? new Set(g.keys) : null;
  list.innerHTML = inventory.map((it, i) => {
    const on = inGroup ? inGroup.has(itemKey(it)) : picked.has(itemKey(it));
    return `
    <div class="item ${i === selectedPart ? "sel" : ""} ${inGroup && !on ? "out" : ""}" data-i="${i}">
      <input type="checkbox" data-chk="${i}" ${on ? "checked" : ""} title="${g ? "이 그룹에 넣기/빼기" : "골라서 그룹 만들기"}" />
      ${library === "ready" ? thumbImg(it.part, it.color) : ""}
      <span class="swatch" style="background:${colorHex(it.color)}"></span>
      <div class="name"><b>${esc(it.part)}</b> <span class="muted">${esc(colorName(it.color))}</span> <span class="left" data-left="${i}" hidden></span><div data-desc="${i}">…</div></div>
      <input type="number" min="0" value="${it.qty}" data-qty="${i}" title="개수 (0이면 지움)" />
      <button class="link" data-del="${i}" title="지우기">✕</button>
    </div>`;
  }).join("");
  updateLeft();
  if (library !== "ready") {
    list.querySelectorAll("[data-desc]").forEach((el) => (el.textContent = ""));
    return;
  }
  observeThumbs(list);
  for (const [i, it] of inventory.entries()) {
    getPartInfo(it.part).then((info) => {
      if (info.movedTo && inventory[i] === it) {
        // 옛 번호는 새 번호로 바꿔 둔다(같은 번호·색이 이미 있으면 합친다).
        inventory.splice(i, 1);
        const oldKey = itemKey(it);
        addItem(info.movedTo, it.color, it.qty);
        const newKey = itemKey({ part: info.movedTo, color: it.color });
        for (const g of groups) if (g.keys.includes(oldKey)) g.keys = [...new Set(g.keys.map((k) => (k === oldKey ? newKey : k)))];
        if (picked.delete(oldKey)) picked.add(newKey);
        saveGroups();
        saveInventory();
        renderInventory();
        return;
      }
      const el = list.querySelector(`[data-desc="${i}"]`);
      if (!el) return;
      el.textContent = info.missing ? "LDraw 라이브러리에 없는 번호" : info.description;
      el.classList.toggle("bad", !!info.missing);
    });
  }
}

$("invList").addEventListener("click", (e) => {
  const del = e.target.closest("[data-del]");
  if (del) {
    inventory.splice(+del.dataset.del, 1);
    selectedPart = -1;
    saveInventory();
    renderInventory();
    return;
  }
  if (e.target.matches("input")) return;
  const row = e.target.closest(".item");
  if (row) previewPart(+row.dataset.i);
});

// ── 내 부품 줄 오른쪽 단추 메뉴
function closeInvMenu() { $("invMenu").hidden = true; }

$("invList").addEventListener("contextmenu", (e) => {
  const row = e.target.closest(".item");
  if (!row) return;
  e.preventDefault();
  const i = +row.dataset.i;
  const menu = $("invMenu");
  menu.dataset.i = i;
  menu.hidden = false;
  const w = menu.offsetWidth, h = menu.offsetHeight;
  menu.style.left = Math.min(e.clientX, innerWidth - w - 4) + "px";
  menu.style.top = Math.min(e.clientY, innerHeight - h - 4) + "px";
});

$("invMenu").addEventListener("click", (e) => {
  const act = e.target.closest("[data-act]")?.dataset.act;
  if (!act) return;
  const i = +$("invMenu").dataset.i;
  const it = inventory[i];
  closeInvMenu();
  if (!it) return;
  if (act === "color") {
    // 같은 부품을 다른 색으로: 번호를 채우고 색 칸을 비운 채 색 목록을 연다.
    $("colorIn").value = "";
    updateColorSwatch();
    $("qtyIn").value = 1;
    selectCatalogPart(it.part);
    $("partDesc").classList.remove("bad");
    $("partDesc").textContent = `${it.part} 를 다른 색으로 · 색을 고르고 Enter`;
    $("colorIn").focus();
    openColorPop(true);
  } else if (act === "view") {
    previewPart(i);
  } else if (act === "del") {
    inventory.splice(i, 1);
    selectedPart = -1;
    saveInventory();
    renderInventory();
  }
});
document.addEventListener("mousedown", (e) => { if (!e.target.closest("#invMenu")) closeInvMenu(); });
document.addEventListener("keydown", (e) => { if (e.key === "Escape") closeInvMenu(); });
window.addEventListener("blur", closeInvMenu);
$("invList").addEventListener("scroll", closeInvMenu);

$("invList").addEventListener("change", (e) => {
  const chk = e.target.closest("[data-chk]");
  if (chk) {
    const it = inventory[+chk.dataset.chk];
    if (!it) return;
    const key = itemKey(it);
    const g = groupById(activeGroup);
    if (g) {
      g.keys = chk.checked ? [...new Set([...g.keys, key])] : g.keys.filter((k) => k !== key);
      saveGroups();
    } else if (chk.checked) picked.add(key);
    else picked.delete(key);
    renderInventory();
    return;
  }
  const q = e.target.closest("[data-qty]");
  if (!q) return;
  const i = +q.dataset.qty;
  const qty = Math.max(0, parseInt(q.value, 10) || 0);
  if (qty === 0) inventory.splice(i, 1);
  else inventory[i].qty = qty;
  saveInventory();
  renderInventory();
});

async function previewPart(i) {
  const it = inventory[i];
  if (!it) return;
  selectedPart = i;
  renderInventory();
  previewPartId(it.part, it.color);
}

// 부품 하나를 3D 뷰어에 그린다.
let previewToken = 0;
async function previewPartId(id, color) {
  if (library !== "ready") return;
  if (build) return hold(id, color); // 조립 중에는 보기 대신 손에 든다
  current = null;
  renderOut();
  // 빨리 여러 번 누르면 마지막에 누른 것만 그린다.
  const token = ++previewToken;
  try {
    await ensureMaterials();
    const info = await getPartInfo(id);
    if (token !== previewToken) return;
    if (info.missing) {
      viewMessage(`<b>${esc(id)}</b> 는 LDraw 라이브러리에 없는 번호예요.`);
      return;
    }
    const group = await parseLdraw(`1 ${color} 0 0 0 1 0 0 0 1 0 0 0 1 ${partFile(id)}\n`);
    if (token !== previewToken) return;
    viewMessage("");
    showGroup(group, `${id} · ${info.description} · ${colorName(color)}`);
  } catch (err) {
    viewMessage(`부품을 그리지 못했어요: ${esc(err.message || err)}`);
  }
}

// 추가 칸: 번호를 치면 이름을 바로 보여 준다.
let descTimer = 0;
$("partIn").addEventListener("input", () => {
  clearTimeout(descTimer);
  const id = $("partIn").value.trim();
  const out = $("partDesc");
  out.classList.remove("bad");
  out.textContent = "";
  if (!id || library !== "ready") return;
  descTimer = setTimeout(async () => {
    const info = await getPartInfo(id);
    if ($("partIn").value.trim() !== id) return;
    out.textContent = info.missing ? "LDraw 라이브러리에 없는 번호예요"
      : info.movedTo ? `${info.description} (새 번호 ${info.movedTo}로 넣어요)` : info.description;
    out.classList.toggle("bad", !!info.missing);
  }, 250);
});

$("addForm").addEventListener("submit", (e) => {
  e.preventDefault();
  const part = $("partIn").value.trim();
  const color = resolveColor($("colorIn").value);
  const qty = parseInt($("qtyIn").value, 10) || 0;
  const out = $("partDesc");
  if (!part) return $("partIn").focus();
  if (color === null) {
    out.textContent = "색을 알아듣지 못했어요 (예: Red, 빨강, 4)";
    out.classList.add("bad");
    return $("colorIn").focus();
  }
  if (qty <= 0) return $("qtyIn").focus();
  addItem(part, color, qty);
  saveInventory();
  renderInventory();
  out.classList.remove("bad");
  out.textContent = `추가했어요: ${part} ${colorName(color)} ${qty}개`;
  $("qtyIn").value = 1;
  // 목록에서 고른 부품이면 목록으로, 아니면 번호 칸으로 돌아간다.
  if (part === catSelected) $("catSearch").focus();
  else { $("partIn").value = ""; $("partIn").focus(); }
});

// 추가 단추가 없으므로 번호·개수 칸의 Enter 로 넣는다(색 칸은 목록이 닫혀 있을 때).
for (const id of ["partIn", "qtyIn"]) {
  $(id).addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); $("addForm").requestSubmit(); }
  });
}

// 여러 줄: "3001 Red 4", "3001, 빨강, 4", "3001 Light Bluish Grey 4" 모두 받는다.
$("bulkBtn").addEventListener("click", () => {
  const lines = $("bulkIn").value.split(/\r?\n/).map((l) => l.trim()).filter(Boolean);
  const bad = [];
  let added = 0;
  for (const line of lines) {
    const parts = line.split(/[\s,\t]+/).filter(Boolean);
    if (parts.length < 2) { bad.push(line); continue; }
    const part = parts[0];
    let qty = 1, colorWords = parts.slice(1);
    if (/^\d+$/.test(parts.at(-1)) && parts.length >= 3) {
      qty = +parts.at(-1);
      colorWords = parts.slice(1, -1);
    }
    const color = resolveColor(colorWords.join(" "));
    if (color === null || qty <= 0) { bad.push(line); continue; }
    addItem(part, color, qty);
    added++;
  }
  saveInventory();
  renderInventory();
  $("bulkMsg").textContent = `${added}줄 넣음` + (bad.length ? `\n알아듣지 못한 줄:\n${bad.join("\n")}` : "");
  if (!bad.length) $("bulkIn").value = "";
});

$("exportBtn").addEventListener("click", async () => {
  const text = inventory.map((i) => `${i.part} ${colorName(i.color)} ${i.qty}`).join("\n");
  await navigator.clipboard.writeText(text);
  $("bulkMsg").textContent = `${inventory.length}줄을 클립보드에 복사했어요`;
});

// ── 휴대폰과 주고받기: 켜 두면 같은 Wi-Fi의 키즈 한글이 설계를 받아 가고, 부품 목록을 보내온다(호스트가 작은 서버를 연다).
let phoneOn = false;
let phoneInbox = null;   // 휴대폰이 보낸 목록 {from, items} — 더할지 바꿀지 고를 때까지
let phoneState = {};
$("phoneBtn").addEventListener("click", () => post({ type: "phone", on: !phoneOn }));

function renderPhone(msg = phoneState) {
  phoneState = msg;
  phoneOn = !!msg.on;
  const btn = $("phoneBtn"), box = $("phoneMsg");
  btn.classList.toggle("on", phoneOn);
  btn.textContent = phoneOn ? "📱 연결됨 (끄기)" : "📱 휴대폰 연결";
  box.classList.toggle("err", !!msg.error);
  if (msg.error) {
    box.hidden = false;
    box.textContent = `휴대폰 연결을 켜지 못했어요: ${msg.error}`;
    return;
  }
  box.hidden = !phoneOn && !phoneInbox;
  let html = "";
  if (phoneOn) {
    const addrs = (msg.addresses || []).map((a) => `<b>${esc(a)}</b>`).join(" 또는 ") || "(이 컴퓨터 주소를 찾지 못했어요)";
    html =
      `키즈 한글 → 내 레고에서\n · 🏗 도면 → <b>💻 컴퓨터에서 받기</b>: 여기 설계를 받아 가요\n · 목록 → <b>💻 컴퓨터로 보내기</b>: 그 목록을 내 부품으로 보내요\n · 목록 → <b>✨ Claude에게 부탁하기</b>: 그 목록의 부품으로 추천·설계를 부탁해요(여기 로그인된 Claude를 써요)\n` +
      `같은 Wi-Fi면 저절로 찾아요. 못 찾으면 주소 ${addrs} 를 적으세요.` +
      (msg.sent ? `\n✅ 휴대폰이 「${esc(msg.sent)}」 설계를 받아 갔어요.` : "");
  }
  if (phoneInbox) {
    const total = phoneInbox.items.reduce((s, i) => s + i.qty, 0);
    html += `${html ? "\n\n" : ""}📥 휴대폰에서 「${esc(phoneInbox.from)}」 ${phoneInbox.items.length}가지 · ${total}개가 왔어요.\n` +
      `<button data-inbox="add">내 부품에 더하기</button> <button data-inbox="replace">내 부품을 이걸로 바꾸기</button> <button data-inbox="drop" class="link">버리기</button>`;
  }
  box.innerHTML = html;
}

$("phoneMsg").addEventListener("click", (e) => {
  const action = e.target.closest("[data-inbox]")?.dataset.inbox;
  if (!action || !phoneInbox) return;
  if (action !== "drop") {
    if (action === "replace") inventory = [];
    let unknown = 0;
    for (const it of phoneInbox.items) {
      // 키즈 한글의 색은 한글 이름(빨강, 하늘…). 색을 모르는 부품은 회색으로 넣는다.
      let color = resolveColor(it.color);
      if (color === null) { color = 71; unknown++; }
      addItem(it.part, color, it.qty);
    }
    saveInventory();
    renderInventory();
    $("bulkMsg").textContent = `휴대폰에서 ${phoneInbox.items.length}줄 ${action === "replace" ? "으로 바꿨어요" : "더했어요"}` + (unknown ? ` (색 모르는 ${unknown}줄은 회색)` : "");
  }
  phoneInbox = null;
  renderPhone();
});

// 휴대폰이 설계를 달라고 하면 호스트가 부탁한다: 「휴대폰용 도면 저장」과 같은 .mpd 를 만들어 돌려준다.
async function packForPhone({ requestId, id }) {
  try {
    const d = designs.find((x) => x.id === id);
    if (!d || library !== "ready") throw new Error("no design or library");
    const { text } = await packDesign(d);
    post({ type: "packed", requestId, content: text });
  } catch (err) {
    post({ type: "packed", requestId, content: null, error: String(err?.message || err) });
  }
}

// 휴대폰이 Claude 에게 추천·설계를 부탁했다. 내 부품은 건드리지 않고, 보내온 목록의 부품으로만 부탁한다.
function askFromPhone(msg) {
  const fail = (error) => post({ type: "phone-asked", id: msg.id, error });
  if (busy) return fail("컴퓨터의 Claude가 다른 일을 하는 중이에요. 조금 뒤에 다시 부탁해 주세요.");
  if (library !== "ready") return fail("컴퓨터의 「레고 추천」에서 부품 라이브러리를 먼저 내려받아 주세요.");
  const parts = [];
  for (const it of msg.items || []) {
    const part = String(it.part).trim().toLowerCase().replace(/\.dat$/, "");
    const color = resolveColor(it.color) ?? 71; // 색을 모르면 회색
    const same = parts.find((p) => p.part === part && p.color === color);
    if (same) same.qty += it.qty;
    else parts.push({ part, color, qty: it.qty });
  }
  ask(msg.kind, { title: msg.title, request: msg.request, phone: { id: msg.id, from: msg.from, parts } });
}

function cancelFromPhone(id) {
  if (busy?.phone?.id !== id) return;
  busy.cancelled = true; // 아직 호스트에 넘기기 전이면 ask 가 보고 멈춘다.
  post({ type: "cancel" });
}

// ───────────────────────── 부품 목록(카탈로그)

let catalog = [];            // [{id, name, category, decorated, key}]
let catalogState = "none";   // none | loading | ready | error
let catSelected = "";        // 고른 부품 번호
const CAT_LIMIT = 300;
const COMMON = ["Brick", "Plate", "Slope", "Tile", "Wedge", "Round", "Cylinder", "Cone", "Dish", "Arch", "Bracket", "Hinge", "Window", "Door", "Panel", "Fence", "Wheel", "Tyre", "Plant", "Bar"];

// "Brick 2 x 4" 와 "2x4" 가 서로 찾아지게 숫자 사이 x 의 공백을 없앤다.
const searchKey = (s) => String(s).toLowerCase().replace(/(\d)\s*x\s*(?=\d)/g, "$1x");
const naturalId = (a, b) => a.localeCompare(b, undefined, { numeric: true });

async function loadCatalog() {
  try {
    const list = await (await fetch("/lego-api/parts.json")).json();
    catalog = list.map((p) => ({ ...p, key: searchKey(`${p.id} ${p.name} ${p.category}`) })).sort((a, b) => naturalId(a.id, b.id));
    const counts = new Map();
    for (const p of catalog) if (!p.decorated) counts.set(p.category, (counts.get(p.category) || 0) + 1);
    const cats = [...counts.entries()].sort((a, b) => b[1] - a[1]);
    $("catCat").innerHTML = `<option value="*common">자주 쓰는 부품</option><option value="*all">전체</option>`
      + cats.map(([c, n]) => `<option value="${esc(c)}">${esc(c)} (${n})</option>`).join("");
    catalogState = "ready";
  } catch (err) {
    catalogState = "error";
    $("catList").innerHTML = `<div id="catEmpty" class="err">부품 목록을 읽지 못했어요: ${esc(err.message || err)}</div>`;
    return;
  }
  renderCatalog();
}

function renderCatalog() {
  const list = $("catList");
  if (catalogState !== "ready") {
    list.innerHTML = `<div id="catEmpty">${library === "ready" ? "부품 목록을 만드는 중…" : "부품 라이브러리를 내려받으면 목록이 나와요."}</div>`;
    $("catCount").textContent = "";
    return;
  }
  const cat = $("catCat").value;
  const deco = $("catDeco").checked;
  const words = searchKey($("catSearch").value).split(/\s+/).filter(Boolean);
  const commonRank = (c) => { const i = COMMON.indexOf(c); return i < 0 ? 99 : i; };

  let hits = catalog.filter((p) =>
    (deco || !p.decorated)
    // 검색어가 있으면 분류와 상관없이 찾는다.
    && (words.length ? true : cat === "*all" || (cat === "*common" ? commonRank(p.category) < 99 : p.category === cat))
    && words.every((w) => p.key.includes(w)));

  if (words.length) {
    // 번호가 같은 것 > 번호로 시작 > 이름이 검색어로 시작 > 자주 쓰는 분류 > 짧은 이름. 듀플로·Mursten 등은 직접 찾을 때만 위로.
    const q = words.join(" ");
    const special = /duplo|primo|mursten|quatro|fabuland|znap|constraction/;
    const wantSpecial = special.test(q);
    const score = (p) => {
      const id = p.id.toLowerCase(), name = searchKey(p.name);
      return (id === q ? 0 : id.startsWith(q) ? 1 : name.startsWith(q) ? 2 : 3) + (!wantSpecial && special.test(name) ? 10 : 0);
    };
    hits.sort((a, b) => score(a) - score(b) || commonRank(a.category) - commonRank(b.category)
      || a.name.length - b.name.length || naturalId(a.id, b.id));
  } else {
    // 분류 안에서는 이름순(Brick 1 x 1, 1 x 2, …)이 찾기 쉽다.
    hits.sort((a, b) => commonRank(a.category) - commonRank(b.category) || naturalId(a.name, b.name) || naturalId(a.id, b.id));
  }

  $("catCount").textContent = `${hits.length.toLocaleString()}개`;
  const owned = new Set(inventory.map((i) => i.part.toLowerCase()));
  list.innerHTML = hits.slice(0, CAT_LIMIT).map((p) => `
    <div class="cat ${p.id === catSelected ? "sel" : ""} ${owned.has(p.id.toLowerCase()) ? "have" : ""}" data-id="${esc(p.id)}" title="${esc(p.name)} — 누르면 3D로 보기, 두 번 누르면 내 부품에 추가">
      ${thumbImg(p.id, THUMB_COLOR)}
      <div class="nm"><b>${esc(p.id)}</b> <small>${esc(p.category)}</small><span>${esc(p.name)}</span></div>
      <button data-add="${esc(p.id)}" title="고른 색·개수로 내 부품에 추가">＋</button>
    </div>`).join("")
    + (hits.length > CAT_LIMIT ? `<div id="catMore">${CAT_LIMIT}개까지 보여요. 검색어로 좁혀 보세요.</div>` : "")
    + (hits.length ? "" : `<div id="catEmpty">찾는 부품이 없어요.</div>`);
  observeThumbs(list);
}

let catTimer = 0;
$("catSearch").addEventListener("input", () => { clearTimeout(catTimer); catTimer = setTimeout(renderCatalog, 120); });
$("catCat").addEventListener("change", () => { $("catSearch").value = ""; renderCatalog(); });
$("catDeco").addEventListener("change", renderCatalog);

// 지금 색 칸의 색. 비었거나 모르는 색이면 회색으로 미리 본다.
const previewColor = () => resolveColor($("colorIn").value) ?? 71;

function selectCatalogPart(id) {
  catSelected = id;
  const p = catalog.find((x) => x.id === id);
  $("partIn").value = id;
  $("partDesc").classList.remove("bad");
  $("partDesc").textContent = p ? `${p.name} · 색·개수를 고르고 Enter (또는 두 번 누르기·＋)` : "";
  $("catList").querySelectorAll(".cat").forEach((el) => el.classList.toggle("sel", el.dataset.id === id));
  selectedPart = -1;
  renderInventory();
  previewPartId(id, previewColor());
}

function addFromCatalog(id) {
  selectCatalogPart(id);
  $("addForm").requestSubmit();
}

$("catList").addEventListener("click", (e) => {
  const add = e.target.closest("[data-add]");
  if (add) return addFromCatalog(add.dataset.add);
  const row = e.target.closest(".cat");
  if (row) selectCatalogPart(row.dataset.id);
});
$("catList").addEventListener("dblclick", (e) => {
  const row = e.target.closest(".cat");
  if (row && !e.target.closest("[data-add]")) addFromCatalog(row.dataset.id);
});

// ── 키보드: 목록에서 ↑/↓ 로 줄 고르기, Home/End/PageUp/PageDown, Enter 로 추가.
// 줄을 빨리 넘길 때는 3D 미리 보기를 조금 늦춰 마지막 줄만 그린다.
function moveSelection(listEl, rowSel, currentEl, key) {
  const rows = [...listEl.querySelectorAll(rowSel)];
  if (!rows.length) return null;
  const i = currentEl ? rows.indexOf(currentEl) : -1;
  const page = Math.max(1, Math.floor(listEl.clientHeight / (rows[0].offsetHeight || 28)) - 1);
  const next = {
    ArrowDown: i < 0 ? 0 : i + 1, ArrowUp: i < 0 ? 0 : i - 1,
    PageDown: i + page, PageUp: i - page, Home: 0, End: rows.length - 1,
  }[key];
  const row = rows[Math.min(rows.length - 1, Math.max(0, next))];
  row.scrollIntoView({ block: "nearest" });
  return row;
}

const NAV_KEYS = ["ArrowDown", "ArrowUp", "PageDown", "PageUp", "Home", "End"];
let navTimer = 0;
const later = (fn) => { clearTimeout(navTimer); navTimer = setTimeout(fn, 120); };

$("catList").tabIndex = 0;
$("catList").addEventListener("keydown", (e) => {
  if (NAV_KEYS.includes(e.key)) {
    e.preventDefault();
    if (e.key === "ArrowUp" && $("catList").querySelector(".cat")?.classList.contains("sel")) return $("catSearch").focus();
    const row = moveSelection($("catList"), ".cat", $("catList").querySelector(".cat.sel"), e.key);
    if (!row) return;
    // 줄 표시는 바로, 미리 보기는 잠깐 뒤에.
    catSelected = row.dataset.id;
    $("catList").querySelectorAll(".cat").forEach((el) => el.classList.toggle("sel", el === row));
    later(() => selectCatalogPart(row.dataset.id));
  } else if (e.key === "Enter" && catSelected) {
    e.preventDefault();
    clearTimeout(navTimer);
    addFromCatalog(catSelected);
  }
});

// 검색 칸: ↓ 는 목록으로(첫 줄 고르기), Enter 는 맨 위 부품을 고르고 색 칸으로.
$("catSearch").addEventListener("keydown", (e) => {
  if (e.key === "ArrowDown") {
    e.preventDefault();
    renderCatalog();
    const first = $("catList").querySelector(".cat");
    if (!first) return;
    $("catList").focus();
    selectCatalogPart(first.dataset.id);
    first.scrollIntoView({ block: "nearest" });
  } else if (e.key === "Enter") {
    e.preventDefault();
    renderCatalog();
    const first = $("catList").querySelector(".cat");
    if (first) { selectCatalogPart(first.dataset.id); $("colorIn").focus(); }
  }
});

// 목록을 마우스로 눌러도 키보드로 이어서 움직일 수 있게 초점을 준다.
$("catList").addEventListener("mousedown", (e) => { if (!e.target.closest("button")) setTimeout(() => $("catList").focus()); });

// 내 부품 목록도 ↑/↓ 로 고른다. Delete 는 지우기.
$("invList").tabIndex = 0;
$("invList").addEventListener("keydown", (e) => {
  if (e.target.matches("input")) return;
  if (e.key === " " && selectedPart >= 0) {
    // 스페이스: 고른 줄 체크(그룹 넣기/빼기)
    e.preventDefault();
    const chk = $("invList").querySelector(`[data-chk="${selectedPart}"]`);
    if (chk) { chk.checked = !chk.checked; chk.dispatchEvent(new Event("change", { bubbles: true })); }
    setTimeout(() => $("invList").focus());
    return;
  }
  if (NAV_KEYS.includes(e.key)) {
    e.preventDefault();
    const row = moveSelection($("invList"), ".item", $("invList").querySelector(".item.sel"), e.key);
    if (!row) return;
    selectedPart = +row.dataset.i;
    $("invList").querySelectorAll(".item").forEach((el) => el.classList.toggle("sel", el === row));
    later(() => previewPart(+row.dataset.i));
  } else if (e.key === "Delete" && selectedPart >= 0) {
    e.preventDefault();
    inventory.splice(selectedPart, 1);
    selectedPart = Math.min(selectedPart, inventory.length - 1);
    saveInventory();
    renderInventory();
    if (selectedPart >= 0) previewPart(selectedPart);
  }
});
$("invList").addEventListener("mousedown", (e) => { if (!e.target.closest("button, input")) setTimeout(() => $("invList").focus()); });

// 색을 바꾸면 고른 부품을 그 색으로 다시 보여 준다.
$("colorIn").addEventListener("change", () => {
  if (catSelected && $("partIn").value.trim() === catSelected && resolveColor($("colorIn").value) !== null) previewPartId(catSelected, previewColor());
});

// ── 부품 목록은 제목을 눌러 접고 편다. 기본은 접힘, 편 상태는 기억한다.
(() => {
  const KEY = "lego.catOpen";
  const set = (open) => {
    $("inv").classList.toggle("cat-closed", !open);
    $("catFold").textContent = open ? "▾" : "▸";
    localStorage.setItem(KEY, open ? "1" : "0");
  };
  set(localStorage.getItem(KEY) === "1");
  $("catHead").addEventListener("click", () => {
    const open = $("inv").classList.contains("cat-closed");
    set(open);
    if (open) $("catSearch").focus();
  });
})();

// ── 부품 목록 / 내 부품 사이 경계를 끌어 크기를 나눈다. 부품 목록 높이를 왼쪽 칸 높이의 비율로 기억한다.
(() => {
  const split = $("split"), cat = $("catList"), column = $("inv");
  const KEY = "lego.catRatio";
  const MIN = 80;
  const apply = (ratio) => {
    // 부품 목록·내 부품 말고 나머지(제목, 검색, 추가 칸 등)가 차지하는 높이
    const fixed = column.clientHeight - cat.offsetHeight - $("invList").offsetHeight;
    const room = column.clientHeight - fixed;
    const h = Math.round(Math.min(room - MIN, Math.max(MIN, room * ratio)));
    cat.style.flex = `0 0 ${h}px`;
  };
  const saved = parseFloat(localStorage.getItem(KEY));
  if (saved > 0 && saved < 1) requestAnimationFrame(() => apply(saved));
  let ratio = saved > 0 && saved < 1 ? saved : null;
  new ResizeObserver(() => { if (ratio) apply(ratio); }).observe(column);

  split.addEventListener("pointerdown", (e) => {
    e.preventDefault();
    split.setPointerCapture(e.pointerId);
    split.classList.add("drag");
    document.body.classList.add("resizing");
    const startY = e.clientY, startH = cat.offsetHeight;
    const room = cat.offsetHeight + $("invList").offsetHeight;
    const move = (ev) => {
      const h = Math.min(room - MIN, Math.max(MIN, startH + ev.clientY - startY));
      cat.style.flex = `0 0 ${h}px`;
      ratio = h / room;
    };
    const up = () => {
      split.removeEventListener("pointermove", move);
      split.classList.remove("drag");
      document.body.classList.remove("resizing");
      if (ratio) localStorage.setItem(KEY, ratio.toFixed(4));
    };
    split.addEventListener("pointermove", move);
    split.addEventListener("pointerup", up, { once: true });
    split.addEventListener("pointercancel", up, { once: true });
  });
  split.addEventListener("dblclick", () => {
    ratio = null;
    cat.style.flex = "";
    localStorage.removeItem(KEY);
  });
})();

// ───────────────────────── 라이브러리

function renderLibrary(progress = 0, error = "") {
  const banner = $("banner");
  if (library === "ready") {
    banner.hidden = true;
    return;
  }
  banner.hidden = false;
  if (library === "downloading") {
    banner.innerHTML = `<p>LDraw 부품 라이브러리를 내려받는 중… ${Math.round(progress * 100)}%</p><div class="bar"><div style="width:${progress * 100}%"></div></div>`;
  } else {
    banner.innerHTML = `<p>3D로 그리고 부품 이름·크기를 알려면 <b>LDraw 공식 부품 라이브러리</b>(약 140MB, 한 번만)가 필요해요.</p>
      ${error ? `<p class="err">${esc(error)}</p>` : ""}
      <button class="primary" id="dlBtn">내려받기</button>`;
    $("dlBtn").addEventListener("click", () => post({ type: "download-library" }));
  }
}

async function libraryReady() {
  try {
    await loadColors();
    await ensureMaterials();
  } catch (err) {
    viewMessage(`라이브러리를 읽지 못했어요: ${esc(err.message || err)}`);
    return;
  }
  renderInventory();
  renderCatalog();
  post({ type: "catalog" });
  if (current) showDesign(current);
  else viewMessage("왼쪽 부품을 누르면 3D로 보여요.<br/>아래 <b>🧱 직접 조립</b>으로 내가 쌓거나, 오른쪽에서 Claude에게 추천·설계를 받아 보세요.");
}

// ───────────────────────── Claude 요청

async function partsForPrompt(items = activeItems()) {
  const out = [];
  for (const it of items) {
    const info = library === "ready" ? await getPartInfo(it.part) : {};
    out.push({
      part: it.part,
      color: it.color,
      colorName: colorName(it.color),
      qty: it.qty,
      description: info.missing ? "(LDraw 라이브러리에 없음)" : info.description || "",
      min: info.min || null,
      max: info.max || null,
    });
  }
  return out;
}

async function ask(kind, { title = "", request = "", design = null, problems = [], phone = null } = {}) {
  if (busy) return;
  if (!phone && !activeItems().length && kind !== "fix") {
    lastError = activeGroup ? "고른 그룹에 부품이 없어요. 체크해서 넣어 주세요." : "먼저 왼쪽에 가진 부품을 넣어 주세요.";
    renderOut();
    return;
  }
  lastError = "";
  const g = kind === "fix" || phone ? null : groupById(activeGroup);
  const job = busy = { kind, title, request, text: "", designId: design?.id ?? null, started: Date.now(),
    group: g ? { name: g.name, keys: groupItems(g).map(itemKey) } : null, phone };
  if (kind === "ideas" && !phone) ideas = [];
  renderOut();
  let parts = [];
  if (phone) {
    try {
      // 휴대폰의 번호는 Rebrickable 번호라 LDraw 에 없는 것이 있다. 그릴 수 없으니 빼고 부탁한다.
      const known = [];
      for (const it of phone.parts) if (!(await getPartInfo(it.part)).missing) known.push(it);
      phone.parts = known;
      parts = await partsForPrompt(known);
    } catch (err) {
      return onDone({ error: `부품 정보를 읽지 못했어요: ${err.message || err}` });
    }
    if (job.cancelled) return onDone({ cancelled: true });
    if (!parts.length) return onDone({ error: "컴퓨터가 아는 부품이 목록에 없어요." });
  } else if (kind !== "fix") parts = await partsForPrompt();
  post({
    type: "ask",
    kind,
    title,
    request,
    sessionId: design?.sessionId ?? "",
    parts,
    problems,
  });
}

$("ideasBtn").addEventListener("click", () => ask("ideas", { request: $("req").value }));
$("designBtn").addEventListener("click", () => ask("design", { request: $("req").value }));
$("stopBtn").addEventListener("click", () => post({ type: "cancel" }));
$("req").addEventListener("keydown", (e) => {
  if (e.key === "Enter" && e.ctrlKey) { e.preventDefault(); ask("design", { request: $("req").value }); }
});

function extractBlock(text, langs) {
  const re = /```([\w-]*)\s*\n([\s\S]*?)```/g;
  let fallback = null;
  for (const m of text.matchAll(re)) {
    if (langs.includes(m[1].toLowerCase())) return { body: m[2], rest: text.replace(m[0], "").trim() };
    fallback ??= { body: m[2], rest: text.replace(m[0], "").trim() };
  }
  // 닫는 ``` 없이 끊긴 경우
  const open = text.match(new RegExp("```(?:" + langs.join("|") + ")\\s*\\n([\\s\\S]*)$", "i"));
  if (open) return { body: open[1], rest: text.slice(0, open.index).trim() };
  return fallback;
}

function onDone(msg) {
  const job = busy;
  busy = null;
  if (!job) return renderOut();
  const tellPhone = (result) => { if (job.phone) post({ type: "phone-asked", id: job.phone.id, ...result }); };
  if (msg.cancelled) { lastError = "중지했어요."; tellPhone({ error: "그만두었어요." }); return renderOut(); }
  if (msg.error) { lastError = msg.error; tellPhone({ error: `컴퓨터의 Claude가 답하지 못했어요.\n${msg.error}` }); return renderOut(); }
  const text = msg.text || job.text;

  if (job.kind === "ideas") {
    const block = extractBlock(text, ["json"]);
    try {
      const raw = block ? block.body : text.slice(text.indexOf("["), text.lastIndexOf("]") + 1);
      const list = JSON.parse(raw).filter((i) => i && i.title);
      if (!list.length) throw new Error("빈 목록");
      // 휴대폰 목록으로 받은 추천은 내 부품과 상관없으니 휴대폰에만 보여 준다.
      if (job.phone) tellPhone({ ideas: list.map((i) => ({ title: String(i.title), description: String(i.description ?? ""), difficulty: String(i.difficulty ?? "") })) });
      else ideas = list;
    } catch {
      tellPhone({ error: "Claude의 추천을 읽지 못했어요. 다시 부탁해 주세요." });
      lastError = "추천 목록을 읽지 못했어요. 다시 해 보세요.\n\n" + text;
    }
    return renderOut();
  }

  const block = extractBlock(text, ["ldraw", "ldr"]);
  if (!block || !/^\s*1\s/m.test(block.body)) {
    lastError = "답에서 LDraw 모델을 찾지 못했어요.\n\n" + text;
    tellPhone({ error: "Claude가 도면을 그리지 못했어요. 다시 부탁해 주세요." });
    return renderOut();
  }
  const ldraw = block.body.trim() + "\n";
  const nameLine = ldraw.match(/^0\s+(?!Name:|STEP|!|BFC|Author)(.+)$/m);

  if (job.kind === "fix") {
    const d = designs.find((x) => x.id === job.designId);
    if (d) {
      d.ldraw = ldraw;
      d.explanation = block.rest || d.explanation;
      d.sessionId = msg.sessionId || d.sessionId;
      saveDesigns();
      if (build) renderOut(); // 조립 중이면 화면을 뺏지 않는다(설계 기록에서 본다)
      else showDesign(d);
      return;
    }
  }

  const design = {
    id: Date.now().toString(36),
    title: job.title || nameLine?.[1]?.trim() || job.request || "이름 없는 모델",
    request: job.request,
    explanation: block.rest,
    ldraw,
    sessionId: msg.sessionId || "",
    createdAt: new Date().toISOString(),
    ...(job.group ? { groupName: job.group.name, groupKeys: job.group.keys } : {}),
    ...(job.phone ? { phoneList: job.phone.from, phoneParts: job.phone.parts } : {}),
  };
  designs.unshift(design);
  saveDesigns();
  // 조립 중이면 화면을 뺏지 않는다. 검사를 하지 않으니 휴대폰에는 문제 수를 모른다고 알린다.
  if (build) {
    renderOut();
    tellPhone({ designId: design.id, problems: null });
    return;
  }
  // 검사까지 끝난 뒤에 알려야 문제가 몇 개인지 같이 말해 줄 수 있다.
  showDesign(design).finally(() => tellPhone({ designId: design.id, problems: current === design ? check?.problems.length ?? null : null }));
}

function saveDesigns() {
  post({ type: "save-designs", designs });
}

// ───────────────────────── 설계 보기·검사

function modelLines(ldraw) {
  const lines = [];
  ldraw.split(/\r?\n/).forEach((line, idx) => {
    const t = line.trim().split(/\s+/);
    if (t[0] !== "1" || t.length < 15) return;
    const file = t.slice(14).join(" ");
    lines.push({ no: idx + 1, color: +t[1], part: file.replace(/\\/g, "/").replace(/\.dat$/i, "").toLowerCase() });
  });
  return lines;
}

// 설계를 3D 그룹으로 읽는다. 라이브러리에 없는 부품 줄은 빼고 그린다(검사에는 남긴다).
// group 의 부품 그룹(children 중 isGroup)은 kept 와 같은 순서다.
async function loadDesign(d) {
  await ensureMaterials();
  const lines = modelLines(d.ldraw);
  const unique = [...new Set(lines.map((l) => l.part))];
  const infos = new Map(await Promise.all(unique.map(async (p) => [p, await getPartInfo(p)])));
  const missing = unique.filter((p) => infos.get(p).missing);
  const kept = lines.filter((l) => !infos.get(l.part).missing);
  const text = d.ldraw.split(/\r?\n/).filter((line, idx) => {
    const t = line.trim().split(/\s+/);
    return t[0] !== "1" || kept.some((l) => l.no === idx + 1);
  }).join("\n");
  const group = await parseLdraw(text);
  return { lines, missing, kept, group };
}

async function showDesign(d) {
  if (build) endBuild();
  previewToken++;
  current = d;
  selectedPart = -1;
  check = null;
  renderInventory();
  renderOut();
  if (library !== "ready") {
    viewMessage("3D로 보려면 왼쪽에서 부품 라이브러리를 내려받으세요.");
    return;
  }
  viewMessage("그리는 중…");
  try {
    const { lines, missing, kept, group } = await loadDesign(d);
    if (current !== d) return;
    const overlaps = findOverlaps(group, kept);
    check = buildCheck(lines, missing, overlaps);
    viewMessage(kept.length ? "" : "그릴 부품이 없어요.");
    showGroup(group, d.title);
    renderOut();
  } catch (err) {
    viewMessage(`모델을 그리지 못했어요: ${esc(err.message || err)}`);
  }
}

// 부품 상자끼리 많이 겹치면 위치를 잘못 잡은 것. 스터드(윗면 4LDU)와 맞닿은 면은 겹침으로 치지 않는다.
function findOverlaps(group, lines) {
  const parts = group.children.filter((c) => c.isGroup);
  if (parts.length !== lines.length) return [];
  group.updateMatrixWorld(true);
  const boxes = parts.map((p) => {
    const b = new THREE.Box3().setFromObject(p);
    b.min.y += 4.5; // LDraw 는 -Y 가 위: min.y 가 윗면(스터드 끝)
    b.expandByScalar(-1.5);
    return b;
  });
  const out = [];
  for (let i = 0; i < boxes.length; i++) {
    for (let j = i + 1; j < boxes.length; j++) {
      if (!boxes[i].intersectsBox(boxes[j])) continue;
      const inter = boxes[i].clone().intersect(boxes[j]).getSize(new THREE.Vector3());
      if (Math.min(inter.x, inter.y, inter.z) < 2) continue;
      out.push([lines[i], lines[j]]);
      if (out.length >= 12) return out;
    }
  }
  return out;
}

function buildCheck(lines, missing, overlaps) {
  const used = new Map();
  for (const l of lines) {
    const key = `${l.part}|${l.color}`;
    used.set(key, (used.get(key) || 0) + 1);
  }
  const have = new Map();
  // 그룹으로 만든 설계는 그 그룹 부품만 가진 것으로 본다.
  const only = current?.groupKeys ? new Set(current.groupKeys) : null;
  // 휴대폰이 부탁한 설계는 그때 보내온 부품을 가진 것으로 본다.
  for (const it of current?.phoneParts ?? inventory) {
    const key = `${it.part.toLowerCase()}|${it.color}`;
    if (only && !only.has(key)) continue;
    have.set(key, (have.get(key) || 0) + it.qty);
  }
  const rows = [...used.entries()].map(([key, n]) => {
    const [part, color] = key.split("|");
    return { part, color: +color, used: n, have: have.get(key) || 0 };
  }).sort((a, b) => (b.used > b.have) - (a.used > a.have) || a.part.localeCompare(b.part));

  const problems = [];
  for (const r of rows) {
    if (r.have === 0) problems.push(`${r.part} ${colorName(r.color)}(${r.color}): ${only ? "이 그룹에" : "가진 목록에"} 없는 부품·색인데 ${r.used}개 썼음`);
    else if (r.used > r.have) problems.push(`${r.part} ${colorName(r.color)}(${r.color}): ${r.used}개 썼지만 ${r.have}개만 있음`);
  }
  for (const p of missing) problems.push(`${p}.dat: LDraw 라이브러리에 없는 부품 번호`);
  for (const [a, b] of overlaps) problems.push(`${a.no}번째 줄(${a.part})과 ${b.no}번째 줄(${b.part})이 서로 겹침`);
  return { rows, missing, overlaps, problems, total: lines.length };
}

function renderCheck() {
  if (!check) return `<div class="check muted">검사 중…</div>`;
  const over = check.rows.filter((r) => r.used > r.have).length;
  let html = `<div class="check">`;
  html += check.problems.length
    ? `<b class="err">문제 ${check.problems.length}개</b>`
    : `<b class="good">가진 부품으로 만들 수 있어요</b>`;
  html += ` <span class="muted">· 부품 ${check.total}개</span>`;
  if (check.overlaps.length || check.missing.length) {
    html += `<ul>`;
    for (const p of check.missing) html += `<li class="bad">${esc(p)}.dat 는 라이브러리에 없어 빼고 그렸어요</li>`;
    for (const [a, b] of check.overlaps) html += `<li class="warn">${a.no}번째 줄과 ${b.no}번째 줄 부품이 겹쳐요</li>`;
    html += `</ul>`;
  }
  html += `<table>${check.rows.map((r) => `
    <tr class="${r.used > r.have ? "over" : ""}">
      <td><span class="swatch" style="background:${colorHex(r.color)}"></span></td>
      <td>${esc(r.part)} <span class="muted">${esc(colorName(r.color))}</span></td>
      <td class="n">${r.used}</td><td class="n muted">/ ${r.have}</td>
    </tr>`).join("")}</table>`;
  if (over) html += `<div class="muted" style="margin-top:4px">빨간 줄: 쓴 개수 / 가진 개수</div>`;
  return html + `</div>`;
}

// ── 휴대폰(키즈 한글)용 도면: 모델이 쓰는 부품·하위 부품·기본 도형과 색 정의를 한 파일(.mpd)에 담는다.
// 부품 라이브러리가 없는 곳에서도 이 파일 하나로 그릴 수 있다.
// 이름은 LDrawLoader 가 찾는 이름과 같아야 한다: 역슬래시 → /, 소문자, s/ 는 parts/s/, 48/ 은 p/48/.
const refName = (file) => {
  const n = file.trim().replace(/\\/g, "/").toLowerCase();
  return n.startsWith("s/") ? "parts/" + n : n.startsWith("48/") ? "p/" + n : n;
};

function referencedFiles(text) {
  const out = [];
  for (const line of text.split(/\r?\n/)) {
    const t = line.trim().split(/\s+/);
    if (t[0] === "1" && t.length >= 15) out.push(refName(t.slice(14).join(" ")));
  }
  return out;
}

async function fetchLibraryFile(name) {
  for (const dir of ["", "parts/", "p/"]) {
    const res = await fetch(`/ldraw/${dir}${name}`);
    if (res.ok) return res.text();
  }
  return null;
}

async function packDesign(d) {
  const files = new Map();
  const queue = referencedFiles(d.ldraw);
  while (queue.length) {
    const name = queue.pop();
    if (files.has(name)) continue;
    files.set(name, null);
    const text = await fetchLibraryFile(name);
    if (text === null) continue;
    files.set(name, text);
    queue.push(...referencedFiles(text));
  }
  // 모델에 쓴 색만 정의를 넣는다(부품 안의 16·24 는 물려받는 색).
  const used = new Set();
  for (const line of d.ldraw.split(/\r?\n/)) {
    const t = line.trim().split(/\s+/);
    if (t[0] === "1") used.add(+t[1]);
  }
  const config = await (await fetch("/ldraw/LDConfig.ldr")).text();
  const colourLines = config.split(/\r?\n/).filter((l) => {
    const m = l.match(/^0\s+!COLOUR\s+\S+\s+CODE\s+(\d+)/);
    return m && (used.has(+m[1]) || m[1] === "16" || m[1] === "24");
  });

  // 본 모델은 0 FILE 다음 줄부터. 하위 파일 이름은 참조와 같게(소문자, /).
  const body = d.ldraw.split(/\r?\n/).filter((l) => !/^0\s+(FILE|NOFILE)\b/.test(l.trim()));
  const head = [`0 FILE model.ldr`, ...body.slice(0, 1), ...colourLines, ...body.slice(1)];
  let out = head.join("\n").trim() + "\n0 NOFILE\n";
  for (const [name, text] of files) {
    if (text === null) continue;
    out += `0 FILE ${name}\n${text.replace(/\r/g, "").trim()}\n0 NOFILE\n`;
  }
  const missing = [...files].filter(([, t]) => t === null).map(([n]) => n);
  return { text: out, parts: files.size - missing.length, missing };
}

async function exportForPhone(d) {
  const btn = $("mpdBtn");
  if (btn) { btn.disabled = true; btn.textContent = "만드는 중…"; }
  try {
    const { text, missing } = await packDesign(d);
    post({ type: "export-model", fileName: `${d.title.replace(/[\\/:*?"<>|]/g, "_")}.mpd`, content: text });
    if (missing.length) lastError = `라이브러리에 없어 빠진 파일: ${missing.join(", ")}`;
  } finally {
    renderOut();
  }
}

function downloadLdr(d) {
  const blob = new Blob([d.ldraw], { type: "text/plain" });
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = `${d.title.replace(/[\\/:*?"<>|]/g, "_")}.ldr`;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 1000);
}

// ───────────────────────── 조립 설명서

// 설계를 단계별 그림으로 펼친 책자. 표지(완성 모습·필요한 부품) + 단계마다 한 쪽(그 단계에 넣을 부품, 그때까지의 모습).
// 모든 쪽을 같은 각도로 그려서 앞 단계와 비교하기 쉽게 하고, 앞 단계 부품은 흐리게 해 새로 넣는 부품이 눈에 띄게 한다.
const BK_W = 1400, BK_H = 990; // A4 가로 비율
let bkRenderer = null;
let booklet = null; // {design, pages:[...]}
let bkFade = true;
let bkToken = 0;

function getBookletRenderer() {
  if (bkRenderer) return bkRenderer;
  const r = new THREE.WebGLRenderer({ antialias: true, preserveDrawingBuffer: true });
  r.setPixelRatio(1);
  r.setSize(BK_W, BK_H, false);
  r.toneMapping = THREE.ACESFilmicToneMapping;
  const sc = new THREE.Scene();
  sc.background = new THREE.Color(0xffffff);
  sc.environment = new THREE.PMREMGenerator(r).fromScene(new RoomEnvironment(), 0.04).texture;
  bkRenderer = { r, scene: sc, camera: new THREE.PerspectiveCamera(30, BK_W / BK_H, 1, 20000) };
  return bkRenderer;
}

async function thumbUrl(id, color) {
  const key = thumbKey(id, color);
  if (!thumbUrls.has(key)) {
    const stored = localStorage.getItem("thumb1:" + key);
    if (stored !== null) thumbUrls.set(key, stored);
    else {
      let url = "";
      try { url = await renderThumb(id, color); } catch { /* 빈 그림 */ }
      thumbUrls.set(key, url);
      try { localStorage.setItem("thumb1:" + key, url); } catch { /* 공간이 차면 이번 실행에만 */ }
    }
  }
  return thumbUrls.get(key);
}

// 단계 표시(0 STEP)가 없으면 아래층부터 높이로 나눠 단계를 만든다.
function stepsOf(parts) {
  let steps = parts.map((p) => p.userData.buildingStep ?? 0);
  if (new Set(steps).size > 1) {
    // 앞쪽 단계 번호가 비어 있을 수 있어 0,1,2… 로 다시 매긴다.
    const order = [...new Set(steps)].sort((a, b) => a - b);
    return steps.map((s) => order.indexOf(s));
  }
  // LDraw 는 -Y 가 위: 바닥(max.y)이 큰 것이 아래층.
  const bottoms = parts.map((p) => Math.round(new THREE.Box3().setFromObject(p).max.y / 4) * 4);
  const levels = [...new Set(bottoms)].sort((a, b) => b - a);
  return bottoms.map((b) => levels.indexOf(b));
}

const fadedCache = new Map();
function fadedMaterial(m) {
  if (Array.isArray(m)) return m.map(fadedMaterial);
  if (!fadedCache.has(m)) {
    const f = m.clone();
    if (f.color) f.color = f.color.clone().lerp(new THREE.Color(0xffffff), f.isLineBasicMaterial ? 0.55 : 0.62);
    if (f.emissive) f.emissive = f.emissive.clone().multiplyScalar(0.3);
    fadedCache.set(m, f);
  }
  return fadedCache.get(m);
}

function setFaded(part, faded) {
  part.traverse((o) => {
    if (!o.isMesh && !o.isLineSegments) return;
    o.userData.__mat ??= o.material;
    // 면과 외곽선은 옅게. 곡면의 윤곽선(조건부 선, 색 속성이 없음)은 빼서 흐린 부품이 덜 어지럽게.
    const conditional = o.isLineSegments && !o.userData.__mat.color;
    o.material = faded && !conditional ? fadedMaterial(o.userData.__mat) : o.userData.__mat;
    if (conditional) o.visible = !faded;
  });
}

async function buildBooklet(d) {
  const token = ++bkToken;
  booklet = { design: d, pages: [], progress: "부품을 읽는 중…" };
  renderBooklet();
  const { kept, missing, group } = await loadDesign(d);
  if (token !== bkToken) return;
  const parts = group.children.filter((c) => c.isGroup);
  if (parts.length !== kept.length || !parts.length) {
    booklet.progress = "";
    booklet.error = parts.length ? "부품과 줄을 맞추지 못해 설명서를 만들 수 없어요." : "그릴 부품이 없어요.";
    return renderBooklet();
  }
  const steps = stepsOf(parts);
  const stepCount = Math.max(...steps) + 1;

  const { r, scene: sc, camera: cam } = getBookletRenderer();
  group.rotation.x = Math.PI;
  sc.add(group);
  group.updateMatrixWorld(true);
  // 완성 모습에 맞춘 카메라를 모든 쪽에 쓴다.
  const box = new THREE.Box3().setFromObject(group);
  const center = box.getCenter(new THREE.Vector3());
  const radius = Math.max(box.getSize(new THREE.Vector3()).length() / 2, 30);
  const half = THREE.MathUtils.degToRad(cam.fov / 2);
  const dist = radius / Math.sin(Math.min(half, Math.atan(Math.tan(half) * cam.aspect))) * 1.05;
  cam.position.copy(center).addScaledVector(new THREE.Vector3(-0.8, 0.75, 1).normalize(), dist);
  cam.near = dist / 100;
  cam.far = dist * 10;
  cam.updateProjectionMatrix();
  cam.lookAt(center);

  const snap = (upto, fadeBefore) => {
    parts.forEach((p, i) => {
      p.visible = steps[i] <= upto;
      setFaded(p, fadeBefore && steps[i] < upto);
    });
    r.render(sc, cam);
    return r.domElement.toDataURL("image/jpeg", 0.9);
  };
  const tally = async (which) => {
    const counts = new Map();
    kept.forEach((l, i) => {
      if (!which(i)) return;
      const k = `${l.part}|${l.color}`;
      counts.set(k, (counts.get(k) || 0) + 1);
    });
    const out = [];
    for (const [k, n] of counts) {
      const [part, color] = k.split("|");
      out.push({ part, color: +color, n, img: await thumbUrl(part, +color) });
    }
    return out.sort((a, b) => b.n - a.n || a.part.localeCompare(b.part));
  };

  try {
    booklet.progress = "표지를 그리는 중…";
    renderBooklet();
    booklet.pages.push({ kind: "cover", img: snap(stepCount - 1, false), parts: await tally(() => true), missing, total: kept.length });
    for (let s = 0; s < stepCount; s++) {
      if (token !== bkToken) return;
      booklet.progress = `${s + 1} / ${stepCount} 단계를 그리는 중…`;
      renderBooklet();
      await new Promise((res) => requestAnimationFrame(res)); // 화면이 멈추지 않게
      booklet.pages.push({ kind: "step", step: s + 1, steps: stepCount, img: snap(s, bkFade), parts: await tally((i) => steps[i] === s) });
    }
  } finally {
    sc.remove(group);
    group.traverse((o) => o.geometry?.dispose());
  }
  booklet.progress = "";
  renderBooklet();
}

function partsCallout(parts, big) {
  return `<div class="bk-parts ${big ? "big" : ""}">${parts.map((p) => `
    <div class="bk-part" title="${esc(p.part)} ${esc(colorName(p.color))}">
      ${p.img ? `<img src="${p.img}" alt="" />` : `<div class="bk-noimg">${esc(p.part)}</div>`}
      <b>${p.n}x</b>${big ? `<small>${esc(p.part)}<br/>${esc(colorName(p.color))}</small>` : ""}
    </div>`).join("")}</div>`;
}

function renderBooklet() {
  const el = $("booklet");
  el.hidden = !booklet;
  document.body.classList.toggle("printing-booklet", !!booklet);
  if (!booklet) return;
  const d = booklet.design;
  $("bkTitle").textContent = `조립 설명서 · ${d.title}`;
  $("bkFade").checked = bkFade;
  const ready = !booklet.progress && !booklet.error && booklet.pages.length;
  $("bkPdf").disabled = $("bkPrint").disabled = !ready;
  $("bkStatus").textContent = booklet.error || booklet.progress || `${booklet.pages.length - 1}단계`;
  $("bkPages").innerHTML = booklet.pages.map((p) => p.kind === "cover" ? `
    <section class="bk-page bk-cover">
      <div class="bk-cover-head"><h1>${esc(d.title)}</h1>${d.explanation ? `<p>${esc(d.explanation)}</p>` : ""}</div>
      <img class="bk-shot" src="${p.img}" alt="" />
      <div class="bk-need"><h2>필요한 부품 · 모두 ${p.total}개</h2>${partsCallout(p.parts, true)}
        ${p.missing.length ? `<p class="bk-warn">라이브러리에 없어 빠진 부품: ${esc(p.missing.join(", "))}</p>` : ""}</div>
    </section>` : `
    <section class="bk-page">
      <div class="bk-step">${p.step}</div>
      ${partsCallout(p.parts, false)}
      <img class="bk-shot" src="${p.img}" alt="" />
      <div class="bk-foot">${esc(d.title)} · ${p.step} / ${p.steps}</div>
    </section>`).join("");
}

function openBooklet(d) {
  buildBooklet(d).catch((err) => {
    if (!booklet) return;
    booklet.progress = "";
    booklet.error = `설명서를 만들지 못했어요: ${err.message || err}`;
    renderBooklet();
  });
}

$("bkClose").addEventListener("click", () => { bkToken++; booklet = null; renderBooklet(); });
$("bkFade").addEventListener("change", () => {
  bkFade = $("bkFade").checked;
  if (booklet) openBooklet(booklet.design);
});
$("bkPrint").addEventListener("click", () => window.print());
$("bkPdf").addEventListener("click", () => {
  if (!booklet) return;
  post({ type: "save-pdf", fileName: `${booklet.design.title.replace(/[\\/:*?"<>|]/g, "_")} 조립 설명서.pdf` });
  $("bkStatus").textContent = "PDF로 저장하는 중…";
});
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape" && booklet) $("bkClose").click();
});

// ───────────────────────── 직접 조립

// 부품을 골라 3D 화면에 직접 놓는다. 결과는 Claude 설계와 같은 LDraw 글로 저장하므로
// 검사·조립 설명서·휴대폰 도면을 그대로 쓴다. 좌표는 모두 LDU(-Y 가 위), 화면(world)과는 y·z 부호가 반대다.
//   items: [{part, color, pos:[x,y,z], rot:[a..i], step}] — 고칠 때는 새 객체로 바꾼다(되돌리기가 옛 목록을 그대로 쓴다).
//   held: 마우스를 따라다니는 부품 {part, color, rot, from} — from 은 옮기는 중인 원래 부품
const STUD = 20, PLATE = 8;
const NO_ROT = [1, 0, 0, 0, 1, 0, 0, 0, 1];
const TURN_Y = [0, 0, 1, 0, 1, 0, -1, 0, 0];
const TURN_X = [1, 0, 0, 0, 0, -1, 0, 1, 0];
const mul3 = (a, b) => [0, 1, 2].flatMap((r) => [0, 1, 2].map((c) => a[r * 3] * b[c] + a[r * 3 + 1] * b[c + 3] + a[r * 3 + 2] * b[c + 6]));
const mat4 = (rot, pos) => new THREE.Matrix4().set(rot[0], rot[1], rot[2], pos[0], rot[3], rot[4], rot[5], pos[1], rot[6], rot[7], rot[8], pos[2], 0, 0, 0, 1);

// ── 부품 모양: 스터드를 뺀 몸통 상자와 스터드 자리

const shapes = new Map();        // 부품 → {missing} | {box, studs:[{p, up}]}
const shapeLoads = new Map();
const libTexts = new Map();
const libText = (name) => {
  if (!libTexts.has(name)) libTexts.set(name, fetchLibraryFile(name));
  return libTexts.get(name);
};

async function findStuds(name, matrix, out, depth = 0) {
  const text = await libText(name);
  if (text === null || depth > 8) return;
  if (/^(p\/)?stud[^/]*\.dat$/.test(name)) {
    // stud3·stud4 같은 아랫면 관("Stud Tube …")은 끼우는 자리가 아니다.
    if (!/tube|duplo/i.test(text.split(/\r?\n/)[0])) {
      const p = new THREE.Vector3().applyMatrix4(matrix);
      out.push({ p, up: new THREE.Vector3(0, -1, 0).transformDirection(matrix) });
    }
    return;
  }
  for (const line of text.split(/\r?\n/)) {
    const t = line.trim().split(/\s+/);
    if (t[0] !== "1" || t.length < 15) continue;
    const n = t.slice(2, 14).map(Number);
    await findStuds(refName(t.slice(14).join(" ")), matrix.clone().multiply(mat4(n.slice(3), n.slice(0, 3))), out, depth + 1);
  }
}

function loadShape(part) {
  if (!shapeLoads.has(part)) shapeLoads.set(part, (async () => {
    const info = await getPartInfo(part);
    let shape = { missing: true, studs: [] };
    if (!info.missing && info.min) {
      const studs = [];
      await findStuds(partFile(info.movedTo || part), new THREE.Matrix4(), studs);
      const box = new THREE.Box3(new THREE.Vector3(...info.min), new THREE.Vector3(...info.max));
      if (studs.some((s) => s.up.y < -0.9 && Math.abs(s.p.y - 4 - box.min.y) < 1)) box.min.y += 4;
      shape = { box, studs };
    }
    shapes.set(part, shape);
    return shape;
  })());
  return shapeLoads.get(part);
}

// 같은 부품·색은 한 번만 읽고 복제해 쓴다.
const templates = new Map();
function loadTemplate(part, color) {
  const key = `${part}|${color}`;
  if (!templates.has(key)) templates.set(key, (async () => {
    await ensureMaterials();
    return (await loadShape(part)).missing ? new THREE.Group() : parseLdraw(`1 ${color} 0 0 0 1 0 0 0 1 0 0 0 1 ${partFile(part)}\n`);
  })());
  return templates.get(key);
}

const boxOf = (it) => shapes.get(it.part)?.box?.clone().applyMatrix4(mat4(it.rot, it.pos)) ?? null;
const toWorld = (v) => new THREE.Vector3(v.x, -v.y, -v.z);
const toLdu = toWorld; // 같은 뒤집기

function placeholder(template, it) {
  const holder = new THREE.Group();
  holder.add(template.clone());
  holder.matrixAutoUpdate = false;
  holder.matrix.copy(mat4(it.rot, it.pos));
  holder.userData.item = it;
  return holder;
}

// ── LDraw 글 ↔ 부품 목록

function parseItems(ldraw) {
  const items = [];
  let step = 0, inStep = false;
  for (const line of ldraw.split(/\r?\n/)) {
    const t = line.trim().split(/\s+/);
    if (t[0] === "0" && t[1] === "STEP" && inStep) { step++; inStep = false; }
    if (t[0] !== "1" || t.length < 15) continue;
    const n = t.slice(2, 14).map(Number);
    const part = t.slice(14).join(" ").replace(/\\/g, "/").replace(/\.dat$/i, "").toLowerCase();
    items.push({ part, color: +t[1], pos: n.slice(0, 3), rot: n.slice(3), step });
    inStep = true;
  }
  return items;
}

function writeItems(title, items) {
  const num = (v) => String(Math.round(v * 1000) / 1000 + 0); // -0 을 0 으로
  const out = [`0 ${title}`, "0 Name: model.ldr"];
  items.forEach((it, i) => {
    if (i && it.step !== items[i - 1].step) out.push("0 STEP");
    out.push(`1 ${it.color} ${[...it.pos, ...it.rot].map(num).join(" ")} ${it.part}.dat`);
  });
  return out.join("\n") + "\n";
}

// ── 시작과 끝

async function startBuild(from = null) {
  if (library !== "ready") {
    lastError = "직접 조립하려면 왼쪽에서 부품 라이브러리를 먼저 내려받으세요.";
    return renderOut();
  }
  if (build) endBuild();
  if (from && /^0\s+FILE\b/m.test(from.ldraw)) {
    lastError = "이 설계는 여러 모델이 한 파일에 묶여 있어 직접 고칠 수 없어요.";
    return renderOut();
  }
  lastError = "";
  previewToken++;
  // Claude 설계는 원본을 남기고 사본을 고친다(이어지는 대화는 고친 모양을 모르므로 끊는다).
  const design = from && !from.sessionId ? from : {
    id: Date.now().toString(36), title: from ? `${from.title} (직접 고침)` : `내가 만든 모델 ${designs.filter((d) => /^내가 만든 모델/.test(d.title)).length + 1}`,
    request: "", explanation: "", ldraw: from?.ldraw ?? "", sessionId: "", createdAt: new Date().toISOString(),
  };
  const items = parseItems(design.ldraw);
  build = { design, items, undo: [], redo: [], held: null, sel: null, ghost: null, ground: 0, step: Math.max(0, ...items.map((i) => i.step)), message: "" };
  current = design;
  selectedPart = -1;
  check = null;
  const session = build;

  const root = new THREE.Group();
  showGroup(root, "");
  viewMessage("");
  $("step").disabled = true;
  $("viewTitle").textContent = "직접 조립 중";
  $("buildBar").hidden = false;
  $("buildBtn").hidden = true;
  $("bTitle").value = design.title;
  $("bColor").innerHTML = filterColors("").list.map((c) => `<option value="${c}">${esc(KOREAN_NAME[c] ? `${KOREAN_NAME[c]} · ` : "")}${esc(colorName(c))}</option>`).join("");
  grid.position.y = 0;
  camera.position.set(260, 280, 380);
  controls.target.set(0, 0, 0);
  camera.near = 2;
  camera.far = 20000;
  camera.updateProjectionMatrix();
  renderInventory();
  await refreshBuild();
  if (build !== session) return;
  const boxes = build.items.map(boxOf).filter(Boolean);
  if (boxes.length) {
    build.ground = Math.max(...boxes.map((b) => b.max.y));
    fit();
  }
}

// 조립 화면을 닫는다. 놓을 때마다 저장하므로 따로 저장할 것은 없다.
function endBuild() {
  const { design } = build;
  dropHeld();
  showSelection(null);
  build = null;
  $("buildBar").hidden = true;
  $("buildBtn").hidden = false;
  controls.enabled = true;
  if (model) { scene.remove(model); model = null; }
  // 복제한 부품들이 모양(geometry)을 같이 쓰므로 여기서 한꺼번에 치운다.
  for (const t of templates.values()) t.then((g) => g.traverse((o) => o.geometry?.dispose()));
  templates.clear();
  updateLeft();
  return design;
}

function finishBuild() {
  const design = endBuild();
  if (designs.includes(design)) return showDesign(design);
  current = null;
  $("viewTitle").textContent = "";
  viewMessage("왼쪽 부품을 누르면 3D로 보여요.");
  renderOut();
}

// ── 바뀐 것 반영: 되돌리기 기록 → 저장 → 다시 그리기

function commit(items, { sel = null, record = true } = {}) {
  if (record) {
    build.undo.push(build.items);
    if (build.undo.length > 200) build.undo.shift();
    build.redo = [];
  }
  build.items = items;
  build.sel = sel;
  saveBuild();
  return refreshBuild();
}

function saveBuild() {
  const { design, items } = build;
  design.ldraw = writeItems(design.title, items);
  if (!designs.includes(design)) {
    if (!items.length) return;
    designs.unshift(design);
  } else if (!items.length) designs = designs.filter((d) => d !== design); // 빈 모델은 기록에 두지 않는다
  saveDesigns();
}

function stepHistory(from, to) {
  if (build.held) return cancelHeld();
  if (!from.length) return;
  to.push(build.items);
  const items = from.pop();
  commit(items, { record: false });
}

let refreshToken = 0;
async function refreshBuild() {
  const session = build, token = ++refreshToken;
  const list = build.items;
  const loaded = await Promise.all(list.map((it) => loadShape(it.part).then(() => loadTemplate(it.part, it.color))));
  if (build !== session || token !== refreshToken) return;
  const old = new Map(model.children.map((h) => [h.userData.item, h]));
  model.clear();
  list.forEach((it, i) => model.add(old.get(it) ?? placeholder(loaded[i], it)));
  model.updateMatrixWorld(true);

  const lines = list.map((it, i) => ({ no: i + 1, color: it.color, part: it.part }));
  const missing = [...new Set(list.filter((it) => shapes.get(it.part).missing).map((it) => it.part))];
  check = buildCheck(lines, missing, buildOverlaps(list, lines));
  showSelection(build.sel);
  updateLeft();
  renderBuildBar();
  renderOut();
}

function buildOverlaps(items, lines) {
  const boxes = items.map(boxOf);
  const out = [];
  for (let i = 0; i < boxes.length; i++) {
    for (let j = i + 1; j < boxes.length; j++) {
      if (boxes[i] && boxes[j] && collide(boxes[i], boxes[j])) out.push([lines[i], lines[j]]);
      if (out.length >= 12) return out;
    }
  }
  return out;
}

const collide = (a, b) => ["x", "y", "z"].every((k) => Math.min(a.max[k], b.max[k]) - Math.max(a.min[k], b.min[k]) > 3);

// 내 부품 줄마다 아직 안 쓴 개수
function leftOf(part, color) {
  const same = (it) => it.part.toLowerCase() === part.toLowerCase() && it.color === color;
  return inventory.filter(same).reduce((s, it) => s + it.qty, 0) - (build ? build.items.filter(same).length : 0);
}

function updateLeft() {
  $("invList").querySelectorAll("[data-left]").forEach((el) => {
    const it = inventory[+el.dataset.left];
    const left = build && it ? leftOf(it.part, it.color) : 0;
    el.hidden = !build;
    el.textContent = left >= 0 ? `남은 ${left}` : `${-left}개 모자람`;
    el.classList.toggle("none", left <= 0);
  });
}

function renderBuildBar() {
  const { held, sel, undo, redo, items, step } = build;
  const target = held || sel;
  $("bUndo").disabled = !undo.length && !held;
  $("bRedo").disabled = !redo.length;
  $("bTurn").disabled = $("bTip").disabled = $("bColor").disabled = !target;
  $("bDel").disabled = !target;
  $("bDel").textContent = held ? "내려놓기" : "지우기";
  $("bMove").disabled = !sel || !!held;
  $("bStep").disabled = !items.some((it) => it.step === step);
  $("bStep").textContent = `${step + 1}단계 · 다음 ▸`;
  if (target) {
    if (![...$("bColor").options].some((o) => +o.value === target.color)) $("bColor").add(new Option(colorName(target.color), target.color));
    $("bColor").value = target.color;
  }
  const left = held && !held.from ? leftOf(held.part, held.color) : null;
  $("bHint").classList.toggle("warn", left !== null && left <= 0);
  $("bHint").textContent = held
    ? (left === null ? "옮길 곳을 누르세요. Esc: 제자리로"
      : left > 0 ? `${held.part} ${colorName(held.color)} · 남은 ${left}개. 놓을 곳을 누르세요. R: 돌리기, Esc: 내려놓기`
        : `${held.part} ${colorName(held.color)} · 내 부품에 남은 것이 없어요. 그래도 놓을 수는 있어요.`)
    : sel ? "끌거나 방향키로 옮기고 PageUp/PageDown으로 높이를 바꿔요. R: 돌리기, Ctrl+D: 하나 더, Delete: 지우기"
      : build.message || "왼쪽 부품을 누르고 화면에서 놓을 곳을 누르세요. 놓은 부품을 누르면 고칠 수 있어요.";
}

// ── 고른 부품 표시

let selBox = null;
function showSelection(it) {
  if (selBox) { scene.remove(selBox); selBox.geometry.dispose(); selBox.material.dispose(); selBox = null; }
  if (build) build.sel = it;
  const box = it && boxOf(it);
  if (!box) return;
  const world = new THREE.Box3().setFromPoints([toWorld(box.min), toWorld(box.max)]).expandByScalar(1);
  selBox = new THREE.Box3Helper(world, 0x4fc1ff);
  scene.add(selBox);
}

function select(it) {
  build.message = "";
  showSelection(it);
  renderBuildBar();
}

// ── 들고 있는 부품

function dropHeld() {
  const { ghost, held } = build;
  if (ghost) {
    scene.remove(ghost.root);
    ghost.materials.forEach((m) => m.dispose());
  }
  if (held?.from) model.children.forEach((h) => { h.visible = true; });
  build.held = build.ghost = null;
}

function cancelHeld() {
  const from = build.held?.from ?? null;
  dropHeld();
  select(from);
}

async function hold(part, color, { rot = NO_ROT, from = null } = {}) {
  const session = build;
  dropHeld();
  showSelection(null);
  part = part.toLowerCase();
  const held = { part, color, rot, from };
  build.held = held;
  build.message = "";
  renderBuildBar();
  if (from) model.children.forEach((h) => { h.visible = h.userData.item !== from; });
  let template;
  try {
    const info = await getPartInfo(part);
    if (info.movedTo) held.part = info.movedTo.toLowerCase();
    const shape = await loadShape(held.part);
    if (shape.missing) throw new Error("LDraw 라이브러리에 없는 부품이에요");
    template = await loadTemplate(held.part, color);
  } catch (err) {
    if (build !== session || build.held !== held) return;
    dropHeld();
    build.message = `${part}: ${err.message || err}`;
    return renderBuildBar();
  }
  if (build !== session || build.held !== held) return;

  // 반투명하게 보이는 사본. 겹치면 빨갛게 한다.
  const root = new THREE.Group();
  root.rotation.x = Math.PI;
  const holder = placeholder(template, { ...held, pos: [0, 0, 0] });
  const materials = [];
  holder.traverse((o) => {
    if (o.isLineSegments) o.visible = false;
    if (!o.isMesh) return;
    const ghosted = [o.material].flat().map((m) => {
      const c = m.clone();
      c.transparent = true;
      c.opacity = 0.65;
      materials.push(c);
      return c;
    });
    o.material = Array.isArray(o.material) ? ghosted : ghosted[0];
  });
  root.add(holder);
  root.visible = false;
  scene.add(root);
  build.ghost = { root, holder, materials, item: null };
  renderBuildBar();
  aim();
}

// ── 놓을 자리 정하기

const raycaster = new THREE.Raycaster();
let pointer = null; // 마지막 마우스 자리(NDC)

function setPointer(e) {
  const r = renderer.domElement.getBoundingClientRect();
  pointer = new THREE.Vector2(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
}

// 마우스가 가리키는 부품과 그 점·면 방향(LDU). 옮기는 중인 부품은 없는 것으로 친다.
function pick() {
  if (!pointer) return null;
  camera.updateMatrixWorld();
  raycaster.setFromCamera(pointer, camera);
  const meshes = [];
  for (const h of model.children) if (h.visible) h.traverse((o) => { if (o.isMesh) meshes.push(o); });
  const hit = raycaster.intersectObjects(meshes, false)[0];
  if (!hit) return null;
  const normal = hit.face.normal.clone().applyNormalMatrix(new THREE.Matrix3().getNormalMatrix(hit.object.matrixWorld));
  if (normal.dot(raycaster.ray.direction) > 0) normal.negate();
  let o = hit.object;
  while (!o.userData.item) o = o.parent;
  return { item: o.userData.item, point: toLdu(hit.point), normal: toLdu(normal) };
}

// 한 축에서 상자 가운데를 스터드 칸(phase 에서 20 간격)에 맞춘다. 스터드 폭이 아닌 부품은 10 간격으로.
function snapAxis(center, size, phase) {
  const n = Math.round(size / STUD);
  if (n >= 1 && Math.abs(size - n * STUD) < 1.5) return phase + STUD * Math.round((center - (n * STUD) / 2 - phase) / STUD) + (n * STUD) / 2;
  return phase + 10 * Math.round((center - phase) / 10);
}

const boxAt = (box, center, bottom) => {
  const size = box.getSize(new THREE.Vector3());
  return new THREE.Box3(
    new THREE.Vector3(center.x - size.x / 2, bottom - size.y, center.z - size.z / 2),
    new THREE.Vector3(center.x + size.x / 2, bottom, center.z + size.z / 2));
};

const overlapXZ = (a, b) => ["x", "z"].every((k) => Math.min(a.max[k], b.max[k]) - Math.max(a.min[k], b.min[k]) > 3);

function findSpot(held) {
  const box = boxOf({ ...held, pos: [0, 0, 0] });
  const size = box.getSize(new THREE.Vector3());
  const others = build.items.filter((it) => it !== held.from);
  const boxes = others.map(boxOf).filter(Boolean);
  const hit = pick();
  let point, phase = { x: 0, z: 0 }, bottom = build.ground, drop = false, hang = false;

  if (hit) {
    const target = boxOf(hit.item);
    point = hit.point.clone();
    phase = { x: target.min.x, z: target.min.z };
    const m = mat4(hit.item.rot, hit.item.pos);
    const studs = shapes.get(hit.item.part).studs
      .map((s) => ({ p: s.p.clone().applyMatrix4(m), up: s.up.clone().transformDirection(m) }))
      .filter((s) => s.up.y < -0.9 && Math.hypot(s.p.x - point.x, s.p.z - point.z) < 15 && Math.abs(s.p.y - point.y) < 6)
      .sort((a, b) => a.p.distanceToSquared(point) - b.p.distanceToSquared(point));
    if (studs.length) {
      phase = { x: studs[0].p.x - STUD / 2, z: studs[0].p.z - STUD / 2 };
      bottom = studs[0].p.y;
    } else if (hit.normal.y < -0.9) bottom = point.y;
    else if (hit.normal.y > 0.9) { bottom = target.max.y + size.y; hang = true; }
    else {
      // 옆면: 그 옆으로 밀어내고, 그 부품 바닥부터 아래로 떨어뜨린다.
      const k = Math.abs(hit.normal.x) > Math.abs(hit.normal.z) ? "x" : "z";
      const side = Math.sign(hit.normal[k]);
      point[k] = (side > 0 ? target.max[k] : target.min[k]) + side * (size[k] / 2);
      bottom = target.max.y;
      drop = true;
    }
  } else {
    const plane = new THREE.Plane(new THREE.Vector3(0, 1, 0), build.ground);
    const world = pointer && raycaster.ray.intersectPlane(plane, new THREE.Vector3());
    if (!world || world.distanceTo(controls.target) > 4000) return null;
    point = toLdu(world);
  }

  const center = { x: snapAxis(point.x, size.x, phase.x), z: snapAxis(point.z, size.z, phase.z) };
  let at = boxAt(box, center, bottom);
  if (drop) {
    const below = boxes.filter((b) => overlapXZ(b, at) && b.min.y >= bottom - 1).map((b) => b.min.y);
    at = boxAt(box, center, Math.min(build.ground, ...below));
  }
  // 다른 부품과 겹치면 그 위로 올린다. 아랫면에 매다는 것은 그대로 둔다(겹치면 빨갛게 보인다).
  for (let i = 0; !hang && i < boxes.length; i++) {
    const blocker = boxes.find((b) => collide(b, at));
    if (!blocker) break;
    at = boxAt(box, center, blocker.min.y);
  }
  const pos = [at.min.x - box.min.x, at.max.y - box.max.y, at.min.z - box.min.z];
  return { pos, bad: boxes.some((b) => collide(b, at)) };
}

// 마우스 자리에 맞춰 들고 있는 부품을 옮겨 그린다.
function aim() {
  const { held, ghost } = build;
  if (!held || !ghost) return;
  const spot = findSpot(held);
  ghost.root.visible = !!spot;
  ghost.item = spot && { part: held.part, color: held.color, rot: held.rot, pos: spot.pos };
  if (!spot) return;
  ghost.holder.matrix.copy(mat4(held.rot, spot.pos));
  ghost.root.updateMatrixWorld(true);
  for (const m of ghost.materials) {
    m.emissive?.set(spot.bad ? 0xff0000 : 0x000000);
    if ("emissiveIntensity" in m) m.emissiveIntensity = spot.bad ? 0.6 : 0;
  }
}

function place() {
  const { held, ghost } = build;
  if (!ghost?.item) return;
  const { from } = held;
  if (from) {
    const moved = { ...ghost.item, step: from.step };
    dropHeld();
    return commit(build.items.map((it) => (it === from ? moved : it)), { sel: moved });
  }
  const it = { ...ghost.item, step: build.step };
  const last = leftOf(it.part, it.color) === 1; // 마지막 하나를 놓으면 손을 비운다
  // 단계 순서를 지킨다(앞 단계로 돌아가 놓는 일은 없으므로 맨 뒤에 넣으면 된다).
  if (last) dropHeld();
  if (last) build.message = `${it.part} ${colorName(it.color)}을(를) 모두 썼어요. 다음 부품을 고르세요.`;
  ghost.root.visible = false;
  ghost.item = null;
  return commit([...build.items, it]).then(() => { if (build) aim(); });
}

// ── 고른 부품 고치기

const replaceSelected = (it) => commit(build.items.map((x) => (x === build.sel ? it : x)), { sel: it });

function turn(by) {
  const { held, sel } = build;
  if (held) {
    held.rot = mul3(by, held.rot);
    return aim();
  }
  if (!sel) return;
  const before = boxOf(sel);
  const next = { ...sel, rot: mul3(by, sel.rot) };
  const after = boxOf(next);
  if (!before || !after) return;
  // 제자리에서 돌리되 스터드 칸과 바닥 높이는 지킨다.
  const c = before.getCenter(new THREE.Vector3()), size = after.getSize(new THREE.Vector3());
  const at = boxAt(after, { x: snapAxis(c.x, size.x, before.min.x), z: snapAxis(c.z, size.z, before.min.z) }, before.max.y);
  next.pos = [sel.pos[0] + at.min.x - after.min.x, sel.pos[1] + at.max.y - after.max.y, sel.pos[2] + at.min.z - after.min.z];
  replaceSelected(next);
}

function nudge(dx, dy, dz) {
  const { sel } = build;
  if (sel) replaceSelected({ ...sel, pos: [sel.pos[0] + dx, sel.pos[1] + dy, sel.pos[2] + dz] });
}

// 화면에서 보이는 방향대로: 카메라가 보는 쪽에서 가장 가까운 축으로 옮긴다.
function nudgeOnScreen(right, forward, size) {
  const look = toLdu(controls.target.clone().sub(camera.position));
  const f = Math.abs(look.x) > Math.abs(look.z) ? [Math.sign(look.x), 0] : [0, Math.sign(look.z) || 1];
  const r = [f[1], -f[0]]; // LDU 는 위에서 볼 때 z 가 앞(화면 아래)이라 오른쪽이 이렇게 된다
  nudge((r[0] * right + f[0] * forward) * size, 0, (r[1] * right + f[1] * forward) * size);
}

function removeSelected() {
  if (build.held) return cancelHeld();
  if (build.sel) commit(build.items.filter((it) => it !== build.sel));
}

function recolor(color) {
  const { held, sel } = build;
  if (held) return hold(held.part, color, held);
  if (sel) replaceSelected({ ...sel, color });
}

// ── 마우스: 누르면 놓기·고르기, 고른 부품을 끌면 옮기기, 그 밖에 끌면 화면 돌리기

let press = null;
let aimFrame = 0;

// 화면 돌리기(OrbitControls)보다 먼저 받아야 고른 부품을 끌 때 화면이 같이 돌지 않는다.
wrap.addEventListener("pointerdown", (e) => {
  if (!build || e.button !== 0 || e.target !== renderer.domElement) return;
  document.activeElement?.blur(); // 목록에 남은 초점 때문에 Delete 가 내 부품을 지우지 않게
  setPointer(e);
  press = { x: e.clientX, y: e.clientY, moved: false, grab: !build.held && !!build.sel && pick()?.item === build.sel };
  if (press.grab) controls.enabled = false;
}, true);

window.addEventListener("pointermove", (e) => {
  if (!build) return;
  if (!press && e.target !== renderer.domElement) return;
  setPointer(e);
  if (press && !press.moved && Math.hypot(e.clientX - press.x, e.clientY - press.y) > 5) {
    press.moved = true;
    if (press.grab) hold(build.sel.part, build.sel.color, { rot: build.sel.rot, from: build.sel });
  }
  if (!aimFrame) aimFrame = requestAnimationFrame(() => { aimFrame = 0; if (build) aim(); });
});

window.addEventListener("pointerup", (e) => {
  const p = press;
  press = null;
  controls.enabled = true;
  if (!build || !p || e.button !== 0) return;
  setPointer(e);
  if (p.grab && p.moved) {
    aim();
    if (build.ghost?.item) place();
    else cancelHeld();
  } else if (!p.moved) {
    if (build.held) { aim(); place(); }
    else select(pick()?.item ?? null);
  }
});
window.addEventListener("pointercancel", () => {
  if (build && press?.grab && build.held) cancelHeld();
  press = null;
  controls.enabled = true;
});

// ── 단추와 키

const moveSelected = () => { if (build.sel) hold(build.sel.part, build.sel.color, { rot: build.sel.rot, from: build.sel }); };
const nextStep = () => { if (build.items.some((it) => it.step === build.step)) { build.step++; renderBuildBar(); } };

$("buildBtn").addEventListener("click", () => startBuild());
$("bDone").addEventListener("click", finishBuild);
$("bUndo").addEventListener("click", () => stepHistory(build.undo, build.redo));
$("bRedo").addEventListener("click", () => stepHistory(build.redo, build.undo));
$("bTurn").addEventListener("click", () => turn(TURN_Y));
$("bTip").addEventListener("click", () => turn(TURN_X));
$("bMove").addEventListener("click", moveSelected);
$("bDel").addEventListener("click", removeSelected);
$("bStep").addEventListener("click", nextStep);
$("bColor").addEventListener("change", () => { recolor(+$("bColor").value); $("bColor").blur(); });
$("bTitle").addEventListener("change", () => {
  const title = $("bTitle").value.replace(/\s+/g, " ").trim();
  if (!title) { $("bTitle").value = build.design.title; return; }
  build.design.title = title;
  saveBuild();
  renderOut();
});
$("bTitle").addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.isComposing) $("bTitle").blur(); });

document.addEventListener("keydown", (e) => {
  if (!build || booklet || e.defaultPrevented || e.target.matches("input, textarea, select")) return;
  const act = buildKey(e);
  if (!act) return;
  e.preventDefault();
  act();
});

// 한글 입력 상태에서도 되게 글자 키는 e.code 로 본다.
function buildKey(e) {
  const size = e.ctrlKey ? 1 : e.shiftKey ? STUD / 2 : STUD;
  const rise = e.ctrlKey ? 1 : PLATE;
  if (e.ctrlKey) {
    if (e.code === "KeyZ") return () => (e.shiftKey ? stepHistory(build.redo, build.undo) : stepHistory(build.undo, build.redo));
    if (e.code === "KeyY") return () => stepHistory(build.redo, build.undo);
    if (e.code === "KeyD") return () => build.sel && hold(build.sel.part, build.sel.color, { rot: build.sel.rot });
  } else {
    if (e.code === "KeyR") return () => turn(TURN_Y);
    if (e.code === "KeyT") return () => turn(TURN_X);
    if (e.code === "KeyM") return moveSelected;
  }
  return {
    Escape: () => (build.held ? cancelHeld() : select(null)),
    Delete: removeSelected,
    ArrowLeft: () => nudgeOnScreen(-1, 0, size),
    ArrowRight: () => nudgeOnScreen(1, 0, size),
    ArrowUp: () => nudgeOnScreen(0, 1, size),
    ArrowDown: () => nudgeOnScreen(0, -1, size),
    PageUp: () => nudge(0, -rise, 0),
    PageDown: () => nudge(0, rise, 0),
  }[e.key];
}

// ───────────────────────── 오른쪽 칸 그리기

const KIND_LABEL = { ideas: "아이디어를 고르는 중", design: "설계하는 중", fix: "고치는 중" };

function renderOut() {
  $("ideasBtn").disabled = $("designBtn").disabled = !!busy;
  $("stopBtn").hidden = !busy;
  const out = $("out");
  let html = "";

  if (busy) {
    html += `<div class="card"><div class="title">${busy.phone ? "📱 휴대폰의 부탁: " : ""}${KIND_LABEL[busy.kind]}… <span class="tag">${esc(busy.title || busy.request || "")}</span> <span class="tag" id="elapsed"></span></div>
      <div class="muted" style="font-size:12px">Claude가 먼저 생각한 뒤 쓰기 시작해요. 설계는 몇 분 걸릴 수 있어요.</div>
      <div id="stream" class="cursor">${esc(busy.text)}</div></div>`;
  }
  if (lastError) html += `<div class="card err">${esc(lastError)}</div>`;

  if (ideas.length) {
    html += `<h3>추천 아이디어</h3>`;
    html += ideas.map((idea, i) => `
      <div class="card">
        <div class="title">${esc(idea.title)}${idea.difficulty ? `<span class="tag">${esc(idea.difficulty)}</span>` : ""}</div>
        <p>${esc(idea.description)}</p>
        ${ideaPartsHtml(idea)}
        <div class="row"><button class="primary" data-build="${i}" ${busy ? "disabled" : ""}>이걸로 설계</button></div>
      </div>`).join("");
  }

  if (current) {
    html += `<h3>지금 보는 설계</h3><div class="card">
      <div class="title">${esc(current.title)}</div>
      ${current.groupName ? `<div class="muted">🧩 그룹 ${esc(current.groupName)}의 부품으로</div>` : ""}
      ${current.phoneList ? `<div class="muted">📱 휴대폰 「${esc(current.phoneList)}」의 부품으로</div>` : ""}
      ${current.explanation ? `<p>${esc(current.explanation)}</p>` : ""}
      ${renderCheck()}
      ${current.sessionId ? `<textarea id="fixReq" placeholder="더 바꾸고 싶은 점 (예: 지붕을 더 높게, 바퀴 추가)"></textarea>` : ""}
      <div class="row">
        ${current.sessionId ? `<button class="primary" id="fixBtn" ${busy ? "disabled" : ""}>${check?.problems.length ? "문제 고쳐 달라고 하기" : "이대로 고쳐 달라고 하기"}</button>` : ""}
        ${build ? "" : `<button id="editBtn" title="${current.sessionId ? "사본을 만들어 부품을 직접 옮기고 더한다(원본은 그대로)" : "부품을 직접 옮기고 더한다"}">🧱 직접 고치기</button>`}
        <button id="bookBtn" class="primary" title="단계마다 넣을 부품과 모습을 그린 조립 설명서(PDF로 저장·인쇄)">📘 조립 설명서</button>
        <button id="mpdBtn" title="부품까지 한 파일에 담아 휴대폰(키즈 한글)에서도 3D로 볼 수 있게">휴대폰용 도면 저장</button>
        <button id="ldrBtn">.ldr 저장</button>
        <button id="delBtn" class="link">지우기</button>
      </div>
    </div>`;
  }

  if (designs.length) {
    html += `<h3>설계 기록</h3>`;
    html += designs.map((d) => `
      <div class="hist ${d === current ? "sel" : ""}" data-design="${esc(d.id)}">
        <span>${esc(d.title)}</span><small>${new Date(d.createdAt).toLocaleDateString("ko-KR", { month: "numeric", day: "numeric" })}</small>
      </div>`).join("");
  }

  if (!html) {
    html = `<div class="muted" style="padding:18px 4px;line-height:1.9">
      <b>아이디어 추천</b>: 가진 부품으로 만들 수 있는 것을 몇 가지 골라 줘요.<br/>
      <b>바로 설계</b>: 적은 것(또는 알아서 고른 것)을 LDraw 모델로 설계해 3D로 그려요.<br/>
      설계는 가진 부품 개수와 겹침을 검사하고, 문제가 있으면 다시 고쳐 달라고 할 수 있어요.<br/>
      Ctrl+Enter: 바로 설계<br/>
      <b>🧱 직접 조립</b>(3D 화면 아래): 부품을 골라 내 손으로 쌓아요.</div>`;
  }

  // 고치기 입력칸에 쓰던 글은 다시 그려도 남긴다.
  const fixText = $("fixReq")?.value ?? "";
  out.innerHTML = html;
  observeThumbs(out);
  if ($("fixReq")) $("fixReq").value = fixText;
  const stream = $("stream");
  if (stream) stream.scrollTop = stream.scrollHeight;
}

// 아이디어에 쓰는 부품. Claude 가 준 parts 가 없으면(예전 답) 설명에 나온 번호를 내 부품에서 찾는다.
function ideaParts(idea) {
  const have = (part, color) => inventory.find((it) => it.part.toLowerCase() === String(part).toLowerCase() && (color == null || it.color === +color));
  if (Array.isArray(idea.parts) && idea.parts.length) {
    return idea.parts.filter((p) => p && p.part).map((p) => {
      const it = have(p.part, p.color) || have(p.part);
      return { part: it?.part ?? String(p.part), color: p.color != null ? +p.color : it?.color ?? 71, qty: +p.qty || 0 };
    });
  }
  const found = [];
  const text = ` ${idea.description || ""} `;
  for (const it of inventory) {
    const re = new RegExp(`(^|[^0-9a-z])${it.part.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}(?![0-9a-z])`, "i");
    if (re.test(text) && !found.some((f) => f.part === it.part)) found.push({ part: it.part, color: it.color, qty: 0 });
  }
  return found;
}

function ideaPartsHtml(idea) {
  const parts = ideaParts(idea);
  if (!parts.length || library !== "ready") return "";
  return `<div class="ideaParts">${parts.map((p) => `
    <span class="ip" data-prev="${esc(p.part)}" data-color="${p.color}" title="${esc(p.part)} ${esc(colorName(p.color))}${p.qty ? ` ×${p.qty}` : ""} — 누르면 3D로 보기">
      ${thumbImg(p.part, p.color)}${p.qty ? `<small>×${p.qty}</small>` : ""}
    </span>`).join("")}</div>`;
}

$("out").addEventListener("click", (e) => {
  const prev = e.target.closest("[data-prev]");
  if (prev) return previewPartId(prev.dataset.prev, +prev.dataset.color);
  const build = e.target.closest("[data-build]");
  if (build) {
    const idea = ideas[+build.dataset.build];
    ask("design", { title: idea.title, request: idea.description });
    return;
  }
  const hist = e.target.closest("[data-design]");
  if (hist) {
    const d = designs.find((x) => x.id === hist.dataset.design);
    if (d) showDesign(d);
    return;
  }
  if (e.target.id === "fixBtn" && current) {
    ask("fix", { title: current.title, request: $("fixReq").value, design: current, problems: check?.problems ?? [] });
    return;
  }
  if (e.target.id === "ldrBtn" && current) return downloadLdr(current);
  if (e.target.id === "mpdBtn" && current) return exportForPhone(current);
  if (e.target.id === "bookBtn" && current) {
    if (library !== "ready") { lastError = "설명서를 만들려면 부품 라이브러리가 필요해요."; return renderOut(); }
    return openBooklet(current);
  }
  if (e.target.id === "editBtn" && current) return startBuild(current);
  if (e.target.id === "delBtn" && current) {
    if (build) endBuild();
    designs = designs.filter((d) => d !== current);
    current = null;
    check = null;
    saveDesigns();
    if (model) { scene.remove(model); model = null; }
    $("viewTitle").textContent = "";
    $("step").disabled = true;
    $("stepLabel").textContent = "";
    renderOut();
  }
});

// 진행 중이면 걸린 시간을 보여 준다(생각하는 동안은 글이 안 나온다).
setInterval(() => {
  const el = $("elapsed");
  if (el && busy) el.textContent = `${Math.floor((Date.now() - busy.started) / 1000)}초`;
}, 1000);

// ───────────────────────── 호스트 메시지

let streamFrame = 0;
webview?.addEventListener("message", (e) => {
  const msg = e.data;
  switch (msg.type) {
    case "init":
      inventory = msg.inventory || [];
      groups = msg.groups || [];
      designs = msg.designs || [];
      library = msg.library;
      renderLibrary();
      renderInventory();
      renderCatalog();
      renderOut();
      if (library === "ready") libraryReady();
      else viewMessage("3D로 그리려면 왼쪽에서 LDraw 부품 라이브러리를 내려받으세요.");
      break;
    case "library": {
      const was = library;
      library = msg.state;
      renderLibrary(msg.progress, msg.error);
      if (library === "ready" && was !== "ready") libraryReady();
      break;
    }
    case "claude-start":
      break;
    case "phone":
      renderPhone(msg);
      break;
    case "phone-inventory":
      phoneInbox = { from: msg.from, items: msg.items || [] };
      renderPhone();
      break;
    case "phone-ask":
      askFromPhone(msg);
      break;
    case "phone-cancel":
      cancelFromPhone(msg.id);
      break;
    case "pack":
      packForPhone(msg);
      break;
    case "pdf-done":
      if (booklet) $("bkStatus").textContent = msg.error ? `PDF 저장 실패: ${msg.error}` : msg.path ? `PDF로 저장했어요: ${msg.path}` : `${booklet.pages.length - 1}단계`;
      break;
    case "catalog-ready":
      if (msg.error) {
        catalogState = "error";
        $("catList").innerHTML = `<div id="catEmpty" class="err">부품 목록을 만들지 못했어요: ${esc(msg.error)}</div>`;
      } else loadCatalog();
      break;
    case "delta":
      if (!busy) break;
      busy.text += msg.text;
      if (!streamFrame) streamFrame = requestAnimationFrame(() => {
        streamFrame = 0;
        const stream = $("stream");
        if (stream && busy) { stream.textContent = busy.text; stream.scrollTop = stream.scrollHeight; }
      });
      break;
    case "claude-done":
      onDone(msg);
      break;
  }
});

renderOut();
post({ type: "ready" });
