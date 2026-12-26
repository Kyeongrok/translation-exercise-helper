# 번역 연습 도우미

영어 책 PDF를 보면서 문장을 직접 번역하고, Claude에게 바로 교정받는 WPF 앱이다.
교정은 Claude Code를 헤드리스(`claude -p`)로 불러서 받는다. 지금 로그인된 구독으로 돌아서 API 키나 추가 요금이 없다.

| 칸 | 하는 일 |
|---|---|
| PDF | PDF.js 뷰어. 드래그한 글이 자동으로 **원문** 칸에 들어간다. 책마다 마지막 쪽을 기억한다. |
| 번역 | CodeMirror 6 + Vim. 마크다운 파일을 그대로 열어 쓴다. |
| 원문 | 마지막으로 드래그한 원문. 직접 고쳐도 된다. |
| 교정 | Claude의 교정이 실시간으로 흘러나온다. 아래 입력칸에서 같은 대화로 더 물어볼 수 있다. |
| 기록 | 지난 교정 목록. 누르면 다시 본다(오른쪽 클릭으로 삭제). |
| 오디오 | 오디오북 플레이어(맨 위). 파일·폴더를 끌어 놓거나 ＋로 추가한다. 곡마다 들은 위치를 기억해 이어 듣는다. 재생 속도는 0.75~2×, 앞뒤 이동 초는 ↺/↻ 버튼 오른쪽 클릭으로 고른다(기본 10초). |

칸은 탭을 끌어서 옮기거나, 합치거나, 창 밖으로 빼서 따로 띄울 수 있다. 타이틀바의 **칸 ▾**에서 칸마다 숨기거나 다시 보이게 한다. 배치는 닫을 때 저장되고, **배치 초기화**로 처음 모양으로 돌아간다.

## 내려받기

