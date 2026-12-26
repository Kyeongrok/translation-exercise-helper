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

/// <summary>내 부품 중 일부를 묶은 그룹. Keys 는 "부품번호(소문자)|색코드".</summary>
public sealed class PartGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Keys { get; set; } = [];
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

    /// <summary>그룹 부품만으로 만든 설계면 그 그룹 이름과 그때의 부품 key. 검사할 때 이 부품만 가진 것으로 본다.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupName { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? GroupKeys { get; set; }

    /// <summary>휴대폰이 부탁한 설계면 그 목록 이름과 부품. 검사할 때 내 부품 대신 이 부품을 가진 것으로 본다.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PhoneList { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<InventoryItem>? PhoneParts { get; set; }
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
    public List<PartGroup> Groups { get; set; } = [];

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
                loaded.Groups ??= [];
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
