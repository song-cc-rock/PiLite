using System.Text.RegularExpressions;

namespace PiLite;

// 仅解析文本；渲染和悬停时不访问磁盘、网络或系统协议处理程序。
internal sealed record LinkTarget(string Address, Uri? Web, int Line = 0, int Column = 0)
{
    static readonly Regex Position = new(@"(?:#L(?<line>\d+)(?:C(?<column>\d+)|-L?\d+)?|:(?<line>\d+)(?::(?<column>\d+))?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Device = new(@"(?:^|[\\/])(?:CON|NUL|AUX|PRN|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|[\\/]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex FileName = new(@"\.[a-z0-9]{1,12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static LinkTarget? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 8192 || raw.Any(char.IsControl)) return null;
        if (raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length != 0) return null;
            try { _ = uri.IdnHost; }
            catch (UriFormatException) { return null; }
            return new(uri.AbsoluteUri, uri);
        }

        int line = 0, column = 0;
        var match = Position.Match(raw);
        if (match.Success)
        {
            int.TryParse(match.Groups["line"].Value, out line);
            int.TryParse(match.Groups["column"].Value, out column);
            raw = raw[..match.Index];
        }
        else if (raw.IndexOf('#') is int hash && hash >= 0) raw = raw[..hash];
        if (raw.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) raw = raw[8..];
        string path = Uri.UnescapeDataString(raw).Replace('/', '\\');
        if (path.Length > 3 && path[0] == '\\' && path[2] == ':') path = path[1..];
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('\\') || path.Any(char.IsControl) ||
            path.IndexOfAny(['<', '>', '|', '"', '?', '*']) >= 0 || Device.IsMatch(path)) return null;
        // 排除 UNC、设备路径、驱动器相对路径、备用数据流及非文件协议。
        if (path.Contains(':') && (!Path.IsPathFullyQualified(path) || path.AsSpan(2).Contains(':'))) return null;
        return new(path, null, line, column);
    }

    public static LinkTarget? InlineCode(string text)
    {
        var target = Parse(text);
        if (target == null || target.Web != null) return target;
        if (text.Contains(' ') && !Path.IsPathFullyQualified(target.Address)) return null;
        if (!FileName.IsMatch(target.Address)) return null;
        if (target.Line > 0 || target.Address.Contains('\\')) return target;
        return Path.GetExtension(target.Address).ToLowerInvariant() is
            ".md" or ".cs" or ".csproj" or ".js" or ".ts" or ".json" or ".py" or ".xaml" or ".txt" or ".html" or ".css" or ".yml" ? target : null;
    }

    public string Suffix => Line <= 0 ? "" : $":{Line}" + (Column > 0 ? $":{Column}" : "");
}
