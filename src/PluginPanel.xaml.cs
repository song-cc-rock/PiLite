using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static PiLite.UiLanguage;

namespace PiLite;

internal sealed partial class PluginPanel : UserControl
{
    readonly Preferences options;
    readonly PluginMarket registry;
    readonly string? project;
    readonly Action changed;
    readonly Dictionary<string,string> latest = [];
    readonly List<MarketItem> results = [];
    List<Plugin> packages = [];
    Button section;
    CancellationTokenSource? operation;
    bool initialized, installing, more, projectOnly, showingDetail;
    int category, order, page;
    double listOffset;
    static readonly string[] CategoriesText = ["全部", "扩展", "技能", "提示词", "主题"];
    static readonly string[] CategoryQueries = ["", "extension", "skill", "prompt", "theme"];
    string? Target => projectOnly ? project : null;
    IEnumerable<Plugin> Scoped => packages.Where(p => p.InScope(Target));
    string ScopeName => T(projectOnly ? "项目" : "全局");

    internal PluginPanel(Preferences options, string? project, Action changed)
    {
        this.options = options;
        this.project = project;
        this.changed = changed;
        registry = new(options);
        InitializeComponent();
        section = Market;
        Project.IsEnabled = project != null;
        Project.ToolTip = project ?? T("选择项目");
        for (int i = 0; i < CategoriesText.Length; i++)
        {
            int n = i;
            var tag = Btn(T(CategoriesText[n]), () => { category = n; Reload(); });
            tag.Padding = new(10, 4, 10, 4);
            tag.Margin = new(0, 0, 2, 0);
            Tags.Children.Add(tag);
        }
    }

