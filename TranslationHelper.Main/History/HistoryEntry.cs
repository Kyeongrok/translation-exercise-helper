using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace TranslationHelper.Main.History;

/// <summary>교정 한 번(원문, 내 번역, 받은 교정, 이어진 질문). 기록 목록에 바로 묶으려고 변경 알림을 낸다.</summary>
public sealed class HistoryEntry : INotifyPropertyChanged
{
    private string _feedback = "";
    private bool _isRunning;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public string PdfPath { get; set; } = "";
    public int? Page { get; set; }
    public string MarkdownPath { get; set; } = "";
    public int Line { get; set; }
    public string Section { get; set; } = "";
    public string Book { get; set; } = "";

    public string Source { get; set; } = "";
    public string Translation { get; set; } = "";

    public string Feedback
    {
        get => _feedback;
        set { _feedback = value; OnChanged(); }
    }

    /// <summary>claude 세션. 추가 질문을 같은 대화로 잇는 데 쓴다.</summary>
    public string? SessionId { get; set; }

    public List<FollowUp> FollowUps { get; set; } = [];

    /// <summary>지금 답을 받는 중인지(저장하지 않음).</summary>
    [JsonIgnore]
    public bool IsRunning
    {
        get => _isRunning;
        set { _isRunning = value; OnChanged(); }
    }

    [JsonIgnore]
    public string Preview => OneLine(string.IsNullOrWhiteSpace(Source) ? Translation : Source, 90);

    [JsonIgnore]
    public string TranslationPreview => OneLine(Translation, 90);

    [JsonIgnore]
    public string When => CreatedAt.Date == DateTime.Today ? CreatedAt.ToString("HH:mm") : CreatedAt.ToString("MM-dd HH:mm");

    private static string OneLine(string text, int max)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= max ? flat : flat[..max] + "…";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class FollowUp
{
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
}
