using System.IO;

namespace TranslationHelper.Main;

/// <summary>앱이 쓰는 폴더와 파일 위치를 한곳에 모은다.</summary>
public static class AppPaths
{
    /// <summary>%AppData%\TranslationHelper: 설정, 기록, 튜터 지시문, 창 배치.</summary>
    public static string Data { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TranslationHelper");

    /// <summary>WebView2 사용자 폴더. PDF.js 가 책마다 마지막 쪽·배율을 여기(localStorage)에 기억한다.</summary>
    public static string WebViewData { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TranslationHelper", "WebView2");

    /// <summary>claude 를 띄우는 작업 폴더. 다른 프로젝트의 CLAUDE.md 가 끼어들지 않게 빈 폴더를 쓴다.</summary>
    public static string ClaudeWork => Ensure(Path.Combine(Data, "claude-work"));

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string History => Path.Combine(Data, "history.json");
    public static string Layout => Path.Combine(Data, "layout.xml");
    public static string TutorPrompt => Path.Combine(Data, "tutor-prompt.md");

    /// <summary>레고: 부품 목록·설계 기록·설정.</summary>
    public static string Lego => Path.Combine(Data, "lego.json");

    /// <summary>레고 설계 지시문(시스템 프롬프트). 직접 고쳐 쓸 수 있다.</summary>
    public static string LegoPrompt => Path.Combine(Data, "lego-prompt.md");

    /// <summary>LDraw 공식 부품 라이브러리(complete.zip). 처음 쓸 때 내려받아 풀지 않고 그대로 읽는다.</summary>
    public static string LDrawZip { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TranslationHelper", "ldraw-complete.zip");

    /// <summary>LDraw 라이브러리에서 뽑은 부품 목록(번호·이름·분류). zip 이 바뀌면 다시 만든다.</summary>
    public static string LDrawCatalog { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TranslationHelper", "ldraw-parts.json");

    /// <summary>앱과 함께 배포되는 웹 화면 폴더(bin\...\Web).</summary>
    public static string WebRoot { get; } = Path.Combine(AppContext.BaseDirectory, "Web");

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
