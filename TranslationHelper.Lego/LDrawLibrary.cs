using System.IO;
using System.IO.Compression;
using System.Net.Http;
using TranslationHelper.Main;

namespace TranslationHelper.Lego;

/// <summary>
/// LDraw 공식 부품 라이브러리. complete.zip(약 140MB)을 한 번 내려받아 풀지 않고 zip 에서 바로 읽는다.
/// 3D 뷰어(three.js LDrawLoader)는 https://app.local/ldraw/parts/3001.dat 처럼 요청한다.
/// </summary>
public sealed class LDrawLibrary : IDisposable
{
    public const string DownloadUrl = "https://library.ldraw.org/library/updates/complete.zip";

    private readonly object _lock = new();
    private ZipArchive? _zip;
    private Dictionary<string, ZipArchiveEntry>? _entries;

    public bool IsReady
    {
        get
        {
            lock (_lock)
                return TryOpen();
        }
    }

    /// <summary>"parts/3001.dat" 같은 라이브러리 안 경로(대소문자·역슬래시 무시)의 내용. 없으면 null.</summary>
    public Stream? Open(string path)
    {
        var key = Normalize(path);
        lock (_lock)
        {
            if (!TryOpen() || !_entries!.TryGetValue(key, out var entry))
                return null;
            // zip 항목 스트림은 여러 스레드에서 같이 못 쓰므로 메모리로 옮겨 넘긴다.
            var copy = new MemoryStream((int)Math.Min(entry.Length, int.MaxValue));
            using (var s = entry.Open())
                s.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
    }

    /// <summary>라이브러리를 내려받는다. progress 는 0~1. 끝나면 바로 쓸 수 있다.</summary>
    public async Task DownloadAsync(IProgress<double> progress, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.LDrawZip)!);
        var temp = AppPaths.LDrawZip + ".part";
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
        using (var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var source = await response.Content.ReadAsStreamAsync(token);
            await using var target = File.Create(temp);
            var buffer = new byte[1 << 16];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, token)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, n), token);
                read += n;
                if (total > 0)
                    progress.Report((double)read / total);
            }
        }

        lock (_lock)
        {
            CloseZip();
            File.Move(temp, AppPaths.LDrawZip, overwrite: true);
            if (!TryOpen())
                throw new InvalidDataException("내려받은 라이브러리를 열 수 없습니다.");
        }
    }

    private bool TryOpen()
    {
        if (_zip is not null)
            return true;
        if (!File.Exists(AppPaths.LDrawZip))
            return false;
        try
        {
            var zip = ZipFile.OpenRead(AppPaths.LDrawZip);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                // zip 안 경로는 ldraw/parts/3001.dat 모양이다. 앞의 ldraw/ 를 떼고 찾는다.
                var name = entry.FullName.Replace('\\', '/');
                if (name.StartsWith("ldraw/", StringComparison.OrdinalIgnoreCase))
                    name = name[6..];
                if (name.Length > 0 && !name.EndsWith('/'))
                    entries[name] = entry;
            }
            _zip = zip;
            _entries = entries;
            return true;
        }
        catch
        {
            // 받다 만 파일 등. 다시 내려받게 한다.
            return false;
        }
    }

    private static string Normalize(string path)
        => path.Replace('\\', '/').TrimStart('/');

    private void CloseZip()
    {
        _zip?.Dispose();
        _zip = null;
        _entries = null;
    }

    public void Dispose()
    {
        lock (_lock)
            CloseZip();
    }
}
