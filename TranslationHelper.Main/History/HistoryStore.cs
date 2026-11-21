using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TranslationHelper.Main.History;

/// <summary>교정 기록을 %AppData%\TranslationHelper\history.json 에 쌓는다(최신이 앞).</summary>
public sealed class HistoryStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        // 한글을 \uXXXX 로 바꾸지 않아야 파일을 직접 열어 봐도 읽힌다.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public List<HistoryEntry> Load()
    {
        try
        {
            if (File.Exists(AppPaths.History))
                return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(AppPaths.History), Options) ?? [];
        }
        catch
        {
            // 깨진 기록 파일은 옆에 남겨 두고 새로 시작한다.
            TryBackup();
        }
        return [];
    }

    public void Save(IEnumerable<HistoryEntry> entries)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            var temp = AppPaths.History + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(entries.ToList(), Options));
            File.Move(temp, AppPaths.History, overwrite: true);
        }
        catch
        {
            // 저장 실패는 다음 저장 때 다시 시도된다.
        }
    }

    private static void TryBackup()
    {
        try
        {
            File.Copy(AppPaths.History, AppPaths.History + $".broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
        }
        catch
        {
            // 무시
        }
    }
}
