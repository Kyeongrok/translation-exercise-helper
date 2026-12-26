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
///   호스트 → 화면: init {inventory, designs, groups, library}, library {state, progress, error},
///                   claude-start {kind}, delta {text}, claude-done {kind, text, sessionId, error, cancelled}
///                   catalog-ready {error}
///   화면 → 호스트: ready, save-inventory {items}, save-designs {designs}, save-groups {groups}, download-library, ask {...}, cancel, catalog, export-model {fileName, content}, save-pdf {fileName}
///   호스트 → 화면(추가): pdf-done {path, error}, phone {on, addresses, error, sent},
///                         phone-inventory {from, items:[{part, name, color, qty}]}, pack {requestId, id}
///   화면 → 호스트(추가): phone {on} — 휴대폰(키즈 한글)과 주고받는 서버를 켜고 끈다,
///                         packed {requestId, content, error} — pack 에 대한 답(휴대폰용 도면 본문)
///   휴대폰의 부탁: 호스트 → 화면 phone-ask {id, kind, title, request, from, items}, phone-cancel {id}
///                  화면 → 호스트 phone-asked {id, ideas, designId, problems, error}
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
    public event Action<List<PartGroup>>? GroupsChanged;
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

    /// <summary>휴대폰으로 보내기 서버를 켜거나(true) 끄라는 요청.</summary>
    public event Action<bool>? PhoneRequested;

    public void Phone(bool on, IReadOnlyList<string> addresses, string? error = null, string? sent = null)
        => Post(new { type = "phone", on, addresses, error, sent });

    /// <summary>휴대폰이 보낸 부품 목록을 화면에 넘긴다(더할지 바꿀지는 화면이 묻는다).</summary>
    public void PhoneInventory(string from, IReadOnlyList<PhonePart> items) => Post(new
    {
        type = "phone-inventory",
        from,
        items = items.Select(i => new { part = i.Part, name = i.Name, color = i.Color, qty = i.Qty }),
    });

    /// <summary>휴대폰이 부탁한 추천·설계를 화면에 넘긴다. 답은 <see cref="PhoneAsked"/>.</summary>
    public void PhoneAsk(PhoneAsk ask) => Post(new
    {
        type = "phone-ask",
        id = ask.Id,
        kind = ask.Kind,
        title = ask.Title,
        request = ask.Request,
        from = ask.From,
        items = ask.Items.Select(i => new { part = i.Part, color = i.Color, qty = i.Qty }),
    });

    public void PhoneCancel(string id) => Post(new { type = "phone-cancel", id });

    /// <summary>휴대폰의 부탁이 끝났다: 부탁 id, 결과.</summary>
    public event Action<string, PhoneAskResult>? PhoneAsked;

    /// <summary>설계 하나를 휴대폰용 도면으로 만들어 달라고 한다. 답은 <see cref="Packed"/>.</summary>
    public void Pack(string requestId, string id) => Post(new { type = "pack", requestId, id });

    /// <summary>pack 에 대한 답: 요청 id, 본문(실패면 null).</summary>
    public event Action<string, string?>? Packed;

    public void Init(LegoStore store, string libraryState) => Post(new
    {
        type = "init",
        inventory = store.Inventory,
        designs = store.Designs,
        groups = store.Groups,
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
            case "save-groups":
                GroupsChanged?.Invoke(message.GetProperty("groups").Deserialize<List<PartGroup>>(Json) ?? []);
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
            case "phone":
                PhoneRequested?.Invoke(message.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True);
                break;
            case "packed":
                Packed?.Invoke(Str(message, "requestId"),
                    message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String ? content.GetString() : null);
                break;
            case "phone-asked":
                var error = Str(message, "error");
                PhoneAsked?.Invoke(Str(message, "id"), error.Length > 0
                    ? new PhoneAskResult("error", Error: error)
                    : new PhoneAskResult("done",
                        message.TryGetProperty("ideas", out var ideas) ? ideas.Deserialize<List<PhoneIdea>>(Json) : null,
                        Str(message, "designId") is { Length: > 0 } designId ? designId : null,
                        message.TryGetProperty("problems", out var count) && count.ValueKind == JsonValueKind.Number ? count.GetInt32() : null));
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