[Releases](https://github.com/Kyeongrok/translation-exercise-helper/releases/latest)에서 `TranslationHelper-win-x64.zip`을 받아 압축을 풀고 `TranslationHelper.exe`를 실행한다.

필요한 것: Windows 10/11, [.NET 8 데스크톱 런타임](https://dotnet.microsoft.com/download/dotnet/8.0), WebView2 런타임(Windows 10/11에는 기본 설치), 로그인된 [Claude Code](https://claude.com/claude-code).

## 소스에서 실행

```
dotnet build TranslationHelper.slnx
dotnet run --project TranslationHelper/TranslationHelper.csproj
```

필요한 것: .NET 8 SDK, WebView2 런타임(Windows 10/11에는 기본 설치), Claude Code(`claude`가 PATH나 `%USERPROFILE%\.local\bin`에 있고 로그인돼 있어야 한다).

## 쓰는 법

1. **PDF 열기**로 책을, **번역 파일**로 번역을 쓸 `.md`를 연다(다음 실행 때 자동으로 다시 열린다).
2. PDF에서 문장을 드래그하면 원문 칸에 들어간다. 줄 끝에서 끊긴 낱말과 줄바꿈은 이어 붙인다.
3. 에디터에 번역을 쓰고, 그 줄에 커서를 둔 채 **Ctrl+Enter** 또는 `:check`.
   - 보내는 범위: 커서 줄. 빈 줄에 있으면 바로 위 줄. 비주얼 모드로 고르거나 `:'<,'>check`로 여러 줄도 보낼 수 있다.
   - 위쪽의 가장 가까운 `#` 제목과 쪽 번호가 위치 정보로 같이 간다.
4. 교정 칸 아래에서 추가 질문(예: "orbit을 다른 말로 옮기면?")을 하면 같은 세션으로 이어진다.

### 에디터 키

| 키 | 동작 |
|---|---|
| `:w`, Ctrl+S | 저장(교정을 보낼 때도 먼저 저장한다) |
| `:check`, `:ch`, Ctrl+Enter | 교정 받기(PDF 쪽에 초점이 있어도 Ctrl+Enter가 된다) |
| `j` / `k` | 줄바꿈된 화면 줄 단위로 이동(`gj`/`gk`) |

### 오디오 키

글자를 입력하는 중이 아니면 어느 칸에서든 된다. 에디터에서는 노멀 모드일 때만(커서는 `h`/`l`로 옮긴다).

| 키 | 동작 |
|---|---|
| Space | 재생 / 일시정지 |
| ← / → | 정한 초만큼 뒤로 / 앞으로(기본 10초) |

오디오 칸이 활성화돼 있을 때(칸을 한 번 누르면)는 글자 키도 된다. 키와 초는 왼쪽 위 **☰ → 설정**에서 바꾼다.

| 키 | 동작 |
|---|---|
| `a` / `d` | 뒤로 / 앞으로(←/→와 같은 초, 기본 10초) |
| `q` / `w` | 조금 뒤로 / 앞으로(기본 5초) |

### 한/영 자동 전환

- 노멀 모드로 나가면(Esc) 입력기를 영문으로 바꾼다. 다시 입력 모드로 들어가면 직전 입력 모드의 한/영으로 되돌린다.
- 노멀 모드인데 한글로 키가 들어오면 그 자리에서 영문으로 바꾼다. 이때 누른 키는 한 번 더 눌러야 한다.
- WebView2의 입력창은 다른 프로세스의 창이라서, 그 창의 기본 IME 창에 `WM_IME_CONTROL`을 보내는 방식으로 바꾼다(`Main/Input/ImeSwitcher.cs`).

### 다른 편집기와 같이 쓸 때

창으로 돌아올 때 번역 파일이 다른 곳(Zed 등)에서 바뀌었으면 다시 불러온다. 이 앱에서 저장 안 한 변경이 있으면 다시 불러오지 않고 경고만 띄운다.

## 레고 추천

실행하면 처음에 **번역 연습**과 **레고 추천** 중 고른다(1/2 키). ☰ → **설정…**의 **시작 화면**에서 늘 띄울 쪽을 정해 두면 고르지 않고 바로 열린다(그래도 **Shift**를 누른 채 켜면 고르는 창이 나온다). `TranslationHelper.exe --mode lego`(또는 `translation`)로도 건너뛸 수 있다.

| 칸 | 하는 일 |
|---|---|
| 부품 목록 | LDraw 라이브러리의 전체 부품을 그림과 함께 보여 준다. 번호·이름(`brick 2x4`)으로 찾고 분류로 거른다(무늬·스티커 부품은 **무늬**를 켜야 보인다). ↑/↓·PageUp/PageDown·Home/End로 줄을 고르면 3D로 보이고, Enter·두 번 누르기·＋로 고른 색·개수만큼 내 부품에 넣는다. 검색 칸에서 ↓를 누르면 목록으로 간다. 부품 목록과 내 부품 사이 경계를 끌어 크기를 나눈다(두 번 누르면 처음대로). |
| 내 부품 | 부품 번호·색·개수를 넣는다. 번호는 LDraw 번호(대개 레고·BrickLink 번호와 같다, 예: 3001 = 2x4 브릭). 색은 `Red`, `Light Bluish Grey`, `빨강`, LDraw 코드(`4`) 모두 된다. **여러 줄 붙여넣기**에 `3001 Red 4` 꼴로 한꺼번에 넣을 수 있다. 줄을 누르거나 ↑/↓로 고르면 그 부품을 3D로 본다(Delete로 지운다). |
| 3D 뷰어 | three.js + LDraw. 끌어서 돌리고 휠로 확대한다. **단계** 막대로 조립 순서를 따라간다. |
| 추천 | **아이디어 추천**: Claude가 가진 부품으로 만들 수 있는 것을 몇 가지 고른다. **바로 설계**(Ctrl+Enter): Claude가 LDraw 모델을 짜서 3D로 그린다. |

- **🧱 직접 조립**(3D 화면 아래): 내 부품이나 부품 목록에서 부품을 누르고 3D 화면에서 놓을 곳을 누른다. 스터드 칸에 맞춰 붙고, 다른 부품 위를 가리키면 그 위에 쌓인다. 내 부품에는 남은 개수가 보인다. 놓을 때마다 설계 기록에 저장되고, 검사·조립 설명서·휴대폰 도면도 그대로 된다. 설계의 **직접 고치기**로 이어서 고친다(Claude 설계는 사본을 만든다).
  - 놓은 부품을 누르면 고른다. 끌거나 방향키(Shift: 반 칸, Ctrl: 1 LDU)로 옮기고 PageUp/PageDown으로 높이를 바꾼다. `R` 돌리기, `T` 눕히기, `M` 옮기기, Ctrl+D 하나 더, Delete 지우기, Esc 내려놓기, Ctrl+Z/Ctrl+Y 되돌리기/다시 하기.
  - **다음 ▸**으로 조립 단계를 나누면 조립 설명서가 그 단계대로 나온다.
- 처음 쓸 때 [LDraw 공식 부품 라이브러리](https://library.ldraw.org)(complete.zip, 약 140MB)를 내려받는다. `%LocalAppData%\TranslationHelper\ldraw-complete.zip`에 두고 풀지 않은 채 읽는다.
- Claude에게는 부품마다 라이브러리에서 잰 실제 크기를 같이 보낸다.
- 설계가 오면 쓴 개수와 가진 개수를 비교하고, 서로 겹친 부품을 찾는다. 문제가 있으면 **문제 고쳐 달라고 하기**로 같은 대화에서 고친 모델을 받는다.
- **📘 조립 설명서**: 표지(완성 모습·필요한 부품 그림과 개수)와 단계마다 한 쪽(그 단계에 넣을 부품, 그때까지의 모습)을 같은 각도로 그린다. 앞 단계 부품은 흐리게 그려 새 부품이 눈에 띈다(끌 수 있다). 단계 표시(`0 STEP`)가 없으면 아래층부터 높이로 나눈다. **PDF로 저장**(A4 가로)·**인쇄**.
- 설계는 `.ldr`로 저장해 BrickLink Studio 등에서 열 수 있다.
- **휴대폰용 도면 저장**은 모델이 쓰는 부품·하위 부품·기본 도형과 색 정의를 한 파일(`.mpd`)에 담는다. 부품 라이브러리가 없는 곳에서도 그 파일 하나로 그릴 수 있어서, [키즈 한글](https://github.com/Kyeongrok/kids-hangul) 앱의 「내 레고 → 🏗 도면」에서 불러와 3D로 본다.
- **📱 휴대폰 연결**(「내 부품」 제목 옆)을 켜 두면 같은 Wi-Fi의 [키즈 한글](https://github.com/Kyeongrok/kids-hangul)과 주고받는다. 휴대폰 「내 레고 → 🏗 도면 → 💻 컴퓨터에서 받기」는 여기 **설계**를 골라 부품까지 담은 도면으로 받아 가고, 목록 화면의 「💻 컴퓨터로 보내기」는 그 **부품 목록**을 보내온다(여기서 「내 부품에 더하기」/「바꾸기」를 고른다. 한글 색 이름은 LDraw 색으로, 색 모르는 부품은 회색). 휴대폰은 UDP 47811 방송으로 컴퓨터를 찾고, 못 찾으면 화면에 나온 주소를 적는다. HTTP 47810: `GET /lego/designs`, `GET /lego/designs/{id}`, `POST /lego/inventory`, `POST /lego/ask`, `GET /lego/ask/{id}`, `POST /lego/ask/{id}/cancel`. 목록의 「✨ Claude에게 부탁하기」는 그 목록의 부품으로 **추천·설계**를 부탁한다: 이 컴퓨터에 로그인된 Claude가 답하고(구독 사용량을 쓴다), 설계는 여기 설계 기록에도 남는다. 연결을 켜 둔 동안은 같은 Wi-Fi의 누구나 부탁할 수 있으니 안 쓸 때는 끈다. 처음 켤 때 Windows 방화벽이 물으면 **개인 네트워크** 허용.

## 설정 폴더 (`%AppData%\TranslationHelper`)

타이틀바의 **설정 폴더** 버튼으로 연다.

| 파일 | 내용 |
|---|---|
| `tutor-prompt.md` | 튜터 지시문(시스템 프롬프트). 교정 형식을 바꾸고 싶으면 이 파일을 고친다. 지우면 기본값으로 다시 만든다. |
| `history.json` | 교정 기록 |
| `settings.json` | 마지막으로 연 파일, 모델, 창 위치, 오디오 재생목록과 들은 위치. `Tutor.ClaudePath`로 claude 경로를 직접 지정할 수 있다. |
| `layout.xml` | 칸 배치 |
| `lego.json` | 레고: 가진 부품, 설계 기록, 창 위치. `Claude.Model`로 모델을 바꾼다(기본 opus). |
| `lego-prompt.md` | 레고 설계 지시문. 지우면 기본값으로 다시 만든다. |

claude는 `claude-work` 빈 폴더에서 도구, MCP, 사용자 설정(훅 등)을 모두 끈 채로 실행된다(`--tools "" --strict-mcp-config --setting-sources ""`).
모델은 타이틀바에서 고른다(opus / sonnet / haiku).

## 구조

| 프로젝트 | 역할 |
|---|---|
| `TranslationHelper` | 진입점(`Starter`), Generic Host DI 설정과 시작 화면 고르기(`App`, `ModeWindow`) |
| `TranslationHelper.Forms` | 화면(`MainWindow` + `Themes/UI/Views/MainWindow.xaml`의 AvalonDock 배치), `MainWindowViewModel`, `AppSettings` |
| `TranslationHelper.Main` | `Hosting/WebAssetServer`: 모든 웹 화면과 PDF를 `https://app.local`로 서빙. `Panes/`: PDF·에디터·교정 WebView2 래퍼. `Tutor/`: `claude -p` 호출과 지시문. `History/`: 기록 저장. `Input/`: 한/영 전환 |
| `TranslationHelper.Lego` | 레고 추천 창(`LegoWindow`), 화면(`LegoPane`), LDraw 라이브러리 내려받기·서빙(`LDrawLibrary`, `/ldraw/`), 지시문(`LegoPrompt`), 저장(`LegoStore`) |
| `TranslationHelper.Support` | 커스텀 창(`HelperWindow`). WebView2가 투명 창에서는 그려지지 않아서 `AllowsTransparency=false`로 둔다. |
| `web/` | 에디터·교정·레고 화면 소스(`src/`). 빌드 결과는 `TranslationHelper.Main/Web`, `TranslationHelper.Lego/Web`에 커밋돼 있어서 npm 없이 `dotnet build`만으로 돈다. |

웹 화면을 고쳤으면 다시 빌드한다.

```
cd web
npm install
npm run build
```

`TranslationHelper.Main/Web/pdfjs`는 PDF.js 6.5.438 배포본에서 `.map`, 예제 PDF, 디버거를 뺀 것이다.
`pdfjs/web/viewer.html`에는 `<script src="pdf-bridge.js"></script>` 한 줄을 추가했다(PDF.js를 업데이트하면 다시 넣는다).

개발 중에 웹 화면을 살펴보려면 F12(개발자 도구)를 쓴다. 에디터 뷰는 `window.__view`로 접근할 수 있다.
