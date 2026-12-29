using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace PiLite;

internal sealed class WorkspaceIndex(string root)
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> Generated = new(Names)
    {
        "node_modules", ".next", "dist", "build", "__pycache__", ".turbo", ".cache",
        "coverage", ".pytest_cache", ".mypy_cache", "target", "vendor"
    };
    readonly Dictionary<string, string> changes = new(Names);
    readonly HashSet<string> changedFolders = new(Names);
    readonly HashSet<string> ignored = new(Names);
    bool git;

    public IReadOnlyDictionary<string, string> Changes => changes;
    public string? Status(string path) => changes.GetValueOrDefault(path) ?? (changedFolders.Contains(path) ? "." : null);

    public static Task<WorkspaceIndex> LoadAsync(string root, CancellationToken token) => Task.Run(async () =>
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var index = new WorkspaceIndex(root);
        if (!index.CanList(root)) return index;
        var prefix = (await Git(root, token, "rev-parse", "--show-prefix"))?.TrimEnd('\r', '\n');
        if (prefix == null) return index;
        // Git 的机器格式始终相对仓库根目录。一次取得完整变更和忽略项，不对每个文件单独启动 Git。
        var output = await Git(root, token, "status", "--porcelain=v1", "-z", "--untracked-files=all",
            "--ignored=matching", "--ignore-submodules=all", "--renames", "--", ".");
        if (output == null) return index;
        index.git = true;
        var rows = output.Split('\0');
        for (int i = 0; i < rows.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            string row = rows[i];
            if (row.Length < 4) continue;
            string pair = row[..2];
            bool rename = pair.Contains('R') || pair.Contains('C');
            if (rename) i++; // -z 的下一项是原路径。
            if (!row.AsSpan(3).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = row[(3 + prefix.Length)..].TrimEnd('/');
            if (relative.Length == 0) { index.git = false; continue; }
            if (relative.Split('/').Any(part => part == ".." || Excluded(part)) || Path.IsPathRooted(relative)) continue;
            string path = Path.GetFullPath(relative, root);
            if (pair == "!!") { index.ignored.Add(path); continue; }
            var file = new FileInfo(path);
            if (row.EndsWith('/') || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            index.changes[path] = pair == "??" ? "?" : pair.Contains('U') || pair is "DD" or "AA" ? "C"
                : pair.Contains('D') ? "D" : rename ? "R" : pair.Contains('A') ? "A" : "M";
            for (var parent = Path.GetDirectoryName(path); parent != null && !Names.Equals(parent, root); parent = Path.GetDirectoryName(parent))
                if (!index.changedFolders.Add(parent)) break;
        }
        return index;
    }, token);

    public Task<(int Added, int Deleted)?> GetStatsAsync(CancellationToken token) => Task.Run<(int, int)?>(async () =>
    {
        if (!git) return null;
        if (changes.Count == 0) return (0, 0);
        // 相对 HEAD 统计净变化，避免同一行先暂存再修改时被重复计算。
        var output = await Git(root, token, "-c", "diff.autoRefreshIndex=false", "diff", "--numstat", "-z",
            "--relative", "--find-renames", "--no-ext-diff", "--no-textconv", "--no-color", "--ignore-submodules=all", "HEAD", "--", ".");
        if (output == null && await Git(root, token, "rev-parse", "--revs-only", "HEAD") != "") return null;
        int added = 0, deleted = 0;
        var rows = (output ?? "").Split('\0');
        for (int i = 0; i < rows.Length - 1; i++)
        {
            token.ThrowIfCancellationRequested();
            var fields = rows[i].Split('\t', 3);
            // 重命名的第三列为空，随后两项是原路径和新路径。二进制的行数为 "-"。
            string path = fields[2].Length == 0 ? rows[i += 2] : fields[2];
            if (!changes.ContainsKey(Path.GetFullPath(path, root)) ||
                !int.TryParse(fields[0], out var plus) || !int.TryParse(fields[1], out var minus)) continue;
            added += plus;
            deleted += minus;
        }

        // 未跟踪文件以及首次提交前的所有文件，按 Pi-Web 的 256 KiB 文本预览上限读取。
        const int limit = 256 * 1024;
        byte[]? buffer = null;
        foreach (var (path, status) in changes)
        {
            token.ThrowIfCancellationRequested();
            if (output != null && status != "?") continue;
            try
            {
                if (!CanList(Path.GetDirectoryName(path)!) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
                using var file = File.OpenRead(path);
                long length = file.Length;
                if (length is 0 or > limit) continue;
                buffer ??= new byte[limit];
                var bytes = buffer.AsSpan(0, (int)length);
                file.ReadExactly(bytes);
                if (!bytes.Contains((byte)0)) added += bytes.Count((byte)'\n') + (bytes[^1] == '\n' ? 0 : 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return (added, deleted);
    }, token);

    static async Task<string?> Git(string root, CancellationToken token, params string[] args)
    {
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo("git.exe")
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "--no-optional-locks", "-c", "core.fsmonitor=false" }
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(true);
                token.ThrowIfCancellationRequested();
                return null;
            }
            await error;
            return process.ExitCode == 0 ? await output : null;
        }
        catch (Win32Exception) { return null; }
    }

    static bool Excluded(string name) => Names.Equals(name, ".git") || Names.Equals(name, ".DS_Store");

    bool CanList(string directory)
    {
        string relative = Path.GetRelativePath(root, directory);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(@"..\")) return false;
        for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
        {
            if (Excluded(dir.Name) || !dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if (Names.Equals(Path.TrimEndingDirectorySeparator(dir.FullName), root)) return true;
        }
        return false;
    }

    IEnumerable<(FileSystemInfo Entry, bool Hidden)> Entries(string directory, bool showHidden, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanList(directory)) yield break;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (Excluded(item.Name)) continue;
            bool hidden = git ? ignored.Contains(item.FullName) : Generated.Contains(item.Name) || Names.Equals(item.Extension, ".pyc");
            if (!hidden || showHidden) yield return (item, hidden);
        }
    }

    public Task<IReadOnlyList<(FileSystemInfo Entry, bool Hidden)>> ListAsync(string directory, bool showHidden, CancellationToken token)
        => Task.Run<IReadOnlyList<(FileSystemInfo, bool)>>(() => Entries(directory, showHidden, token)
            .OrderBy(item => item.Entry is FileInfo).ThenBy(item => item.Entry.Name, Names).ToList(), token);

    public Task<IReadOnlyList<FileInfo>> SearchAsync(string query, bool showHidden, CancellationToken token)
        => Task.Run<IReadOnlyList<FileInfo>>(() =>
    {
        query = query.Trim().Replace('/', Path.DirectorySeparatorChar);
        if (query.Length == 0) return [];
        var queue = new Queue<string>();
        queue.Enqueue(root);
        var matches = new List<FileInfo>();
        while (matches.Count < 100 && queue.TryDequeue(out var directory))
        {
            foreach (var (entry, _) in Entries(directory, showHidden, token))
            {
                if (entry is DirectoryInfo) queue.Enqueue(entry.FullName);
                else if (Path.GetRelativePath(root, entry.FullName).Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add((FileInfo)entry);
                    if (matches.Count >= 100) break;
                }
            }
        }
        return matches.OrderByDescending(file => file.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ThenBy(file => file.FullName, Names).ToList();
    }, token);
}
