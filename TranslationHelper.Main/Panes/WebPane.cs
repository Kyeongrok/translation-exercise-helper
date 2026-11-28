using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using TranslationHelper.Main.Hosting;

namespace TranslationHelper.Main.Panes;

/// <summary>
/// WebView2 하나로 된 화면. 페이지가 ready 를 보내기 전에 보낸 메시지는 모아 뒀다가 ready 뒤에 보낸다.
/// 메시지는 {type: "...", ...} 모양의 JSON 이다.
/// </summary>
public abstract class WebPane
{
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly WebAssetServer _server;
    private readonly List<string> _pending = [];
    private CoreWebView2? _core;
    private bool _ready;

    protected WebPane(WebAssetServer server)
    {
        _server = server;
        View = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x1E, 0x1E, 0x1E) };
    }

    /// <summary>창 배치(도킹) 안에 넣을 컨트롤.</summary>
    public WebView2 View { get; }

    /// <summary>처음 띄울 주소.</summary>
    protected abstract string StartUrl { get; }

    public async Task InitializeAsync()
    {
        if (_core is not null)
            return;
        _core = await _server.AttachAsync(View);
        _core.WebMessageReceived += OnWebMessage;
        // 새로 고침하거나 다른 문서로 가면 ready 를 다시 기다린다.
        _core.NavigationStarting += (_, _) => _ready = false;
        OnInitialized(_core);
        _core.Navigate(StartUrl);
    }

    protected virtual void OnInitialized(CoreWebView2 core) { }

    protected void Navigate(string url) => _core?.Navigate(url);

    protected void Post(object message)
    {
        var json = JsonSerializer.Serialize(message, Json);
        if (_ready && _core is not null)
            _core.PostWebMessageAsJson(json);
        else
            _pending.Add(json);
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement message;
        try
        {
            message = JsonDocument.Parse(e.WebMessageAsJson).RootElement;
        }
        catch (JsonException)
        {
            return;
        }

        var type = message.TryGetProperty("type", out var t) ? t.GetString() : null;
        if (type == "ready")
        {
            _ready = true;
            foreach (var json in _pending)
                _core!.PostWebMessageAsJson(json);
            _pending.Clear();
        }

        // 어느 화면에서든(글자 입력 중이 아닐 때) Space 는 오디오 재생/일시정지, ←/→ 는 앞뒤 이동이다.
        if (type == "media")
        {
            MediaKeyPressed?.Invoke(Str(message, "action"));
            return;
        }

        if (type is not null)
            OnMessage(type, message);
    }

    /// <summary>화면 안에서 오디오 키를 눌렀을 때: "toggle"(Space), "back"(←), "forward"(→).</summary>
    public event Action<string>? MediaKeyPressed;

    protected abstract void OnMessage(string type, JsonElement message);

    protected static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    protected static int? Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    protected static bool Bool(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
