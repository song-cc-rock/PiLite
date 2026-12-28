using System.IO;

namespace PiLite;

internal static class FileSuggestions
{
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        ".hg", ".svn", ".vs", "node_modules", "bin", "obj", "target", "dist", "build", "__pycache__", ".venv"
    };

    public static string[] Find(string root, string query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        query = query.Replace('\\', '/');
        if (!Path.IsPathFullyQualified(root) || Path.GetFullPath(root).StartsWith(@"\\") || query.StartsWith('/') || query.Contains(':')) return [];
        if (query.StartsWith("./")) query = query[2..];
        var parts = query.Split('/');
        if (parts.Contains("..")) return [];
        string term = parts[^1];
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        // 限制每次输入的扫描量；大型仓库可继续输入子目录缩小范围。
        int remaining = 16000;
        IEnumerable<FileSystemInfo> Entries(DirectoryInfo folder)
        {
            foreach (var item in folder.EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                if (--remaining < 0) yield break;
                if (item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase) || item is DirectoryInfo && Skip.Contains(item.Name)) continue;
                yield return item;
            }
        }

        var matches = new List<FileSystemInfo>();
        try
        {
            var start = new DirectoryInfo(root);
            if (!start.Exists || start.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
            // 只进入上一级实际列出的目录，避免把用户输入的路径直接交给文件系统。
            foreach (var part in parts[..^1])
            {
                var next = Entries(start).OfType<DirectoryInfo>().FirstOrDefault(d => d.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
                if (next == null) return [];
                start = next;
            }
            var queue = new Queue<DirectoryInfo>();
            queue.Enqueue(start);
            while (remaining > 0 && queue.TryDequeue(out var folder))
            {
                token.ThrowIfCancellationRequested();
                foreach (var item in Entries(folder))
                {
                    if (item.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) matches.Add(item);
                    if (term.Length != 0 && item is DirectoryInfo child) queue.Enqueue(child);
                }
                if (matches.Count >= 20) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return matches.OrderBy(item => !item.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase))
            .ThenBy(item => item is FileInfo).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Take(20).Select(item => Path.GetRelativePath(root, item.FullName).Replace('\\', '/') + (item is DirectoryInfo ? "/" : "")).ToArray();
    }
}
