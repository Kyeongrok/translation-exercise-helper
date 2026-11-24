using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using TranslationHelper.Main.Hosting;
using TranslationHelper.Main.Input;

namespace TranslationHelper.Main.Panes;

/// <summary>번역을 쓰는 Vim 에디터(CodeMirror 6). 파일 읽기·쓰기는 호스트가 하고 에디터는 글만 다룬다.</summary>
public sealed class EditorPane(WebAssetServer server) : WebPane(server)
{
    protected override string StartUrl => WebAssetServer.PageUrl("editor");

    /// <summary>:w 또는 Ctrl+S (전체 글, 커서 줄).</summary>
    public event Action<string, int>? SaveRequested;

    /// <summary>:check 또는 Ctrl+Enter (보낼 번역, 위쪽 제목, 시작 줄).</summary>
    public event Action<string, string, int>? CheckRequested;

    /// <summary>Vim 모드가 바뀌었거나 에디터가 초점을 얻었을 때(normal, insert, visual, replace).</summary>
    public event Action<string>? ModeChanged;

    public event Action<bool>? DirtyChanged;

    /// <summary>노멀 모드인데 한글 입력기로 키가 들어왔을 때.</summary>
    public event Action? ImeOffRequested;

    /// <summary>빈 화면의 "파일 열기" 버튼.</summary>
    public event Action? OpenFileRequested;

    /// <summary>빈 화면의 "새로 만들기" 버튼.</summary>
    public event Action? NewFileRequested;

    public void Load(string text, int line) => Post(new { type = "load", text, line });

    public void NotifySaved() => Post(new { type = "saved" });

    public void Toast(string text) => Post(new { type = "toast", text });

    /// <summary>버튼·단축키로 교정을 요청하면 에디터가 커서 문단을 골라 check 로 돌려준다.</summary>
    public void RequestCheck() => Post(new { type = "request-check" });

    /// <summary>창을 닫기 전 저장: 에디터가 save 로 전체 글을 돌려준다.</summary>
    public void RequestSave() => Post(new { type = "request-save" });

    // 한/영 상태는 페이지가 직접 알 수 없어서 호스트가 주기적으로 읽어 알려 준다(커서 색).
    private readonly DispatcherTimer _imeTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool? _korean;

    protected override void OnInitialized(CoreWebView2 core)
    {
        _imeTimer.Tick += (_, _) => PollIme();
        _imeTimer.Start();
    }

    private void PollIme()
    {
        // 다른 앱이 앞에 있으면 그 앱의 입력기를 읽게 되므로 건너뛴다.
        if (Window.GetWindow(View) is not { IsActive: true })
            return;
        if (ImeSwitcher.GetMode() is not { } mode)
            return;
        var korean = (mode & ImeSwitcher.NativeBit) != 0;
        if (korean == _korean)
            return;
        _korean = korean;
        Post(new { type = "ime", korean });
    }

    public void Focus()
    {
        View.Focus();
        Post(new { type = "focus" });
    }

    protected override void OnMessage(string type, JsonElement message)
    {
        switch (type)
        {
            case "save":
                SaveRequested?.Invoke(Str(message, "text"), Int(message, "line") ?? 1);
                break;
            case "check":
                CheckRequested?.Invoke(Str(message, "text"), Str(message, "section"), Int(message, "line") ?? 1);
                break;
            case "mode":
                ModeChanged?.Invoke(Str(message, "mode"));
                break;
            case "dirty":
                DirtyChanged?.Invoke(Bool(message, "dirty"));
                break;
            case "ime-off":
                ImeOffRequested?.Invoke();
                break;
            case "open-file":
                OpenFileRequested?.Invoke();
                break;
            case "new-file":
                NewFileRequested?.Invoke();
                break;
        }
    }
}
