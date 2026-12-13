using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace TranslationHelper.Main.Tutor;

/// <summary>claude 한 번 호출한 결과.</summary>
public sealed record TutorReply(string Text, string? SessionId, string? Error, bool Cancelled)
{
    public bool Ok => Error is null && !Cancelled;
}

/// <summary>claude 를 어디서 찾고 어떤 모델로 부를지.</summary>
public sealed class TutorOptions
{
    /// <summary>비워 두면 PATH 와 %USERPROFILE%\.local\bin 에서 찾는다.</summary>
    public string ClaudePath { get; set; } = "";

    /// <summary>opus, sonnet, haiku 또는 정확한 모델 ID. 비우면 claude 기본값.</summary>
    public string Model { get; set; } = "";
}

/// <summary>
/// Claude Code 를 헤드리스(claude -p)로 불러 교정을 받는다. API 키 없이 지금 로그인된 구독으로 돈다.
/// 도구·MCP·사용자 설정(훅 등)은 모두 끄고, 튜터 지시문만 시스템 프롬프트로 준다.
/// 답은 stream-json 으로 받아 글자가 오는 대로 넘긴다.
/// </summary>
public sealed class ClaudeTutor
{
    /// <param name="systemPromptFile">시스템 프롬프트 파일. 비우면 번역 튜터 지시문(tutor-prompt.md).</param>
    public async Task<TutorReply> AskAsync(
        string prompt, string? resumeSessionId, TutorOptions options, IProgress<string> onText, CancellationToken token,
        string? systemPromptFile = null)
    {
        var claude = FindClaude(options.ClaudePath);
        if (claude is null)
            return new TutorReply("", null, "claude 를 찾지 못했습니다. Claude Code 를 설치하거나 설정에서 경로를 지정하세요.", false);

        var start = new ProcessStartInfo
        {
            WorkingDirectory = AppPaths.ClaudeWork,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (claude.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            // npm 으로 깐 claude 는 .cmd 라 cmd 로 띄워야 한다.
            start.FileName = "cmd.exe";
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add(claude);
        }
        else
        {
            start.FileName = claude;
        }

        foreach (var arg in new[]
                 {
                     "-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
                     "--tools", "", "--strict-mcp-config", "--setting-sources", "",
                     "--system-prompt-file", systemPromptFile ?? TutorPrompt.EnsureFile(),
                 })
            start.ArgumentList.Add(arg);
        if (!string.IsNullOrWhiteSpace(options.Model))
        {
            start.ArgumentList.Add("--model");
            start.ArgumentList.Add(options.Model.Trim());
        }
        if (!string.IsNullOrEmpty(resumeSessionId))
        {
            start.ArgumentList.Add("--resume");
            start.ArgumentList.Add(resumeSessionId);
        }
        // Claude Code 안에서 앱을 띄웠을 때 중첩 실행으로 막히지 않게 한다.
        start.Environment.Remove("CLAUDECODE");
        start.Environment.Remove("CLAUDE_CODE_ENTRYPOINT");

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return new TutorReply("", null, $"claude 실행 실패: {ex.Message}", false);
        }

        using var cancel = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { /* 이미 끝남 */ }
        });

        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.StandardInput.WriteAsync(prompt);
        process.StandardInput.Close();

        var text = new StringBuilder();
        string? sessionId = null;
        string? resultText = null;
        string? error = null;
        var streamedThisMessage = false;

        while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            if (line.Length == 0 || line[0] != '{')
                continue;
            JsonElement root;
            try
            {
                root = JsonDocument.Parse(line).RootElement;
            }
            catch (JsonException)
            {
                continue;
            }

            if (root.TryGetProperty("session_id", out var sid) && sid.ValueKind == JsonValueKind.String)
                sessionId = sid.GetString();

            switch (root.TryGetProperty("type", out var t) ? t.GetString() : null)
            {
                case "stream_event" when IsTopLevel(root):
                    var ev = root.GetProperty("event");
                    var evType = ev.TryGetProperty("type", out var et) ? et.GetString() : null;
                    if (evType == "message_start")
                        streamedThisMessage = false;
                    else if (evType == "content_block_delta"
                             && ev.GetProperty("delta") is var delta
                             && delta.TryGetProperty("type", out var dt) && dt.GetString() == "text_delta")
                    {
                        var piece = delta.GetProperty("text").GetString() ?? "";
                        streamedThisMessage = true;
                        text.Append(piece);
                        onText.Report(piece);
                    }
                    break;

                case "assistant" when IsTopLevel(root) && !streamedThisMessage:
                    // 조각 스트리밍이 안 오는 버전이면 메시지 단위로 받는다.
                    foreach (var block in root.GetProperty("message").GetProperty("content").EnumerateArray())
                    {
                        if (block.TryGetProperty("type", out var bt) && bt.GetString() == "text")
                        {
                            var whole = block.GetProperty("text").GetString() ?? "";
                            text.Append(whole);
                            onText.Report(whole);
                        }
                    }
                    break;

                case "result":
                    resultText = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                    if (root.TryGetProperty("is_error", out var isErr) && isErr.ValueKind == JsonValueKind.True)
                        error = string.IsNullOrWhiteSpace(resultText) ? "claude 가 오류를 돌려줬습니다." : resultText;
                    break;
            }
        }

        await process.WaitForExitAsync(CancellationToken.None);
        if (token.IsCancellationRequested)
            return new TutorReply(text.ToString(), sessionId, null, true);

        if (error is null && resultText is null && text.Length == 0)
        {
            var err = (await stderr).Trim();
            error = string.IsNullOrEmpty(err) ? $"claude 가 응답 없이 끝났습니다(종료 코드 {process.ExitCode})." : err;
        }

        var final = text.Length > 0 ? text.ToString() : resultText ?? "";
        return new TutorReply(final, sessionId, error, false);
    }

    private static bool IsTopLevel(JsonElement root)
        => !root.TryGetProperty("parent_tool_use_id", out var p) || p.ValueKind == JsonValueKind.Null;

    public static string? FindClaude(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? configured : null;

        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));

        foreach (var name in new[] { "claude.exe", "claude.cmd" })
            foreach (var dir in dirs)
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), name);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch (ArgumentException)
                {
                    // PATH 에 잘못된 글자가 있으면 건너뛴다.
                }
            }
        return null;
    }
}
