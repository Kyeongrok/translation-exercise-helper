using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using TranslationHelper.Main;
using TranslationHelper.Main.Tutor;

namespace TranslationHelper.Lego;

/// <summary>가진 부품 한 줄. Part 는 LDraw 부품 번호(대개 레고·BrickLink 번호와 같다), Color 는 LDraw 색 코드.</summary>
public sealed class InventoryItem
{
    public string Part { get; set; } = "";
    public int Color { get; set; }
    public int Qty { get; set; }
}

/// <summary>Claude 가 설계한 모델 하나.</summary>
public sealed class LegoDesign
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Request { get; set; } = "";
    public string Explanation { get; set; } = "";

    /// <summary>LDraw(.ldr) 본문.</summary>
    public string Ldraw { get; set; } = "";

    /// <summary>이어서 고쳐 달라고 할 때 쓰는 claude 세션.</summary>
    public string SessionId { get; set; } = "";

    public DateTime CreatedAt { get; set; }
}

/// <summary>레고 화면의 저장 데이터. %AppData%\TranslationHelper\lego.json.</summary>
public sealed class LegoStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public List<InventoryItem> Inventory { get; set; } = [];
    public List<LegoDesign> Designs { get; set; } = [];

    public TutorOptions Claude { get; set; } = new() { Model = "opus" };

    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1500;
    public double WindowHeight { get; set; } = 900;
    public bool WindowMaximized { get; set; }

    public static LegoStore Load()
    {
        try
        {
            if (File.Exists(AppPaths.Lego)
                && JsonSerializer.Deserialize<LegoStore>(File.ReadAllText(AppPaths.Lego), Options) is { } loaded)
            {
                loaded.Inventory ??= [];
                loaded.Designs ??= [];
                loaded.Claude ??= new TutorOptions();
                return loaded;
            }
        }
        catch
        {
            // 없거나 깨졌으면 빈 상태로 시작한다.
        }
        return new LegoStore();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(AppPaths.Lego, JsonSerializer.Serialize(this, Options));
        }
        catch
        {
            // 저장 실패는 무시(이번 실행에만 남는다).
        }
    }
}
