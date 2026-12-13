using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TranslationHelper.Main.Hosting;

/// <summary>
/// 모든 WebView2 화면을 https://app.local 한 곳에서 내준다.
/// - /pdfjs, /editor, /feedback → 앱의 Web 폴더
/// - /book/{토큰}.pdf → 지금 연 PDF 파일
/// PDF.js 뷰어는 다른 출처의 파일을 열지 않으므로, PDF 도 같은 출처로 보이게 여기서 직접 응답한다.
/// </summary>
public sealed class WebAssetServer
{
    public const string Origin = "https://app.local";

    private static readonly Dictionary<string, string> Mime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".ftl"] = "text/plain; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".wasm"] = "application/wasm",
        [".pdf"] = "application/pdf",
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
        [".dat"] = "text/plain; charset=utf-8",
        [".ldr"] = "text/plain; charset=utf-8",
    };

    private readonly List<(string Prefix, Func<string, Stream?> Open)> _routes = [];

    private Task<CoreWebView2Environment>? _environment;
    private string? _pdfPath;
    private string _pdfToken = "";

    public Task<CoreWebView2Environment> GetEnvironmentAsync()
        => _environment ??= CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData);

    /// <summary>컨트롤을 초기화하고 app.local 요청을 이 서버가 받게 한다. 컨트롤이 화면 트리에 붙은 뒤 불러야 끝난다.</summary>
    public async Task<CoreWebView2> AttachAsync(WebView2 view)
    {
        await view.EnsureCoreWebView2Async(await GetEnvironmentAsync());
        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        core.AddWebResourceRequestedFilter($"{Origin}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => Respond(core, e);
        return core;
    }

    /// <summary>열 PDF 를 바꾸고 뷰어 주소를 돌려준다. 파일이 바뀌면 토큰도 바뀌어 캐시가 섞이지 않는다.</summary>
    public string SetPdf(string path)
    {
        _pdfPath = path;
        var stamp = $"{Path.GetFullPath(path)}|{File.GetLastWriteTimeUtc(path).Ticks}";
        _pdfToken = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(stamp)))[..16].ToLowerInvariant();
        var file = Uri.EscapeDataString($"/book/{_pdfToken}.pdf");
        return $"{Origin}/pdfjs/web/viewer.html?file={file}";
    }

    /// <summary>
    /// /{prefix}/... 요청을 open 에 맡긴다(예: 레고 부품 라이브러리 zip). open 은 prefix 뒤 경로를 받아 내용 스트림을, 없으면 null 을 돌려준다.
    /// </summary>
    public void MapRoute(string prefix, Func<string, Stream?> open)
        => _routes.Add(($"/{prefix.Trim('/')}/", open));

    public static string PageUrl(string name) => $"{Origin}/{name}/index.html";

    private void Respond(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var path = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath);
            foreach (var (prefix, open) in _routes)
            {
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                var content = open(path[prefix.Length..]);
                e.Response = content is null
                    ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                    : core.Environment.CreateWebResourceResponse(content, 200, "OK",
                        $"Content-Type: {Mime.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream")}\r\nCache-Control: max-age=86400");
                return;
            }

            var file = Resolve(path);
            if (file is null || !File.Exists(file))
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }

            var mime = Mime.GetValueOrDefault(Path.GetExtension(file), "application/octet-stream");
            var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            e.Response = core.Environment.CreateWebResourceResponse(
                stream, 200, "OK", $"Content-Type: {mime}\r\nCache-Control: no-cache");
        }
        catch (Exception ex)
        {
            e.Response = core.Environment.CreateWebResourceResponse(null, 500, "Error", "");
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private string? Resolve(string path)
    {
        if (path.StartsWith("/book/", StringComparison.Ordinal))
            return path == $"/book/{_pdfToken}.pdf" ? _pdfPath : null;

        // Web 폴더 밖으로 나가는 경로(../)는 막는다.
        var full = Path.GetFullPath(Path.Combine(AppPaths.WebRoot, path.TrimStart('/')));
        var root = Path.GetFullPath(AppPaths.WebRoot) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
