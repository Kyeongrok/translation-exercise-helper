using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using TranslationHelper.Main.Hosting;

namespace TranslationHelper.Main.Panes;

/// <summary>PDF.js 뷰어. 드래그한 글(원문)과 지금 보는 쪽을 알려 준다.</summary>
public sealed class PdfPane : WebPane
{
    private const string EmptyPage =
        "<html><body style=\"margin:0;height:100vh;display:flex;align-items:center;justify-content:center;" +
        "background:#1e1e1e;color:#7f848e;font:14px 'Malgun Gothic',sans-serif\">" +
        "타이틀바의 <b style=\"margin:0 4px\">PDF 열기</b>로 책을 여세요.</body></html>";

    private readonly WebAssetServer _server;
    private CoreWebView2? _core;
    private string? _startUrl;

    public PdfPane(WebAssetServer server) : base(server) => _server = server;

    /// <summary>드래그한 원문(줄바꿈은 이어 붙임)과 쪽 번호.</summary>
    public event Action<string, int?>? SelectionChanged;

    public event Action<int>? PageChanged;

    /// <summary>PDF 를 다 불러왔을 때(쪽 수, 문서 제목).</summary>
    public event Action<int, string>? DocumentLoaded;

    /// <summary>PDF 쪽에서 Ctrl+Enter 를 눌렀을 때.</summary>
    public event Action? CheckRequested;

    public string? CurrentPath { get; private set; }

    protected override string StartUrl => _startUrl ?? "about:blank";

    protected override void OnInitialized(CoreWebView2 core)
    {
        _core = core;
        if (_startUrl is null)
            core.NavigationCompleted += ShowEmptyOnce;
    }

    private void ShowEmptyOnce(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        _core!.NavigationCompleted -= ShowEmptyOnce;
        if (CurrentPath is null)
            _core.NavigateToString(EmptyPage);
    }

    public void Open(string path)
    {
        if (!File.Exists(path))
            return;
        CurrentPath = path;
        var url = _server.SetPdf(path);
        if (_core is null)
            _startUrl = url; // 초기화 전이면 처음 띄울 때 연다.
        else
            Navigate(url);
    }

    protected override void OnMessage(string type, JsonElement message)
    {
        switch (type)
        {
            case "selection":
                SelectionChanged?.Invoke(Str(message, "text"), Int(message, "page"));
                break;
            case "page":
                if (Int(message, "page") is { } page)
                    PageChanged?.Invoke(page);
                break;
            case "loaded":
                DocumentLoaded?.Invoke(Int(message, "pages") ?? 0, Str(message, "title"));
                break;
            case "check":
                CheckRequested?.Invoke();
                break;
        }
    }
}
