using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using TranslationHelper.Main;
using TranslationHelper.Main.Hosting;
using TranslationHelper.Main.Panes;

namespace TranslationHelper.Lego;

/// <summary>화면이 보낸 Claude 요청. Kind 는 ideas(아이디어 추천), design(설계), fix(이어서 고치기).</summary>
public sealed record LegoAsk(
    string Kind, string Title, string Request, string SessionId, IReadOnlyList<PartInfo> Parts, IReadOnlyList<string> Problems);

/// <summary>
/// 레고 화면(부품 목록 + 3D 뷰어 + 추천). 화면과 주고받는 메시지:
///   호스트 → 화면: init {inventory, designs, library}, library {state, progress, error},
///                   claude-start {kind}, delta {text}, claude-done {kind, text, sessionId, error, cancelled}
///                   catalog-ready {error}
///   화면 → 호스트: ready, save-inventory {items}, save-designs {designs}, download-library, ask {...}, cancel, catalog, export-model {fileName, content}, save-pdf {fileName}
///   호스트 → 화면(추가): pdf-done {path, error}
/// </summary>
public sealed class LegoPane : WebPane
{
    public LegoPane(WebAssetServer server, LDrawLibrary library) : base(server)
    {
        // 부품 파일과 색 정의(LDConfig.ldr)는 내려받은 zip 에서 바로 내준다.
        server.MapRoute("ldraw", library.Open);
        // 부품 목록은 화면이 catalog 를 보내면 만들어(처음 한 번 1~2초) 두고, 여기서 파일로 내준다.
        server.MapRoute("lego-api", path => path == "parts.json" && File.Exists(AppPaths.LDrawCatalog)
            ? new FileStream(AppPaths.LDrawCatalog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
            : null);
    }

    protected override string StartUrl => WebAssetServer.PageUrl("lego");

    public event Action? Ready;
    public event Action<List<InventoryItem>>? InventoryChanged;
    public event Action<List<LegoDesign>>? DesignsChanged;
    public event Action? DownloadRequested;
    public event Action<LegoAsk>? AskRequested;
    public event Action? CancelRequested;
    public event Action? CatalogRequested;

    /// <summary>조립 설명서를 PDF로 저장해 달라는 요청: 기본 파일 이름.</summary>
    public event Action<string>? SavePdfRequested;

    /// <summary>지금 화면(조립 설명서가 열려 있으면 인쇄용 모양으로 그 책자만)을 A4 가로 PDF로 저장한다.</summary>
    public async Task<bool> PrintToPdfAsync(string path)
    {
        if (Core is not { } core)
            return false;
        var settings = core.Environment.CreatePrintSettings();
        settings.Orientation = CoreWebView2PrintOrientation.Landscape;
        settings.ShouldPrintBackgrounds = true;
        settings.ShouldPrintHeaderAndFooter = false;
        settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = 0;
        settings.PageWidth = 11.69;  // A4 가로(인치)
        settings.PageHeight = 8.27;
        return await core.PrintToPdfAsync(path, settings);
    }

    public void PdfDone(string? path, string? error) => Post(new { type = "pdf-done", path, error });

    /// <summary>휴대폰용 도면(.mpd)을 저장해 달라는 요청: 기본 파일 이름, 내용.</summary>
    public event Action<string, string>? ExportRequested;

    /// <summary>부품 목록이 준비됐다(화면은 /lego-api/parts.json 을 받는다). 실패면 error.</summary>
    public void CatalogReady(string? error) => Post(new { type = "catalog-ready", error });

    public void Init(LegoStore store, string libraryState) => Post(new
    {
        type = "init",
        inventory = store.Inventory,
        designs = store.Designs,
        library = libraryState,
    });

    public void Library(string state, double progress = 0, string? error = null)
        => Post(new { type = "library", state, progress, error });

    public void ClaudeStart(string kind) => Post(new { type = "claude-start", kind });

    public void Delta(string text) => Post(new { type = "delta", text });

    public void ClaudeDone(string kind, string text, string? sessionId, string? error, bool cancelled)
        => Post(new { type = "claude-done", kind, text, sessionId, error, cancelled });

    protected override void OnMessage(string type, JsonElement message)
    {
        switch (type)
        {
            case "ready":
                Ready?.Invoke();
                break;
            case "save-inventory":
                InventoryChanged?.Invoke(message.GetProperty("items").Deserialize<List<InventoryItem>>(Json) ?? []);
                break;
            case "save-designs":
                DesignsChanged?.Invoke(message.GetProperty("designs").Deserialize<List<LegoDesign>>(Json) ?? []);
                break;
            case "download-library":
                DownloadRequested?.Invoke();
                break;
            case "cancel":
                CancelRequested?.Invoke();
                break;
            case "catalog":
                CatalogRequested?.Invoke();
                break;
            case "save-pdf":
                SavePdfRequested?.Invoke(Str(message, "fileName"));
                break;
            case "export-model":
                ExportRequested?.Invoke(Str(message, "fileName"), Str(message, "content"));
                break;
            case "ask":
                AskRequested?.Invoke(new LegoAsk(
                    Str(message, "kind"),
                    Str(message, "title"),
                    Str(message, "request"),
                    Str(message, "sessionId"),
                    message.TryGetProperty("parts", out var parts) ? parts.Deserialize<List<PartInfo>>(Json) ?? [] : [],
                    message.TryGetProperty("problems", out var problems) ? problems.Deserialize<List<string>>(Json) ?? [] : []));
                break;
        }
    }
}
