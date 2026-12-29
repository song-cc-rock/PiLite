using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PiLite;

internal static class GitPatch
{
    public sealed record Row(string Kind, string Text, int? Before = null, int? After = null);

    public static Task<string> StatusAsync(string root, string relative, CancellationToken token) =>
        Run(root, token, "status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all", "--", relative);

    public static async Task<List<Row>> ReadAsync(string root, string relative, CancellationToken token)
    {
        var status = await StatusAsync(root, relative, token);
        List<Row> rows = [];
        string[] args = ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-renames"];
        // 暂存区和工作树分别比较，避免同一行先改后还原时双方的变更互相抵消。
        if (status.Length >= 2 && status[0] is not (' ' or '?'))
            Append(rows, "已暂存", await Run(root, token, [.. args, "--cached", "--", relative]));
        if (status.Length >= 2 && status[1] is not (' ' or '?'))
            Append(rows, "未暂存", await Run(root, token, [.. args, "--", relative]));
        if (status.StartsWith("?? ") || status.Contains("\0?? "))
            Append(rows, "未跟踪", await Run(root, token, [.. args, "--no-index", "--", "/dev/null", relative]));
        return rows;
    }

    static void Append(List<Row> rows, string title, string patch)
    {
        if (patch.Length == 0) return;
        rows.Add(new("@", UiLanguage.T(title)));
        int before = 1, after = 1;
        bool hunk = false;
        using var lines = new StringReader(patch);
        while (lines.ReadLine() is { } line)
        {
            if (rows.Count >= 30000) throw new IOException(UiLanguage.T("变更过大，请在终端查看。"));
            if (line.StartsWith("@@ "))
            {
                var match = Regex.Match(line, @"^@@ -(\d+)(?:,\d+)? \+(\d+)");
                int previous = before;
                hunk = match.Success && int.TryParse(match.Groups[1].Value, out before) && int.TryParse(match.Groups[2].Value, out after);
                if (hunk)
                {
                    if (before > previous)
                        rows.Add(new("@", string.Format(UiLanguage.T("⋯  {0} 行未改动"), before - previous)));
                    continue;
                }
            }
            if (!hunk && (line.StartsWith("diff --git ") || line.StartsWith("index ") || line.StartsWith("--- ") || line.StartsWith("+++ "))) continue;
            rows.Add((hunk && line.Length > 0 ? line[0] : '@') switch
            {
                '+' => new("+", line, null, after++),
                '-' => new("-", line, before++),
                ' ' => new(" ", line, before++, after++),
                _ => new("@", line)
            });
        }
    }

    static async Task<string> Run(string root, CancellationToken token, params string[] args)
    {
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo("git.exe")
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "--literal-pathspecs", "--no-optional-locks", "-c", "core.fsmonitor=false" }
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = info };
        try { process.Start(); }
        catch (Win32Exception ex) { throw new IOException(UiLanguage.T("无法读取 Git 变更。"), ex); }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var output = new StringBuilder();
            char[] buffer = new char[8192];
            int n;
            while ((n = await process.StandardOutput.ReadAsync(buffer, timeout.Token)) != 0)
            {
                if (output.Length + n > 2 * 1024 * 1024) throw new IOException(UiLanguage.T("变更过大，请在终端查看。"));
                output.Append(buffer, 0, n);
            }
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            if (process.ExitCode == 0 || process.ExitCode == 1 && args.Contains("--no-index")) return output.ToString();
            throw new IOException(UiLanguage.T("无法读取 Git 变更。"));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException(UiLanguage.T("无法读取 Git 变更。"));
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
        }
    }
}