    void LoadGallery(object sender, RoutedEventArgs e)
    {
        if (initialized) return;
        initialized = true;
        Reload();
    }
    void LeaveGallery(object sender, RoutedEventArgs e) { operation?.Cancel(); registry.Dispose(); }
    void CancelOperation(object sender, RoutedEventArgs e) => operation?.Cancel();
    void Official(object sender, RoutedEventArgs e) => Visit("https://pi.dev/packages");
    void Visit(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Status(ex.Message, true); }
    }
    void Navigate(object sender, RoutedEventArgs e)
    {
        section = (Button)sender;
        Search.Clear();
        Reload();
    }
    void Scope(object sender, RoutedEventArgs e) { projectOnly = sender == Project; Reload(); }
    void Refresh(object sender, RoutedEventArgs e) => Reload();
    void Sort(object sender, RoutedEventArgs e) { order = (order + 1) % 3; Reload(); }
    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!initialized) return;
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Reload(true);
    }
    static void Selected(Button button, bool selected, bool tab = false)
    {
        if (selected) button.Background = tab ? Theme.Surface : Theme.Selected;
        else button.ClearValue(BackgroundProperty);
        button.Foreground = selected ? Theme.Ink : Theme.Muted;
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }
    static TextBlock Txt(string value, double size = 12, bool bold = false) => new() { Text = value, FontSize = size,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = bold ? Theme.Ink : Theme.Muted };
    Button Btn(string label, Action action, string? style = null)
    {
        var b = new Button { Content = label };
        if (style != null) b.Style = (Style)FindResource(style);
        b.Click += (_, _) => action();
        return b;
    }
    static Border Badge(string text, bool accent = false) => new() {
        Background = accent ? Theme.SuccessBg : Theme.Paper, CornerRadius = new(5), Padding = new(7, 3, 7, 3),
        Margin = new(0, 0, 6, 4), Child = new TextBlock { Text = text, FontSize = 11, Foreground = accent ? Theme.Success : Theme.Muted } };
    static Border Cover(string name) => new() { CornerRadius = new(10), Background = Theme.Paper, Width = 38, Height = 38,
        Margin = new(0, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = new string(name.Split('/').Last().Replace("pi-", "").Take(2).ToArray()).ToUpperInvariant(),
            Foreground = Theme.Accent, FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
    void Status(string text = "", bool error = false)
    {
        Notice.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        Message.Text = text;
        Message.ToolTip = text;
        Message.Foreground = error ? Theme.Danger : Theme.Muted;
        CancelJob.Visibility = installing && !error ? Visibility.Visible : Visibility.Collapsed;
    }
    void Busy(bool value)
    {
        installing = value;
        Rows.IsEnabled = Filters.IsEnabled = Global.IsEnabled = Manual.IsEnabled = Market.IsEnabled = Installed.IsEnabled = Updates.IsEnabled = !value;
        Project.IsEnabled = !value && project != null;
    }
    async void Run(Func<CancellationToken, Task> action, bool install = false)
    {
        operation?.Cancel();
        using var job = new CancellationTokenSource();
        operation = job;
        Busy(install);
        Status(T(install ? "正在安装插件…" : "正在读取…"));
        try { await action(job.Token); }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { if (operation == job) Status(); }
        catch (Exception ex) { if (operation == job) Status(ex.Message, true); }
        finally { if (operation == job) { operation = null; Busy(false); CancelJob.Visibility = Visibility.Collapsed; } }
    }
    void Counts()
    {
        InstalledCount.Text = Scoped.Count().ToString();
        int n = Scoped.Count(HasUpdate);
        UpdateCount.Text = n == 0 ? "" : n.ToString();
    }
    bool HasUpdate(Plugin p) => p.Npm && !p.Pinned && latest.TryGetValue(p.Name, out var v) && PluginMarket.Newer(v, p.Version);
    void Reload(bool debounce = false)
    {
        showingDetail = false;
        Rows.Children.Clear();
        Scroll.ScrollToTop();
        foreach (var b in new[] { Market, Installed, Updates, Manual }) Selected(b, section == b);
        Selected(Global, !projectOnly, true);
        Selected(Project, projectOnly, true);
        for (int i = 0; i < Tags.Children.Count; i++) Selected((Button)Tags.Children[i], i == category);
        Order.Content = T(order == 0 ? "推荐" : order == 1 ? "月下载量" : "最近更新") + "  ⇅";
        Heading.Text = T(section == Market ? "插件市场" : section == Installed ? "已安装" : section == Updates ? "可更新" : "手动安装");
        Filters.Visibility = section == Manual ? Visibility.Collapsed : Visibility.Visible;
        Categories.Visibility = section == Market ? Visibility.Visible : Visibility.Collapsed;
        Run(async token => {
            packages = PluginStore.Read();
            Counts();
            if (debounce) await Task.Delay(360, token);
            if (section == Manual) { Status(); ManualForm(); return; }
            if (section == Market)
            {
                results.Clear();
                await FetchPage(0, token);
                return;
            }
            int failed = 0;
            if (section == Updates && !debounce)
            {
                var names = Scoped.Where(p => p.Npm && !p.Pinned).Select(p => p.Name).ToArray();
                foreach (var batch in names.Chunk(4))
                {
                    await Task.WhenAll(batch.Select(async name => {
                        try { var version = await registry.Latest(name, token); token.ThrowIfCancellationRequested(); latest[name] = version; }
                        catch (Exception) when (!token.IsCancellationRequested) { failed++; }
                    }));
                    token.ThrowIfCancellationRequested();
                }
            }
            Status(failed > 0 ? T("部分插件检查失败，请重试。") : section == Updates ? T("仅检查未锁定版本的 npm 插件。") : "", failed > 0);
            ShowList();
        });
    }
    async Task FetchPage(int index, CancellationToken token)
    {
        var query = (CategoryQueries[category] + " " + Search.Text).Trim();
        var data = await registry.Search(query, index, order, token);
        token.ThrowIfCancellationRequested();
        page = index;
        more = data.More;
        results.AddRange(data.Items);
        foreach (var item in data.Items) latest[item.Name] = item.Version;
        Status(data.Cached ? T("网络不可用，显示缓存的插件。") : "");
        ShowList();
    }
    void ShowList()
    {
        Counts();
        Rows.Children.Clear();
        if (section == Market)
        {
            IEnumerable<MarketItem> items = results.DistinctBy(i => i.Name);
            if (order == 1) items = items.OrderByDescending(i => i.Downloads);
            if (order == 2) items = items.OrderByDescending(i => i.Date);
            foreach (var item in items) Card(item, Scoped.FirstOrDefault(p => p.Name == item.Name));
            if (more) Rows.Children.Add(Btn(T("加载更多"), () => Run(token => FetchPage(page + 1, token)), "QuietAction"));
        }
        else foreach (var p in Scoped.OrderBy(p => p.Name))
        {
            if (section == Updates && !HasUpdate(p) || !(p.Name + " " + p.Description).Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            Card(new(p.Name, p.Version, p.Description, p.Author, "", 0), p);
        }
        if (Rows.Children.Count == 0)
        {
            var empty = new StackPanel { Margin = new(8, 60, 8, 20), HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(new Icon { Kind = "plug", Width = 28, Height = 28, Margin = new(0, 0, 0, 14) });
            empty.Children.Add(Txt(T(section == Updates ? "暂无可用更新" : "未找到插件"), 14, true));
            var button = Btn(T(section == Market ? "手动安装" : "插件市场"), () => Navigate(section == Market ? Manual : Market, new()), "QuietAction");
            button.Margin = new(0, 16, 0, 0);
            empty.Children.Add(button);
            Rows.Children.Add(empty);
        }
    }
    void Card(MarketItem item, Plugin? p)
    {
        var panel = new DockPanel();
        bool toggle = p != null && section == Installed && !HasUpdate(p);
        var action = p == null ? Btn(T("安装"), () => Install("npm:" + item.Name, null, item.Version), "QuietAction") :
            HasUpdate(p) ? Btn(T("更新"), () => Install(p.Source, p, latest[p.Name]), "PrimaryAction") :
            toggle ? Btn(T(p.Enabled ? "禁用" : "启用"), () => Modify(p,false), "QuietAction") :
            Btn(T(p.Enabled ? "已启用" : "已禁用"), () => Detail(item,p), "QuietAction");
        action.Margin = new(12,0,0,0);
        action.VerticalAlignment = VerticalAlignment.Center;
        action.MinWidth = 70;
        if (p == null) action.Foreground = Theme.Accent;
        DockPanel.SetDock(action, Dock.Right);
        panel.Children.Add(action);
        var body = new DockPanel();
        body.Children.Add(Cover(item.Name));
        var text = new StackPanel();
        var title = new DockPanel();
        if (p != null && section != Market)
        {
            var state = Badge(T(p.Enabled ? "已启用" : "已禁用"), p.Enabled);
            DockPanel.SetDock(state, Dock.Right);
            title.Children.Add(state);
        }
        var version = Txt(p != null && HasUpdate(p) ? p.Version + " → " + latest[p.Name] : item.Version, 11);
        version.Margin = new(8,0,0,0);
        DockPanel.SetDock(version, Dock.Right);
        title.Children.Add(version);
        title.Children.Add(Txt(item.Name, 13, true));
        text.Children.Add(title);
        var desc = Txt(item.Description.ReplaceLineEndings(" "));
        desc.Margin = new(0,4,0,5);
        desc.ToolTip = item.Description;
        text.Children.Add(desc);
        text.Children.Add(Txt(string.Join("   ·   ", new[] { item.Author, item.Date, item.Downloads > 0 ? $"↓ {item.Downloads:N0} / {T("月")}" : "", p == null ? "" : ScopeName }.Where(v => v.Length > 0)),11));
        body.Children.Add(text);
        var open = Btn(item.Name, () => Detail(item, p));
        System.Windows.Automation.AutomationProperties.SetName(open, item.Name);
        open.Content = body;
        open.Padding = new(10, 10, 8, 10);
        open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(open);
        Rows.Children.Add(new Border { Child = panel, CornerRadius = new(10), BorderThickness = new(1), BorderBrush = Theme.Line, Padding = new(3,3,13,3), Margin = new(0,0,0,9) });
    }
    void ManualForm()
    {
        var source = new TextBox { Padding = new(10,8,10,8), MaxLength = 1024, VerticalContentAlignment = VerticalAlignment.Center };
        var line = new DockPanel { Margin = new(0,8,0,18) };
        var choose = Btn(T("选择文件夹"), () => {
            var picker = new OpenFolderDialog();
            if (picker.ShowDialog(Window.GetWindow(this)) == true) source.Text = picker.FolderName;
        }, "QuietAction");
        choose.Margin = new(8,0,0,0);
        DockPanel.SetDock(choose, Dock.Right);
        line.Children.Add(choose);
        line.Children.Add(source);
        Rows.Children.Add(Txt(T("来源"),13,true));
        Rows.Children.Add(line);
        var install = Btn(T("安装"), () => Install(source.Text.Trim(), null, null), "PrimaryAction");
        install.HorizontalAlignment = HorizontalAlignment.Right;
        install.IsEnabled = false;
        source.TextChanged += (_,_) => install.IsEnabled = !string.IsNullOrWhiteSpace(source.Text);
        Rows.Children.Add(install);
        Rows.Children.Add(Txt(T("示例"),12,true));
        foreach (var example in new[] { "npm:@scope/pi-package@1.0.0", "git:https://github.com/user/repo", @"D:\Projects\pi-package" })
            Rows.Children.Add(new Border { Background = Theme.Paper, CornerRadius = new(6), Padding = new(12,9,12,9), Margin = new(0,8,0,0), Child = Txt(example) });
        Note(T("远程安装需要 npm，Git 来源还需 Git。本地来源只引用原文件，不复制、不删除。"));
    }
    void Note(string value)
    {
        var text = Txt(value);
        text.TextWrapping = TextWrapping.Wrap;
        text.Margin = new(0,14,0,8);
        Rows.Children.Add(text);
    }
    void Detail(MarketItem item, Plugin? p)
    {
        showingDetail = true;
        listOffset = Scroll.VerticalOffset;
        Heading.Text = item.Name;
        Filters.Visibility = Visibility.Collapsed;
        Rows.Children.Clear();
        Scroll.ScrollToTop();
        var actions = new WrapPanel();
        void Add(string label, Action action, string style = "QuietAction") {
            var b = Btn(label,action,style); b.Margin = new(0,0,8,6); actions.Children.Add(b);
        }
        Add("← " + T("返回"), () => {
            operation?.Cancel();
            Status();
            showingDetail = false;
            Heading.Text = T(section == Market ? "插件市场" : section == Installed ? "已安装" : "可更新");
            Filters.Visibility = Visibility.Visible;
            ShowList();
            Scroll.ScrollToVerticalOffset(listOffset);
        });
        if (p == null) Add(T("安装"), () => Install("npm:" + item.Name, null, item.Version), "PrimaryAction");
        else
        {
            Add(T(p.Enabled ? "禁用" : "启用"), () => Modify(p, false));
            if (HasUpdate(p)) Add(T("更新"), () => Install(p.Source, p, latest[p.Name]), "PrimaryAction");
            else if (!p.Npm) Add(T("重新加载"), () => Install(p.Source,p,null));
            Add(T("卸载"), () => Modify(p, true));
        }
        if (p == null || p.Npm) Add("npm ↗", () => Visit("https://www.npmjs.com/package/" + Uri.EscapeDataString(item.Name)));
        Rows.Children.Add(actions);
        Note(item.Description);
        var badges = new WrapPanel();
        foreach (var value in new[] { p?.Version ?? item.Version, item.Author, ScopeName, item.Date }.Where(v => v != "")) badges.Children.Add(Badge(value));
        Rows.Children.Add(badges);
        if (p != null)
        {
            Note(p.Source + "\n" + p.Root);
            if (p.Extensions.Length > 0 && p.Enabled)
            {
                if (PluginStore.LastRun(p) is { } report)
                {
                    Rows.Children.Add(Txt(T("上次加载"), 12, true));
                    var capabilities = new WrapPanel { Margin = new(0,8,0,10) };
                    foreach (var tool in report.Tools) capabilities.Children.Add(Badge(tool, true));
                    foreach (var cmd in report.Commands) capabilities.Children.Add(Badge("/" + cmd));
                    Rows.Children.Add(capabilities);
                    foreach (var error in report.Errors) Rows.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Danger, Margin = new(0,0,0,8) });
                }
                else Note(T("会话连接后显示已注册的工具和命令。"));
            }
            foreach (var (title, paths) in new[] { ("扩展",p.Extensions), ("技能",p.Skills), ("提示词",p.Prompts), ("主题",p.Themes) })
            {
                if (paths.Length == 0) continue;
                Rows.Children.Add(Txt($"{T(title)} · {paths.Length}",12,true));
                Note(string.Join("  ·  ", paths.Select(path => Path.GetRelativePath(p.Root, path))));
            }
        }
        Note(T("终端主题和依赖 TUI 的界面不会在桌面端显示。"));
        Run(async token => {
            string readme = "";
            var file = p == null ? null : Path.Combine(p.Root, "README.md");
            if (file != null && File.Exists(file) && new FileInfo(file).Length < 1024 * 1024) readme = await File.ReadAllTextAsync(file,token);
            else if (p == null || p.Npm) readme = await registry.Readme(item.Name,token);
            token.ThrowIfCancellationRequested();
            Status();
            if (readme.Length > 0 && showingDetail) Rows.Children.Add(Markdown.Render(readme[..Math.Min(readme.Length,48000)]));
        });
    }
    void Modify(Plugin plugin, bool remove)
    {
        if (remove && !Dialog.Confirm(T("卸载") + " · " + plugin.Name + "\n" + plugin.Source, "卸载")) return;
        if (!remove && !plugin.Enabled && !Confirm(plugin.Source, "启用")) return;
        try {
            PluginStore.Replace(plugin, remove ? null : plugin with { Enabled = !plugin.Enabled });
            changed();
            Reload();
        } catch (Exception e) { Status(e.Message,true); }
    }
    bool Confirm(string source, string verb) => Dialog.Confirm($"{T(verb)} · {ScopeName}\n{source}\n{Target}\n\n" +
        T("扩展可执行本地代码、访问文件和网络，不受工具审批限制。只安装和启用可信来源。"), verb);
    void Install(string source, Plugin? old, string? version)
    {
        if (!Confirm(version == null ? source : source + "@" + version, old == null ? "安装" : "更新")) return;
        Run(async token => {
            var installed = await PluginStore.Install(options, source, Target, old, version, token);
            changed();
            Busy(false);
            section = Installed;
            Search.Clear();
            Reload();
            Status(T("已安装") + " · " + installed.Name + "  " + installed.Version);
        }, true);
    }
}
