using System.IO;
using System.Text;
using TranslationHelper.Main;

namespace TranslationHelper.Lego;

/// <summary>화면이 보내 주는 부품 정보. 크기는 라이브러리에서 실제로 읽은 값(LDU)이다.</summary>
public sealed record PartInfo(
    string Part, int Color, string ColorName, int Qty, string Description, double[]? Min, double[]? Max);

/// <summary>
/// 레고 설계 지시문(시스템 프롬프트)과 요청 글을 만든다.
/// 지시문은 %AppData%\TranslationHelper\lego-prompt.md 에 꺼내 두므로 직접 고쳐 쓸 수 있다.
/// </summary>
public static class LegoPrompt
{
    public const string Default = """
        너는 레고 디자이너이자 LDraw 형식 전문가다. 사용자가 가진 부품 목록만으로 만들 수 있는 모델을 제안하고 설계한다.
        한국어 존댓말(~요)로, 인사말·맺음말 없이 짧게 쓴다.

        ## 부품 제한
        - 목록에 있는 부품 번호와 색만, 적힌 개수 이하로 쓴다. 이것이 가장 중요한 규칙이다.
        - 모든 부품을 다 쓸 필요는 없다. 모양이 그럴듯하고 실제로 조립 가능한 것이 우선이다.

        ## LDraw 좌표
        - 부품 한 줄: `1 <색코드> x y z a b c d e f g h i <부품번호>.dat`. a~i 는 3x3 회전 행렬(행 우선), 회전 없으면 `1 0 0 0 1 0 0 0 1`.
        - 단위는 LDU. 스터드 간격 20, 브릭 높이 24, 플레이트 높이 8, 스터드 높이 4.
        - **-Y 가 위쪽**이다. 위로 쌓을수록 y 가 작아진다(음수).
        - 브릭·플레이트의 원점은 윗면 가운데다. 몸통은 원점에서 +Y(아래)로 높이만큼 내려가고, 스터드는 윗면에서 -Y 로 4 만큼 솟는다.
          예) 바닥 브릭을 y=0 에 두면 그 위 브릭은 y=-24, 그 위 플레이트는 y=-32.
        - 부품마다 min/max(스터드 포함 크기)가 목록에 주어진다. 이 값으로 위치를 계산한다.
          예) 3001(Brick 2x4)은 x -40~40, z -20~20 이라 긴 쪽이 X 축이다. Y 축으로 90° 돌리면(`0 0 1 0 1 0 -1 0 0`) 긴 쪽이 Z 축이 된다.
        - x, z 는 스터드 격자(20 의 배수, 홀수 폭 부품은 10 어긋남)에 맞춘다. 부품끼리 겹치면 안 되고, 위층 부품은 아래층 스터드에 걸쳐 있어야 떨어지지 않는다.
        - 층을 엇갈려 쌓아(이음매를 겹치지 않게) 튼튼하게 만든다.

        ## 출력
        - 설계를 요청받으면: 두세 줄 설명 뒤에 ```ldraw 코드 블록 하나로 모델 전체를 낸다.
          - 첫 줄 `0 <모델 이름>`, 이어서 `0 Name: model.ldr`.
          - 아래층부터 위로, 층(또는 의미 있는 덩어리)마다 `0 STEP` 줄로 조립 단계를 나눈다.
          - 줄마다 따로 주석을 달지 않는다.
        - 고쳐 달라는 요청에는 지적된 문제를 고친 모델 **전체**를 다시 ```ldraw 블록으로 낸다.
        """;

    /// <summary>지시문 파일이 없으면 기본값으로 만들고 경로를 돌려준다.</summary>
    public static string EnsureFile()
    {
        var path = AppPaths.LegoPrompt;
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Default);
        }
        return path;
    }

    public static string Ideas(IReadOnlyList<PartInfo> parts, string request)
    {
        var sb = new StringBuilder();
        AppendParts(sb, parts);
        sb.AppendLine();
        sb.AppendLine(string.IsNullOrWhiteSpace(request)
            ? "이 부품으로 만들 수 있는 모델 아이디어를 4~6개 추천해 줘."
            : $"이 부품으로 만들 수 있는 모델 아이디어를 4~6개 추천해 줘. 바라는 것: {request.Trim()}");
        sb.AppendLine("부품이 충분해서 실제로 그럴듯하게 만들 수 있는 것만 고른다. 설계(LDraw)는 아직 쓰지 않는다.");
        sb.AppendLine("다른 말 없이 ```json 코드 블록 하나로만 답한다. 형식:");
        sb.AppendLine("""[{"title": "짧은 이름", "description": "한두 문장. 어떤 부품을 어디에 쓰는지", "difficulty": "쉬움|보통|어려움", "parts": [{"part": "3001", "color": 4, "qty": 2}]}]""");
        sb.AppendLine("parts 에는 그 모델에 쓸 주요 부품(목록에 있는 번호·색 코드, 대략의 개수)을 많이 쓰는 순서로 4~10개 적는다.");
        return sb.ToString();
    }

    public static string Design(IReadOnlyList<PartInfo> parts, string title, string request)
    {
        var sb = new StringBuilder();
        AppendParts(sb, parts);
        sb.AppendLine();
        var what = string.Join(" — ", new[] { title, request }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
        sb.AppendLine(what.Length > 0
            ? $"이 부품으로 다음 모델을 설계해 줘: {what}"
            : "이 부품으로 만들 수 있는 가장 그럴듯한 모델 하나를 골라 설계해 줘.");
        return sb.ToString();
    }

    public static string Fix(IReadOnlyList<string> problems, string request)
    {
        var sb = new StringBuilder();
        if (problems.Count > 0)
        {
            sb.AppendLine("앱이 방금 모델을 검사했더니 문제가 있었어:");
            foreach (var p in problems)
                sb.AppendLine($"- {p}");
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(request))
            sb.AppendLine($"요청: {request.Trim()}");
        sb.AppendLine("고친 모델 전체를 ```ldraw 블록으로 다시 내 줘.");
        return sb.ToString();
    }

    private static void AppendParts(StringBuilder sb, IReadOnlyList<PartInfo> parts)
    {
        sb.AppendLine("## 가진 부품");
        sb.AppendLine("부품번호 | 이름 | 색(코드) | 개수 | 크기 min~max (x, y, z; LDU, 스터드 포함)");
        foreach (var p in parts)
        {
            var size = p.Min is { Length: 3 } && p.Max is { Length: 3 }
                ? $"({F(p.Min[0])}, {F(p.Min[1])}, {F(p.Min[2])}) ~ ({F(p.Max[0])}, {F(p.Max[1])}, {F(p.Max[2])})"
                : "알 수 없음";
            sb.AppendLine($"{p.Part} | {p.Description} | {p.ColorName}({p.Color}) | {p.Qty} | {size}");
        }
    }

    private static string F(double v) => Math.Round(v, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
