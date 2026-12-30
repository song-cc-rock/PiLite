using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace PiLite;

internal static class Skills
{
    sealed record Skill(string Name, string Description, string File, string Scope);
    sealed record Settings(string[] Disabled, string[] Added);
    static readonly string Config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiLite", "skills.json");
    static Settings Read()
    {
        if (!File.Exists(Config)) return new([], []);
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Config));
        return settings is { Disabled: not null, Added: not null } ? settings :
            throw new InvalidDataException("技能设置不完整，请检查 " + Config);
    }

    // 复用随包 Pi 的项目信任、目录发现、忽略规则和 YAML 解析，不执行技能或安装缺失的软件包。
    sealed record Prompt(string Name, string Description);
    sealed record Resources(Skill[] Skills, Prompt[] Prompts);
    static Resources Discover(string? cwd, string[] added, bool includePrompts = false)
    {
        const string script = """
            import {getAgentDir} from './config.js';
            import {DefaultPackageManager} from './core/package-manager.js';
            import {ProjectTrustStore} from './core/trust-manager.js';
            import {SettingsManager} from './core/settings-manager.js';
            import {loadSkills} from './core/skills.js';
            const agentDir=getAgentDir(), cwd=process.argv[1] || agentDir;
            const settingsManager=SettingsManager.create(cwd, agentDir, {projectTrusted:false});
            if(process.argv[1]) settingsManager.setProjectTrusted(new ProjectTrustStore(agentDir).get(cwd) ?? settingsManager.getDefaultProjectTrust()==='always');
            const resources=await new DefaultPackageManager({cwd,agentDir,settingsManager}).resolve();
            if (process.env.PILITE_PLUGIN_FILE) {
              const {pathToFileURL}=await import('node:url');
              const {activePlugins}=await import(pathToFileURL(process.env.PILITE_PLUGIN_MODULE).href);
              for(const p of activePlugins(process.env.PILITE_PLUGIN_FILE,process.argv[1])) {
                const metadata={scope:p.Project?'project':'user'};
                for(const path of p.Skills) resources.skills.push({path,enabled:true,metadata});
                for(const path of p.Prompts) resources.prompts.push({path,enabled:true,metadata});
              }
            }
            const skills=[], seen=new Set();
            const extra=process.argv.slice(3).map(path=>({path,enabled:true}));
            for(const item of [...resources.skills,...extra]){
              if(!item.enabled) continue;
              for(const s of loadSkills({cwd,agentDir,skillPaths:[item.path]}).skills){
                if(seen.has(s.name)) continue;
                seen.add(s.name);
                skills.push({Name:s.name,Description:s.description,File:s.filePath,Scope:item.metadata?.scope==='project'?'项目':'全局'});
              }
            }
            const prompts=[];
            if(process.argv[2]==='commands'){
              const {loadPromptTemplates}=await import('./core/prompt-templates.js');
              const promptPaths=resources.prompts.filter(p=>p.enabled).map(p=>p.path);
              for(const p of loadPromptTemplates({cwd,agentDir,promptPaths,includeDefaults:false}).templates)
                prompts.push({Name:p.name,Description:p.description ?? ''});
            }
            process.stdout.write(JSON.stringify({Skills:skills,Prompts:prompts}));
            """;
        var start = new ProcessStartInfo(Agent.Node)
        {
            WorkingDirectory = Path.Combine(Agent.Runtime, "node_modules", "@earendil-works", "pi-coding-agent", "dist"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, Environment = { ["PI_OFFLINE"] = "1", ["PILITE_PLUGIN_FILE"] = PluginStore.Index,
                ["PILITE_PLUGIN_MODULE"] = Path.Combine(Agent.Runtime, "plugins.mjs") },
            ArgumentList = { "--input-type=module", "-e", script, "--", cwd ?? "", includePrompts ? "commands" : "skills" }
        };
        foreach (var file in added) start.ArgumentList.Add(file);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(15000))
        {
            process.Kill(true);
            throw new TimeoutException("读取 Pi 技能超时。");
        }
        if (process.ExitCode != 0) throw new InvalidOperationException("无法读取 Pi 技能，请检查 Pi 配置。");
        return JsonSerializer.Deserialize<Resources>(output.GetAwaiter().GetResult())!;
    }

    internal static (string Name, string Description, string Source)[] GlobalCommands()
    {
        if (!File.Exists(Agent.Node)) return [];
        var settings = Read();
        var resources = Discover(null, settings.Added, includePrompts: true);
        return [.. resources.Skills.Where(s => !settings.Disabled.Contains(s.File, StringComparer.OrdinalIgnoreCase))
            .Select(s => ("skill:" + s.Name, s.Description, "skill")),
            .. resources.Prompts.Select(p => (p.Name, p.Description, "prompt"))];
    }

    public static string[] Arguments(string cwd)
    {
        var settings = Read();
        if (settings.Disabled.Length == 0)
            return [.. settings.Added.Where(File.Exists).SelectMany(path => new[] { "--skill", path })];
        var enabled = Discover(cwd, settings.Added).Skills.Where(s => !settings.Disabled.Contains(s.File, StringComparer.OrdinalIgnoreCase));
        return ["--no-skills", .. enabled.SelectMany(s => new[] { "--skill", s.File })];
    }

    static Button Switch(bool enabled, string label, Action click)
    {
        var dot = new Border { Width = 12, Height = 12, CornerRadius = new(6), Background = enabled ? Theme.OnAccent : Theme.Muted,
            HorizontalAlignment = enabled ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        var button = new Button { Padding = new(0), ToolTip = $"{UiLanguage.T(enabled ? "禁用" : "启用")} {label} · {UiLanguage.T("重新打开会话后生效")}",
            Content = new Border { Width = 32, Height = 18, Padding = new(3), CornerRadius = new(9),
                Background = enabled ? Theme.Accent : Theme.Selected, Child = dot } };
        AutomationProperties.SetName(button, button.ToolTip.ToString());
        button.Click += (_, _) => click();
        DockPanel.SetDock(button, Dock.Right);
        return button;
    }

    public static FrameworkElement Panel(string? cwd)
    {
        Settings settings;
        try { settings = Read(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return new TextBlock { Text = "无法读取技能设置。 " + e.Message, Margin = new(20), TextWrapping = TextWrapping.Wrap };
        }
        var list = new StackPanel { Margin = new(6, 10, 6, 10) };
        var add = new Button { Content = UiLanguage.T("＋  添加技能"), Height = 46, Padding = new(15, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left };
        var footer = new Border { BorderThickness = new(0, 1, 0, 0), BorderBrush = Theme.Line, Child = add };
        DockPanel.SetDock(footer, Dock.Bottom);
        var left = new DockPanel { Children = { footer, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
        var detail = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.Surface, Padding = new(20, 24, 20, 20) };
        var root = new DockPanel { Children = {
            new Border { Width = 240, Background = Theme.Paper, BorderBrush = Theme.Line, BorderThickness = new(0, 0, 1, 0), Child = left },
            detail } };
        var disabled = new HashSet<string>(settings.Disabled, StringComparer.OrdinalIgnoreCase);
        Skill[] skills = [];
        Skill? current = null;
        bool Enabled(Skill skill) => !disabled.Contains(skill.File);

        void Save(Settings next)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
            File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(next));
            File.Move(Config + ".tmp", Config, true);
            settings = next;
        }

        void Toggle(IEnumerable<Skill> items, bool enable)
        {
            foreach (var skill in items)
                if (enable) disabled.Remove(skill.File); else disabled.Add(skill.File);
            try { Save(settings with { Disabled = [.. disabled] }); }
            catch (Exception e)
            {
                disabled = new(settings.Disabled, StringComparer.OrdinalIgnoreCase);
                Dialog.Error("无法保存技能设置", e.Message);
            }
            Draw();
        }

        void Draw()
        {
            list.Children.Clear();
            foreach (var group in skills.GroupBy(s => s.Scope))
            {
                int count = group.Count(Enabled);
                var head = new DockPanel { Margin = new(8, 2, 8, 3) };
                head.Children.Add(Switch(count > 0, UiLanguage.T(group.Key + "技能"), () => Toggle(group, count == 0)));
                var counter = new TextBlock { Text = $"{count}/{group.Count()}", Foreground = Theme.Muted, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
                DockPanel.SetDock(counter, Dock.Right);
                head.Children.Add(counter);
                head.Children.Add(new TextBlock { Text = UiLanguage.T(group.Key), FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });
                list.Children.Add(head);
                foreach (var skill in group)
                {
                    var row = new Button { Height = 30, Padding = new(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Background = current == skill ? Theme.Selected : Brushes.Transparent,
                        Content = new DockPanel { Children = {
                            new Border { Width = 7, Height = 7, CornerRadius = new(4), Background = Enabled(skill) ? Theme.Accent : Theme.Line, Margin = new(0, 0, 8, 0) },
                            new TextBlock { Text = skill.Name, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.Ink, VerticalAlignment = VerticalAlignment.Center,
                                FontWeight = current == skill ? FontWeights.SemiBold : FontWeights.Normal } } } };
                    AutomationProperties.SetName(row, skill.Name);
                    row.Click += (_, _) => { current = skill; Draw(); detail.ScrollToTop(); };
                    list.Children.Add(row);
                }
            }
            if (current is not { } selected) { detail.Content = UiLanguage.T("暂无技能，可通过左下角添加本地技能。"); return; }
            var header = new DockPanel { Margin = new(0, 0, 0, 22) };
            header.Children.Add(Switch(Enabled(selected), selected.Name, () => Toggle([selected], !Enabled(selected))));
            header.Children.Add(new Border { Background = Theme.Hover, CornerRadius = new(3), Padding = new(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = UiLanguage.T(selected.Scope), Foreground = Theme.Muted, FontSize = 10 } });
            header.Children.Add(Appearance.Monospace(new TextBlock { Text = selected.File, Foreground = Theme.Muted, FontSize = 12, Margin = new(7, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }));
            TextBlock Label(string text) => new() { Text = UiLanguage.T(text), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = Theme.Muted, Margin = new(0, 18, 0, 6) };
            var body = new StackPanel { Children = { header, Label("名称"),
                Appearance.Monospace(new TextBlock { Text = selected.Name, FontSize = 13 }),
                Label("描述"), new TextBlock { Text = selected.Description, Foreground = Theme.Muted, LineHeight = 18, FontSize = 12, TextWrapping = TextWrapping.Wrap }, Label("说明") } };
            try
            {
                var text = File.ReadAllText(selected.File).ReplaceLineEndings("\n");
                int end = text.StartsWith("---\n") ? text.IndexOf("\n---", 3, StringComparison.Ordinal) : -1;
                body.Children.Add(Markdown.Render(end >= 0 ? text[(end + 4)..].Trim() : text));
            }
            catch (Exception e) { body.Children.Add(new TextBlock { Text = e.Message, TextWrapping = TextWrapping.Wrap }); }
            detail.Content = body;
        }

        async Task Load(string? file)
        {
            add.IsEnabled = false;
            try
            {
                var added = file == null ? settings.Added : settings.Added.Append(file).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var found = await Task.Run(() => Discover(cwd, added).Skills);
                var selected = file == null ? found.FirstOrDefault() : found.FirstOrDefault(s => string.Equals(s.File, file, StringComparison.OrdinalIgnoreCase));
                if (file != null && selected == null) throw new InvalidDataException("请选择带有描述的有效技能文件，并检查名称是否重复。");
                if (file != null && !skills.Contains(selected)) Save(settings with { Added = added });
                skills = found;
                current = selected;
                Draw();
                detail.ScrollToTop();
            }
            catch (Exception e) { detail.Content = e.Message; }
            finally { add.IsEnabled = true; }
        }

        add.Click += async (_, _) =>
        {
            var picker = new OpenFileDialog { Title = UiLanguage.T("选择要作为全局技能加载的文件"), Filter = $"{UiLanguage.T("技能文件")}|SKILL.md|{UiLanguage.T("Markdown 文件")}|*.md" };
            if (picker.ShowDialog(Window.GetWindow(root)) == true) await Load(picker.FileName);
        };
        _ = Load(null);
        return root;
    }
}
