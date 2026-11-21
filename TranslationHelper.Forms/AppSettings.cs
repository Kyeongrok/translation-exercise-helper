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

    public string LastPdfPath { get; set; } = "";
    public string LastMarkdownPath { get; set; } = "";

    /// <summary>번역 파일별 마지막 커서 줄. 다시 열면 그 줄로 간다.</summary>
    public Dictionary<string, int> MarkdownLines { get; set; } = [];

    public TutorOptions Tutor { get; set; } = new() { Model = "opus" };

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
