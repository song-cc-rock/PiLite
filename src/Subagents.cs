using System.Text.Json;
using System.Text.RegularExpressions;

namespace PiLite;

internal sealed class SubagentRole
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Model { get; set; } = "";
    public string Effort { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<string> Tools { get; set; } = ["read", "grep", "find", "ls"];
    internal bool BuiltIn => Id is "explore" or "general-purpose" or "plan";
    internal string Label => Id switch { "explore" => "Explore", "general-purpose" => "General Purpose", "plan" => "Plan", _ => Name };
    internal string Text(string value) => BuiltIn ? UiLanguage.T(value) : value;
}

internal sealed class SubagentConfig
{
    public bool Enabled { get; set; }
    public int Limit { get; set; } = 3;
    public List<SubagentRole> Roles { get; set; } = [
        new() { Id = "explore", Name = "Explore", Description = "只读检查代码库。",
            Prompt = "查找与问题有关的代码，列出文件路径、关键符号和具体发现。不要修改文件。" },
        new() { Id = "general-purpose", Name = "General Purpose", Description = "执行独立的开发任务。",
            Prompt = "按任务范围完成修改并运行必要检查，汇报结果与尚未验证的部分。", Tools = ["read", "grep", "find", "ls", "edit", "write", "bash"] },
        new() { Id = "plan", Name = "Plan", Description = "分析需求，制定实施计划。",
            Prompt = "检查现有实现，梳理依赖、变更步骤和验收条件。不要修改文件。" }
    ];

    internal string Payload(IEnumerable<string>? disabled = null) => JsonSerializer.Serialize(new { Enabled, Limit,
        DisabledModels = Roles.Select(r => r.Model).Intersect(disabled ?? []), Roles = Roles.Where(r => r.Enabled).Select(r => new {
        r.Id, Name = r.Label, Description = r.Text(r.Description), Prompt = r.Text(r.Prompt), r.Model, r.Effort, r.Enabled, r.Tools
    }) }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    internal void Validate()
    {
        var ids = new HashSet<string>();
        foreach (var role in Roles)
            if (!Regex.IsMatch(role.Id, @"\A[a-z][a-z0-9-]{0,39}\z") || !ids.Add(role.Id) ||
                string.IsNullOrWhiteSpace(role.Name) || string.IsNullOrWhiteSpace(role.Description) || string.IsNullOrWhiteSpace(role.Prompt))
                throw new InvalidDataException(role.Id + " · " + UiLanguage.T("请填写名称、描述和系统指令，ID 须为唯一的小写英文、数字或连字符，以字母开头。"));
        if (Enabled && !Roles.Any(r => r.Enabled)) throw new InvalidDataException(UiLanguage.T("请至少启用一个子代理。"));
        if (Limit is < 1 or > 10 || Payload().Length > 28000) throw new InvalidDataException(UiLanguage.T("并发数须为 1–10，子代理配置不能超过 28000 字符。"));
    }
}

// Project overrides are stored in local user settings, never loaded from a checkout.
internal sealed class SubagentSettings
{
    public SubagentConfig Global { get; set; } = new();
    public Dictionary<string, SubagentConfig> Projects { get; set; } = [];
    internal SubagentConfig For(string cwd) => Projects.GetValueOrDefault(cwd.ToUpperInvariant()) ?? Global;
    internal static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
