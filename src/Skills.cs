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
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(36, 89, 214));
    static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(87, 99, 119));

    static Skills()
    {
        Blue.Freeze();
        Gray.Freeze();
    }

    static Settings Read()
    {
        if (!File.Exists(Config)) return new([], []);
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Config));
        return settings is { Disabled: not null, Added: not null } ? settings :
            throw new InvalidDataException("技能设置不完整，请检查 " + Config);
    }

    // 复用随包 Pi 的项目信任、目录发现、忽略规则和 YAML 解析，不执行技能或安装缺失的软件包。
    static Skill[] Discover(string? cwd, string[] added)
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
            const skills=[], seen=new Set();
            const extra=process.argv.slice(2).map(path=>({path,enabled:true}));
            for(const item of [...resources.skills,...extra]){
              if(!item.enabled) continue;
              for(const s of loadSkills({cwd,agentDir,skillPaths:[item.path]}).skills){
                if(seen.has(s.name)) continue;
                seen.add(s.name);
                skills.push({Name:s.name,Description:s.description,File:s.filePath,Scope:item.metadata?.scope==='project'?'项目':'全局'});
              }
            }
            process.stdout.write(JSON.stringify(skills));
            """;
        var start = new ProcessStartInfo(Agent.Node)
        {
            WorkingDirectory = Path.Combine(Agent.Runtime, "node_modules", "@earendil-works", "pi-coding-agent", "dist"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, Environment = { ["PI_OFFLINE"] = "1" },
            ArgumentList = { "--input-type=module", "-e", script, "--", cwd ?? "" }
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
        return JsonSerializer.Deserialize<Skill[]>(output.GetAwaiter().GetResult())!;
    }

    public static string[] Arguments(string cwd)
    {
        var settings = Read();
        if (settings.Disabled.Length == 0)
            return [.. settings.Added.Where(File.Exists).SelectMany(path => new[] { "--skill", path })];
        var enabled = Discover(cwd, settings.Added).Where(s => !settings.Disabled.Contains(s.File, StringComparer.OrdinalIgnoreCase));
        return ["--no-skills", .. enabled.SelectMany(s => new[] { "--skill", s.File })];
    }

    static Button Switch(bool enabled, string label, Action click)
    {
        var dot = new Border { Width = 12, Height = 12, CornerRadius = new(6), Background = Brushes.White,
            HorizontalAlignment = enabled ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        var button = new Button { Padding = new(0), ToolTip = $"{(enabled ? "禁用" : "启用")}{label}，重新打开会话后生效",
            Content = new Border { Width = 32, Height = 18, Padding = new(3), CornerRadius = new(9),
                Background = enabled ? Blue : Brushes.Silver, Child = dot } };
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
        var add = new Button { Content = "＋  添加技能", Height = 46, Padding = new(15, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left };
        var footer = new Border { BorderThickness = new(0, 1, 0, 0), BorderBrush = Brushes.Gainsboro, Child = add };
        DockPanel.SetDock(footer, Dock.Bottom);
        var left = new DockPanel { Children = { footer, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
        var detail = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.White, Padding = new(20, 24, 20, 20) };
        var root = new DockPanel { Children = {
            new Border { Width = 240, Background = Brushes.WhiteSmoke, BorderBrush = Brushes.Gainsboro, BorderThickness = new(0, 0, 1, 0), Child = left },
            detail } };
        var mono = (FontFamily)Application.Current.FindResource("MonoFont");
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
                MessageBox.Show(e.Message, "无法保存技能设置");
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
                head.Children.Add(Switch(count > 0, group.Key + "技能", () => Toggle(group, count == 0)));
                var counter = new TextBlock { Text = $"{count}/{group.Count()}", Foreground = Gray, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
                DockPanel.SetDock(counter, Dock.Right);
                head.Children.Add(counter);
                head.Children.Add(new TextBlock { Text = group.Key, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Gray, VerticalAlignment = VerticalAlignment.Center });
                list.Children.Add(head);
                foreach (var skill in group)
                {
                    var row = new Button { Height = 30, Padding = new(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Background = current == skill ? new SolidColorBrush(Color.FromRgb(232, 232, 232)) : Brushes.Transparent,
                        Content = new DockPanel { Children = {
                            new Border { Width = 7, Height = 7, CornerRadius = new(4), Background = Enabled(skill) ? Blue : Brushes.Silver, Margin = new(0, 0, 8, 0) },
                            new TextBlock { Text = skill.Name, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.Black, VerticalAlignment = VerticalAlignment.Center,
                                FontWeight = current == skill ? FontWeights.SemiBold : FontWeights.Normal } } } };
                    AutomationProperties.SetName(row, skill.Name);
                    row.Click += (_, _) => { current = skill; Draw(); detail.ScrollToTop(); };
                    list.Children.Add(row);
                }
            }
            if (current is not { } selected) { detail.Content = "暂无技能，可通过左下角添加本地技能。"; return; }
            var header = new DockPanel { Margin = new(0, 0, 0, 22) };
            header.Children.Add(Switch(Enabled(selected), selected.Name, () => Toggle([selected], !Enabled(selected))));
            header.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(238, 238, 238)), CornerRadius = new(3), Padding = new(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = selected.Scope, Foreground = Gray, FontSize = 10 } });
            header.Children.Add(new TextBlock { Text = selected.File, FontFamily = mono, Foreground = Gray, FontSize = 12, Margin = new(7, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
            TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = Gray, Margin = new(0, 18, 0, 6) };
            var body = new StackPanel { Children = { header, Label("名称"),
                new TextBlock { Text = selected.Name, FontFamily = mono, FontSize = 13 },
                Label("描述"), new TextBlock { Text = selected.Description, Foreground = Gray, LineHeight = 18, FontSize = 12, TextWrapping = TextWrapping.Wrap }, Label("说明") } };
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
                var found = await Task.Run(() => Discover(cwd, added));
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
            var picker = new OpenFileDialog { Title = "选择要作为全局技能加载的文件", Filter = "技能文件|SKILL.md|Markdown 文件|*.md" };
            if (picker.ShowDialog(Window.GetWindow(root)) == true) await Load(picker.FileName);
        };
        _ = Load(null);
        return root;
    }
}
