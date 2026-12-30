using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PiLite;

internal sealed class Session
{
    public required string Root { get; init; }
    public string Engine { get; init; } = "Pi";
    public bool IsSide { get; init; }
    public bool Independent { get; set; }
    internal bool IsArchive => Engine == "Codex";
    // 旧会话未记录审批模式，不能按新会话的默认值自动提权。
    internal const string NewApproval = "full";
    [System.Text.Json.Serialization.JsonInclude]
    internal string Approval { get; set => field = value is "full" or "ask" or "auto" ? value : "ask"; } = "auto";
    internal bool OutsideScope { get; set; }
    public string? Id { get; set; }
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string Title { get; set; } = "新任务";
    public bool Pinned { get; set; }
    public bool Unread { get; set; }
    public bool CompletedUnread { get; set; }
    internal string? BackgroundError { get; set; }
    internal bool Compacting { get; set; }
    internal CompactionNotice? Compaction { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

internal sealed record ModelInfo(string Id, string Name, int? ContextWindow)
{
    internal bool SupportsImages { get; init; } = true;

    internal static ModelInfo[] ForDisplay(IEnumerable<ModelInfo> models, IEnumerable<string>? custom = null)
    {
        static (string Family, (int, int, int, DateOnly) Order) Release(string id)
        {
            var suffix = Regex.Match(id, @"-(20[0-9]{2}-?[0-9]{2}-?[0-9]{2})$");
            if (DateOnly.TryParseExact(suffix.Groups[1].Value.Replace("-", ""), "yyyyMMdd", out var date))
                id = id[..suffix.Index];
            // 只认系列名后的首个版本，避免把 256k、70b 等规格当成版本号。
            var version = Regex.Match(id, @"^(\D+)([0-9]{1,2})(?:[.-]([0-9]{1,2}))?(?:\.([0-9]+))?(?=o?(?:[-_:/]|$))");
            int.TryParse(version.Groups[2].Value, out var major);
            int.TryParse(version.Groups[3].Value, out var minor);
            int.TryParse(version.Groups[4].Value, out var patch);
            return (version.Success ? version.Groups[1].Value : id, (major, minor, patch, date));
        }

        IEnumerable<ModelInfo> Sort(IGrouping<string, ModelInfo> group)
        {
            if (custom?.Contains(group.Key) == true) return group;
            bool openai = group.Key is "openai" or "openai-codex";
            return group.Where(m => !openai || !m.Id.EndsWith("-healthcare", StringComparison.Ordinal))
                .Select(m => (Model: m, Release: Release(m.Id[(m.Id.IndexOf('/') + 1)..])))
                .GroupBy(item => openai ? "" : item.Release.Family, StringComparer.OrdinalIgnoreCase)
                .SelectMany(family => family.OrderByDescending(item => item.Release.Order))
                .Select(item => item.Model);
        }

        return models.GroupBy(m => m.Id.Split('/', 2)[0]).SelectMany(Sort).ToArray();
    }
}

internal sealed record Provider(string Id, string Name, string Endpoint, string Api, string[] Models, byte[]? ProtectedKey,
    byte[]? ProtectedHeaders = null)
{
    internal bool Custom => Api is not ("api_key" or "oauth" or "pi");
    // 密钥与当前 Windows 用户及目标地址绑定，切换地址时不能沿用旧密钥。
    public static byte[] Encrypt(string url, string key) => ProtectedData.Protect(
        Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(url), DataProtectionScope.CurrentUser);
    public string Decrypt(byte[] value) => Encoding.UTF8.GetString(ProtectedData.Unprotect(
        value, Encoding.UTF8.GetBytes(Endpoint), DataProtectionScope.CurrentUser));
}

internal sealed record FontSettings(string Face = "", int FaceWeight = 400, string Mono = "", int MonoWeight = 400,
    int Size = 14, int Width = 820);

internal sealed class Preferences
{
    internal static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiLite");
    static readonly string Location = Path.Combine(DirectoryPath, "state.json");
    internal static string SessionsPath = Path.Combine(DirectoryPath, "sessions");
    // 记录最后一次成功切换的路径。修改工作目录时不能让运行中的 Agent 和索引分属两处。
    public string? SessionDirectory { get; set; }
    internal static readonly string CatalogPath = Path.Combine(DirectoryPath, "models-store.json");
    public string ChatDirectory { get; set; } = "";
    public int RetentionDays { get; set; }
    internal static string DefaultChatDirectory => Directory.Exists(@"D:\") && new DriveInfo("D").DriveType == DriveType.Fixed
        ? @"D:\PiLite" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } docs
            ? Path.Combine(docs, "PiLite") : Path.Combine(DirectoryPath, "workspaces");
    internal string ChatRoot => string.IsNullOrWhiteSpace(ChatDirectory) ? DefaultChatDirectory : ChatDirectory;
    public string DefaultProvider { get; set; } = "";
    public bool ImportPi { get; set; }
    internal bool HasProviders => ImportPi || Providers.Count != 0;
    public string? DefaultModel { get; set; }
    public bool SystemProxy { get; set; } = true;
    public string ThemeName { get; set; } = Theme.System;
    public FontSettings Fonts { get; set; } = new();
    public string ProxyUrl { get; set; } = "";
    public bool CtrlEnter { get; set; }
    public bool QueueWhileBusy { get; set; }
    public bool? AutoCompaction { get; set; }
    public bool ExpandSteps { get; set; }
    public bool ExpandThinking { get; set; }
    public bool SelectionMenu { get; set; }
    public bool ShowInput { get; set; }
    public bool ShowOutput { get; set; }
    public bool ShowCache { get; set; }
    public bool ShowCost { get; set; }
    public bool ShowContext { get; set; }
    public bool SteerAll { get; set; }
    public bool FollowAll { get; set; }
    public bool CacheMiss { get; set; }
    public bool CacheWarm { get; set; }
    public bool CompactionCost { get; set; }
    public bool DroppedReasoning { get; set; }
    public bool FilesTab { get; set; }
    public double? FilesHeight { get; set; }
    static readonly string[] DefaultTools = ["read", "edit", "write", "bash"];
    public string[] Tools { get; set; } = [.. DefaultTools];
    public string[] WebTools { get; set; } = ["web_search", "web_fetch"];
    internal IEnumerable<string> EnabledTools => Tools.Concat(WebTools);
    public SubagentSettings Subagents { get; set; } = new();
    public bool UsePowerShell { get; set; }
    public bool Notifications { get; set; }
    public bool NotifyComplete { get; set; } = true;
    public bool NotifyInput { get; set; } = true;
    public string Language { get; set; } = "zh-CN";
    public List<Provider> Providers { get; set; } = [];
    public HashSet<string> Disabled { get; set; } = [];
    public Dictionary<string, int> Windows { get; set; } = [];
    public List<Session> Sessions { get; set; } = [];
    public List<string> Roots { get; set; } = [];
    public HashSet<string> PinnedRoots { get; set; } = [];
    public Dictionary<string, string> ProjectNames { get; set; } = [];

    public static Preferences Load()
    {
        if (!File.Exists(Location)) return new();
        using var json = JsonDocument.Parse(File.ReadAllBytes(Location));
        var state = json.Deserialize<Preferences>() ?? throw new InvalidDataException("配置为空。");
        // 旧版自动列出本机 Pi 的供应商，首次保存模型设置时把它们转为显式列表。
        if (!json.RootElement.TryGetProperty(nameof(ImportPi), out _)) state.ImportPi = true;
        if (!json.RootElement.TryGetProperty(nameof(ExpandSteps), out _)) state.ExpandSteps = state.ExpandThinking;
        // 升级时保留用户主动缩减的工具权限。
        if (!json.RootElement.TryGetProperty(nameof(WebTools), out _) && DefaultTools.Except(state.Tools).Any())
            state.WebTools = [];
        if (state.DefaultProvider == "codex") state.DefaultProvider = "openai";
        return state;
    }

    internal static bool InAppFolder(string path) => Path.GetFullPath(path).TrimEnd('\\')
        .Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase) ||
        Path.GetFullPath(path).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase);

