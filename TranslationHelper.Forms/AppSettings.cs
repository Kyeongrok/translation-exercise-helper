using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using TranslationHelper.Main;
using TranslationHelper.Main.Tutor;

namespace TranslationHelper.Forms;

/// <summary>사용자 설정. %AppData%\TranslationHelper\settings.json 에 저장해 다음 실행에도 유지한다.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>시작 창에서 마지막으로 고른 화면(translation, lego). 다음엔 그쪽에 초점을 둔다.</summary>
    public string LastMode { get; set; } = "translation";

    /// <summary>시작할 때 띄울 화면: ask(매번 고르기), translation(번역 연습), lego(레고 추천). Shift 를 누른 채 켜면 고르는 창이 나온다.</summary>
    public string StartMode { get; set; } = "ask";

    public string LastPdfPath { get; set; } = "";
    public string LastMarkdownPath { get; set; } = "";

    /// <summary>번역 파일별 마지막 커서 줄. 다시 열면 그 줄로 간다.</summary>
    public Dictionary<string, int> MarkdownLines { get; set; } = [];

    public TutorOptions Tutor { get; set; } = new() { Model = "opus" };

    /// <summary>오디오북 플레이어: 재생목록, 마지막 곡과 곡별 들은 위치, 음량, 속도.</summary>
    public AudioSettings Audio { get; set; } = new();

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1600;
    public double WindowHeight { get; set; } = 950;
    public bool WindowMaximized { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings), Options);
                if (loaded is not null)
                {
                    loaded.MarkdownLines ??= [];
                    loaded.Tutor ??= new TutorOptions();
                    loaded.Audio ??= new AudioSettings();
                    loaded.Audio.Playlist ??= [];
                    loaded.Audio.Positions ??= [];
                    return loaded;
                }
            }
        }
        catch
        {
            // 설정 파일이 없거나 깨졌으면 기본값으로 시작한다.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(AppPaths.Settings, JsonSerializer.Serialize(this, Options));
        }
        catch
        {
            // 저장 실패는 무시(이번 실행에만 적용된다).
        }
    }
}

public sealed class AudioSettings
{
    public List<string> Playlist { get; set; } = [];

    /// <summary>마지막으로 듣던 파일. 다음 실행 때 이 곡을 골라 두고 들은 위치부터 이어 듣는다.</summary>
    public string CurrentPath { get; set; } = "";

    /// <summary>파일별 마지막으로 들은 위치(초).</summary>
    public Dictionary<string, double> Positions { get; set; } = [];

    public double Volume { get; set; } = 80;
    public bool Muted { get; set; }
    public double Speed { get; set; } = 1.0;

    /// <summary>←/→, 뒤로/앞으로 키, ↺/↻ 버튼으로 한 번에 옮기는 초.</summary>
    public int SkipSeconds { get; set; } = 10;

    /// <summary>조금 뒤로/앞으로 키로 옮기는 초.</summary>
    public int FineSkipSeconds { get; set; } = 5;

    /// <summary>오디오 칸이 활성화돼 있을 때 쓰는 글자 단축키(WPF Key 이름).</summary>
    public string KeyBack { get; set; } = "A";
    public string KeyForward { get; set; } = "D";
    public string KeyFineBack { get; set; } = "Q";
    public string KeyFineForward { get; set; } = "W";

    /// <summary>true 면 ←/→ 가 어느 칸에서나 오디오 앞뒤 이동. false 면 오디오 칸에서만(다른 칸은 원래대로 커서 이동 등).</summary>
    public bool ArrowKeysEverywhere { get; set; }

    public string RepeatMode { get; set; } = "StopAfterList";
}
