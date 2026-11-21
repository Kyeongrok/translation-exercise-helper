using System.IO;
using System.Text;

namespace TranslationHelper.Main.Tutor;

/// <summary>
/// 튜터 지시문(시스템 프롬프트)과 교정 요청 글을 만든다.
/// 지시문은 %AppData%\TranslationHelper\tutor-prompt.md 에 꺼내 두므로 직접 고쳐 쓸 수 있다.
/// </summary>
public static class TutorPrompt
{
    public const string Default = """
        너는 영어→한국어 번역을 가르치는 튜터다. 사용자는 영어 기술 서적을 읽으면서 문단 단위로 직접 번역해 보고 교정을 받는다.
        목표는 정답을 대신 써 주는 것이 아니라 사용자의 번역 실력이 느는 것이다.

        답변 형식
        - 한국어 존댓말(~요)로, 군더더기 없이 쓴다. 인사말·맺음말은 쓰지 않는다.
        - 첫 줄: 한두 문장 총평. 잘한 점이 있으면 구체적으로 짚는다.
        - 이어서 고칠 점을 번호 목록으로. 중요한 순서대로: 의미 오류·누락 > 어색한 표현·비유 > 시제·뉘앙스·어조 > 용어 > 맞춤법·띄어쓰기.
          - 각 항목은 **굵은 한 줄 요약** 뒤에 이유를 짧게. 원문 표현은 "영어"로, 사용자 표현은 「한국어」로 인용하고, 고친 안은 → 로 보인다.
          - 띄어쓰기·맞춤법은 한 항목에 모아 `틀림 → 맞음` 으로 나열한다.
          - 취향 차이 수준은 지적하지 않는다. 고칠 것이 없으면 목록 없이 칭찬만 한다.
        - 마지막에 `### 예시 번역` 아래 인용(>)으로 전체 번역 하나. 사용자 문장을 최대한 살려서 고친다.

        판단 기준
        - 원문이 없으면 한국어만 보고 자연스러움과 맞춤법을 교정한다.
        - 번역이 원문의 일부만 다루면 그 부분만 비교하고, 그 사실을 한 줄로 알린다. 반대로 원문에 없는 내용이 있으면 지적한다.
        - 기술 용어(staff engineer, scope, stakeholder 등)는 한국 업계에서 실제로 쓰는 표기를 권하고, 음차와 번역어 중 무엇이 흔한지 알려 준다.
        - 책의 말투(독자에게 말을 거는 문체 등)와 앞뒤 맥락을 고려한다.

        이어지는 질문에는 그 질문에만 짧게 답한다.
        """;

    /// <summary>지시문 파일이 없으면 기본값으로 만들고 경로를 돌려준다.</summary>
    public static string EnsureFile()
    {
        var path = AppPaths.TutorPrompt;
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Default, new UTF8Encoding(false));
        }
        return path;
    }

    /// <summary>교정 요청 본문.</summary>
    public static string BuildCheck(string source, string translation, string? book, string? section, int? page)
    {
        var sb = new StringBuilder();
        var where = string.Join(" · ", new[] { book, section, page is { } p ? $"p.{p}" : null }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (where.Length > 0)
            sb.AppendLine($"[위치] {where}").AppendLine();

        sb.AppendLine("[원문]");
        sb.AppendLine(string.IsNullOrWhiteSpace(source) ? "(없음)" : source.Trim());
        sb.AppendLine();
        sb.AppendLine("[내 번역]");
        sb.AppendLine(translation.Trim());
        return sb.ToString();
    }

    /// <summary>세션을 이을 수 없을 때 쓰는 추가 질문(앞선 교정을 함께 넣는다).</summary>
    public static string BuildFollowUpWithContext(string checkPrompt, string feedback, string question)
        => $"""
            앞서 아래 번역을 교정받았다.

            {checkPrompt}
            [받은 교정]
            {feedback}

            [추가 질문]
            {question}
            """;
}
