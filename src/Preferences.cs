using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PiLite;

internal sealed class Session
{
    public required string Root { get; init; }
    public required string Engine { get; init; }
    public string? Id { get; set; }
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string Title { get; set; } = "新任务";
}

internal sealed record ModelInfo(string Id, string Name, int? ContextWindow);

internal sealed record Provider(string Id, string Name, string Endpoint, string Api, string[] Models, byte[]? ProtectedKey)
{
    // 密钥与当前 Windows 用户及目标地址绑定，切换地址时不能沿用旧密钥。
    public static byte[] Encrypt(string url, string key) => ProtectedData.Protect(
        Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(url), DataProtectionScope.CurrentUser);
    public string Decrypt() => Encoding.UTF8.GetString(ProtectedData.Unprotect(
        ProtectedKey!, Encoding.UTF8.GetBytes(Endpoint), DataProtectionScope.CurrentUser));
}

internal sealed class Preferences
{
    static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiLite");
    static readonly string Location = Path.Combine(DirectoryPath, "state.json");
    public string DefaultProvider { get; set; } = "codex";
    internal string Engine => DefaultProvider == "codex" ? "Codex" : "Pi";
    public bool SystemProxy { get; set; } = true;
    public string ThemeName { get; set; } = Theme.System;
    public string ProxyUrl { get; set; } = "";
    public bool CtrlEnter { get; set; }
    public bool ExpandThinking { get; set; }
    public bool SelectionMenu { get; set; }
    public bool SteerAll { get; set; }
    public bool FollowAll { get; set; }
    public bool CacheMiss { get; set; }
    public bool CacheWarm { get; set; }
    public bool CompactionCost { get; set; }
    public bool DroppedReasoning { get; set; }
    public bool FilesTab { get; set; }
    public string[] Tools { get; set; } = ["read", "edit", "write", "bash"];
    public bool UsePowerShell { get; set; }
    public bool Notifications { get; set; }
    public bool NotifyComplete { get; set; } = true;
    public bool NotifyInput { get; set; } = true;
    public string Language { get; set; } = "zh-CN";
    public List<Provider> Providers { get; set; } = [];
    public HashSet<string> Disabled { get; set; } = [];
    public Dictionary<string, int> Windows { get; set; } = [];
    public bool ShowCodex { get; set; } = true;
    public List<Session> Sessions { get; set; } = [];
    public List<string> Roots { get; set; } = [];

    public static Preferences Load() => File.Exists(Location)
        ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Location)) ?? throw new InvalidDataException("配置为空。")
        : new();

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

    public int? WindowFor(string? model) => model != null && Windows.TryGetValue("codex/" + model, out int size) ? size : null;
}
