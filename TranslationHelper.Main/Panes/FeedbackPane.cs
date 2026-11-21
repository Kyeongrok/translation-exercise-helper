using System.Text.Json;
using TranslationHelper.Main.History;
using TranslationHelper.Main.Hosting;

namespace TranslationHelper.Main.Panes;

/// <summary>교정 결과(마크다운)와 이어지는 질문을 보여 주는 화면.</summary>
public sealed class FeedbackPane(WebAssetServer server) : WebPane(server)
{
    protected override string StartUrl => WebAssetServer.PageUrl("feedback");

    /// <summary>아래 입력칸에서 보낸 추가 질문.</summary>
    public event Action<string>? AskRequested;

    /// <summary>중지 버튼.</summary>
    public event Action? CancelRequested;

    public void Show(HistoryEntry entry) => Post(new
    {
        type = "show",
        entry = new
        {
            entry.Source,
            entry.Translation,
            entry.Section,
            entry.Page,
            entry.Feedback,
            followUps = entry.FollowUps.Select(f => new { f.Question, f.Answer }),
        },
    });

    public void AskStart(string question) => Post(new { type = "ask-start", question });

    public void Delta(string text) => Post(new { type = "delta", text });

    public void SetBusy(bool busy) => Post(new { type = "busy", busy });

    public void Error(string message) => Post(new { type = "error", message });

    protected override void OnMessage(string type, JsonElement message)
    {
        switch (type)
        {
            case "ask":
                AskRequested?.Invoke(Str(message, "text"));
                break;
            case "cancel":
                CancelRequested?.Invoke();
                break;
        }
    }
}
