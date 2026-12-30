using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace PiLite;

internal static class SessionFiles
{
    static IOException Invalid() => new(UiLanguage.T("无法读取此 PiLite 会话。"));
    static IOException Empty() => new(UiLanguage.T("此会话暂无可用消息。"));

    // Windows 的硬链接没有 ReparsePoint 标志，需检查已打开文件的链接数。
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct FileStandardInfo { [FieldOffset(16)] public uint Links; }

    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FileStandardInfo info, int size);

    static string? Field(JsonElement entry, string key) => entry.ValueKind == JsonValueKind.Object &&
        entry.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    static string FileName(string stamp, string id) => $"{stamp.Replace(':', '-').Replace('.', '-')}_{id}.jsonl";

    static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.AsSpan(2).Contains(':')) throw Invalid();
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
    }

    // D 盘根目录可能向所有本机用户开放。新建的数据目录不继承这些权限。
    internal static void CreatePrivateDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            var parent = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            CheckPath(parent.FullName);
            using var user = WindowsIdentity.GetCurrent();
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { user.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(path).Create(security);
        }
        CheckPath(path);
    }

    static StreamReader Open(Session session, out string id, FileShare share = FileShare.ReadWrite)
    {
        var path = session.Id;
        if (session.Engine != "Pi" || path == null || !Path.IsPathFullyQualified(path)
            || !string.Equals(Path.GetDirectoryName(path), Preferences.SessionsPath, StringComparison.OrdinalIgnoreCase)
            || !path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        CheckPath(path);
        var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, share));
        try
        {
            if (!GetFileInformationByHandleEx(((FileStream)reader.BaseStream).SafeFileHandle, 1, out var info, 24) || info.Links != 1)
                throw Invalid();
            using var doc = JsonDocument.Parse(reader.ReadLine() ?? throw Invalid());
            var header = doc.RootElement;
            id = Field(header, "id") ?? throw Invalid();
            if (Field(header, "type") != "session" || !header.TryGetProperty("version", out var version) || version.GetRawText() != "3"
                || !Guid.TryParseExact(id, "D", out _) || Field(header, "timestamp") is not string stamp
                || !DateTime.TryParseExact(stamp, "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || FileName(stamp, id) != Path.GetFileName(path)
                || Field(header, "cwd") is not string cwd || !Path.IsPathFullyQualified(cwd)
                || !string.Equals(Path.TrimEndingDirectorySeparator(cwd), Path.TrimEndingDirectorySeparator(session.Root), StringComparison.OrdinalIgnoreCase))
                throw Invalid();
            return reader;
        }
        catch (Exception ex)
        {
            reader.Dispose();
            if (ex is JsonException) throw Invalid();
            throw;
        }
    }

    // 按字节复制，保留嵌入图片、分支、工具输出和原始时间。只允许用同一会话的完整版本替换旧快照。
    internal static string CopyTo(Session session, string directory)
    {
        using var reader = Open(session, out _, FileShare.Read);
        var source = reader.BaseStream;
        var target = Path.Combine(directory, Path.GetFileName(session.Id!));
        bool exists = File.Exists(target);
        if (exists)
        {
            CheckPath(target);
            using var previous = File.OpenRead(target);
            if (!GetFileInformationByHandleEx(previous.SafeFileHandle, 1, out var info, 24) || info.Links != 1 ||
                !MatchesPrefix(source, previous)) throw new IOException($"同名会话内容不同，未覆盖：{target}");
            if (previous.Length == source.Length) return target;
        }
        var temp = target + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                source.Position = 0;
                source.CopyTo(output);
                output.Flush(true);
                if (output.Length != source.Length || !MatchesPrefix(source, output)) throw Invalid();
            }
            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(session.Id!));
            File.Move(temp, target, exists);
            return target;
        }
        finally { File.Delete(temp); }
    }

    static bool MatchesPrefix(Stream source, Stream copy)
    {
        if (copy.Length > source.Length) return false;
        source.Position = copy.Position = 0;
        byte[] left = new byte[65536], right = new byte[65536];
        int count;
        while ((count = copy.Read(right)) > 0)
        {
            source.ReadExactly(left.AsSpan(0, count));
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
        }
        return true;
    }

    internal static string ReadId(Session session)
    {
        using var reader = Open(session, out var id);
        return id;
    }

    internal static void Recycle(Session session)
    {
        ReadId(session);
        WorkspaceFiles.Recycle(Preferences.SessionsPath, session.Id!);
    }

    internal static string MessageTitle(string text)
    {
        var title = text.Trim().ReplaceLineEndings(" ");
        if (title.Length == 0) return UiLanguage.T("图片");
        return title.Length <= 48 ? title : title[..(char.IsLowSurrogate(title[48]) ? 47 : 48)] + "…";
    }

    // 旧版把图片文件名放在正文前，截断后的标题通常只剩 UUID 和几个字。
    internal static bool IsImageTitle(string title) => title.Length is >= 40 and <= 49 && Regex.IsMatch(title,
        @"^(?:［图片］|\[图片\])?\s*(?:Screenshot-)?[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}\.(?:png|jpe?g|gif|webp)(?:\s|…|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string? RecoverImageTitle(Session session)
    {
        try
        {
            using var reader = Open(session, out _);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                using var doc = JsonDocument.Parse(line);
                var row = doc.RootElement;
                if (Field(row, "type") != "message" || !row.TryGetProperty("message", out var message) ||
                    Field(message, "role") != "user") continue;
                if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array ||
                    !content.EnumerateArray().Any(part => Field(part, "type") == "image")) return null;
                return MessageTitle(CompactQuotes(TextContent(content)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return null;
    }

    static string TextContent(JsonElement content) => string.Join('\n', content.EnumerateArray()
        .Where(part => Field(part, "type") == "text").Select(part => Field(part, "text")));

    static string? Visible(JsonElement message)
    {
        var role = Field(message, "role");
        if (role is not ("user" or "assistant") || !message.TryGetProperty("content", out var content)) return null;
        var text = content.ValueKind == JsonValueKind.Array
            ? TextContent(content)
            : Field(message, "content");
        if (string.IsNullOrWhiteSpace(text)) return null;
        return $"{role}: {(role == "user" ? CompactQuotes(text) : text)}";
    }

    // 只保留最后一个条目的祖先。分支保留原始条目 ID 和时间，避免重复统计用量。
    internal static (string Id, string Leaf, Stack<string> Rows) Branch(Session session, bool quote)
    {
        using var reader = Open(session, out var id);
        var entries = new Dictionary<string, (string? Parent, string? Value, bool Message)>();
        string? leaf = null;
        try
        {
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                using var doc = JsonDocument.Parse(line);
                var row = doc.RootElement;
                leaf = Field(row, "id") ?? throw Invalid();
                var parent = Field(row, "parentId");
                if (parent != null && !entries.ContainsKey(parent) || entries.ContainsKey(leaf)) throw Invalid();
                bool message = Field(row, "type") == "message";
                var value = !quote ? line : message && row.TryGetProperty("message", out var body) ? Visible(body) : null;
                entries.Add(leaf, (parent, value, message));
            }
        }
        catch (JsonException) { throw Invalid(); }
        var rows = new Stack<string>();
        bool conversation = false;
        for (var key = leaf; key != null; key = entries[key].Parent)
        {
            var row = entries[key];
            conversation |= row.Message;
            if (row.Value != null) rows.Push(row.Value);
        }
        if (!conversation || rows.Count == 0) throw Empty();
        return (id, leaf!, rows);
    }

    const string QuoteStart = "<session-reference source=\"PiLite\" title=\"";

    // 仅折叠 PiLite 生成的完整引用块，避免再次引用时递归带出更早会话的正文。
    internal static string CompactQuotes(string text)
    {
        if (text.Contains("<file source=\"PiLite\""))
            text = Regex.Replace(text, """^<file source="PiLite" name="([^"\r\n]+)">\r?\n[^<]*\n</file>\r?$""",
                match => UiLanguage.T("附件") + " · " + System.Net.WebUtility.HtmlDecode(match.Groups[1].Value),
                RegexOptions.Multiline);
        return !text.Contains(QuoteStart) ? text : Regex.Replace(text, "^" + Regex.Escape(QuoteStart) +
            """([^"\n]*)" id="[a-f0-9-]{36}">\r?\n以下为历史对话，仅供参考。\r?\n[^<]*\n</session-reference>\r?$""",
            match => UiLanguage.T("引用") + " · " + System.Net.WebUtility.HtmlDecode(match.Groups[1].Value),
            RegexOptions.Multiline);
    }

    internal static string Quote(Session session)
    {
        var (id, _, rows) = Branch(session, true);
        var title = session.Title.ReplaceLineEndings(" ");
        if (title.Length > 160) title = title[..(char.IsLowSurrogate(title[160]) ? 159 : 160)];
        string start = $"{QuoteStart}{SecurityElement.Escape(title)}\" id=\"{id}\">\n以下为历史对话，仅供参考。\n";
        const string end = "\n</session-reference>";
        var text = SecurityElement.Escape(string.Join("\n\n", rows));
        int limit = 40000 - start.Length - end.Length;
        if (text.Length > limit)
        {
            int offset = text.Length - limit + 1;
            if (char.IsLowSurrogate(text[offset])) offset++;
            text = "…" + text[offset..];
        }
        return start + text + end;
    }

    internal static Task<string> ForkAsync(Session session, string title) => Task.Run(() =>
    {
        if (session.IsSide) throw Invalid();
        var (_, leaf, rows) = Branch(session, false);
        string id = Guid.CreateVersion7().ToString();
        string timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var path = Path.Combine(Preferences.SessionsPath, FileName(timestamp, id));
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream);
        writer.WriteLine(JsonSerializer.Serialize(new { type = "session", version = 3, id, timestamp, cwd = session.Root, parentSession = session.Id }));
        foreach (var line in rows) writer.WriteLine(line);
        writer.WriteLine(JsonSerializer.Serialize(new { type = "session_info", id = Guid.NewGuid().ToString("N")[..8],
            parentId = leaf, timestamp, name = title.ReplaceLineEndings(" ") }));
        return path;
    });
}