    internal void InitializeSessions()
    {
        SessionsPath = SessionDirectory ?? Path.Combine(DirectoryPath, "sessions");
        var root = Path.GetFullPath(ChatRoot);
        if (InAppFolder(root)) throw new IOException(UiLanguage.T("请勿将数据放在程序文件夹内，卸载时该文件夹会被删除。"));
        var target = Path.Combine(root, "sessions");
        SessionFiles.CreatePrivateDirectory(target);
        if (string.Equals(target, SessionDirectory, StringComparison.OrdinalIgnoreCase)) return;

        // 全部文件校验完成后才原子更新索引。异常或中断时仍可从旧路径继续，重试会复用已校验的副本。
        var moves = Sessions.Where(s => s.Engine == "Pi" && s.Id != null)
            .Select(s => (Session: s, Old: s.Id!, New: SessionFiles.CopyTo(s, target))).ToArray();
        var previous = (ChatDirectory, SessionDirectory);
        try
        {
            foreach (var move in moves) move.Session.Id = move.New;
            ChatDirectory = root;
            SessionDirectory = target;
            Save();
            SessionsPath = target;
        }
        catch
        {
            foreach (var move in moves) move.Session.Id = move.Old;
            (ChatDirectory, SessionDirectory) = previous;
            throw;
        }
    }

    public void Save(string? themeName = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = Location + ".tmp";
        string previous = ThemeName;
        ThemeName = themeName ?? previous;
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, Location, true);
        }
        catch
        {
            ThemeName = previous;
            throw;
        }
    }
}
