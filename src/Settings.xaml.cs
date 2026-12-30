using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace PiLite;

internal sealed partial class Settings : UserControl
{
    readonly Preferences options;
    readonly string? root;
    public Action<bool>? Close;
    internal bool PluginsChanged { get; private set; }

    public Settings(Preferences options, string? root, bool models)
    {
        this.options = options;
        this.root = root;
        InitializeComponent();
        AppearancePanel.LoadFonts(options.Fonts);
        Basics.DataContext = options;
        UsageOptions.DataContext = options;
        SetChatDirectory(options.ChatRoot);
        foreach (RadioButton choice in Retention.Children)
            if (Equals(choice.Tag, options.RetentionDays.ToString())) choice.IsChecked = true;
        foreach (ToggleButton tool in Tools.Children)
            tool.IsChecked = options.Tools.Contains((string)tool.Content);
        foreach (ToggleButton tool in WebTools.Children)
            tool.IsChecked = options.WebTools.Contains((string)tool.Content);
        foreach (RadioButton choice in Languages.Children)
            if (Equals(choice.Tag, options.Language)) choice.IsChecked = true;
        if (models) Models.IsChecked = true;
        SelectTab(models ? Models : General, new());
    }

    void SelectTab(object sender, RoutedEventArgs e)
    {
        var tab = (RadioButton)sender;
        bool preview = tab == McpTab;
        Form.Visibility = tab == General ? Visibility.Visible : Visibility.Collapsed;
        UsagePage.Visibility = tab == UsageTab ? Visibility.Visible : Visibility.Collapsed;
        ModelPanel.Visibility = tab == Models ? Visibility.Visible : Visibility.Collapsed;
        SkillPanel.Visibility = tab == SkillsTab ? Visibility.Visible : Visibility.Collapsed;
        PreviewPanel.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        AgentPanel.Visibility = tab == AgentsTab ? Visibility.Visible : Visibility.Collapsed;
        PluginHost.Visibility = tab == PluginsTab ? Visibility.Visible : Visibility.Collapsed;
        CopyVersion.Visibility = AboutHost.Visibility = tab == AboutTab ? Visibility.Visible : Visibility.Collapsed;
        Apply.Visibility = tab == SkillsTab || tab == PluginsTab || tab == AboutTab || preview ? Visibility.Collapsed : Visibility.Visible;
        if (tab == AboutTab)
        {
            Hint.Text = "";
            AboutHost.Content ??= new About(message => Hint.Text = message, OpenFolder);
        }
        else if (tab == PluginsTab)
        {
            Hint.Text = UiLanguage.T("插件更改自动保存，下次连接生效。第三方扩展可执行本地代码，请仅安装可信来源。");
            PluginHost.Content ??= new PluginPanel(options, Independent ? null : root, () => {
                PluginsChanged = true;
                SkillPanel.Content = null;
            });
        }
        else if (tab == AgentsTab)
        {
            Hint.Text = UiLanguage.T("保存后下次请求生效。子代理继承主会话的工具限制和审批规则，独立消耗 Token。");
            AgentPanel.Content ??= AgentEditor();
        }
        else if (preview)
        {
            Hint.Text = UiLanguage.T("界面预览 · 此版本不会执行操作或更改配置。");
            PreviewPanel.Content ??= PreviewPages.Mcp();
        }
        else if (tab == UsageTab)
        {
            Hint.Text = UiLanguage.T("按本地日期汇总 PiLite 各项目的用量，包含缓存读取和写入。");
            if (YearPicker.ItemsSource == null) LoadActivity();
            else DrawActivity(sender, e);
        }
        else if (tab == Models)
        {
            Hint.Text = UiLanguage.T("已打开的会话，重选该模型后生效。");
            ModelPanel.Content ??= new ModelPanel(options, this);
        }
        else if (tab == SkillsTab)
        {
            Hint.Text = UiLanguage.T("技能开关自动保存，重新打开 Pi 会话后生效。");
            SkillPanel.Content ??= Skills.Panel(root);
        }
        else UpdateGeneralHint();
    }

    void CategoryChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        GroupScroll.ScrollToTop();
        UpdateGeneralHint();
    }

    void UpdateGeneralHint()
    {
        Hint.Text = DisplayGroup.IsChecked == true ? UiLanguage.T("主题即时预览，字体与排版保存后生效。") : "";
    }

    void Cancel(object sender, RoutedEventArgs e) => Close?.Invoke(false);


    void SetChatDirectory(string path)
    {
        ChatPath.Text = path;
        ResetChatPath.IsEnabled = !path.Equals(Preferences.DefaultChatDirectory, StringComparison.OrdinalIgnoreCase);
        if (Hint.Text == UiLanguage.T("只支持本地路径")) SelectTab(General, new());
    }

    void ResetChatDirectory(object sender, RoutedEventArgs e) => SetChatDirectory(Preferences.DefaultChatDirectory);

    void CopyVersionInfo(object sender, RoutedEventArgs e)
    {
        if (AboutHost.Content is not About about) return;
        try { Clipboard.SetText(about.VersionInfo); Hint.Text = UiLanguage.T("已复制"); }
        catch (System.Runtime.InteropServices.COMException) { Hint.Text = UiLanguage.T("剪贴板正忙，请重试。"); }
    }

    void OpenSessions(object sender, RoutedEventArgs e) => OpenFolder(Preferences.SessionsPath);

    void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe")) { ArgumentList = { path } })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        {
            Hint.Text = UiLanguage.T("无法打开该目录，请检查路径和访问权限。");
        }
    }

    void ChooseChatDirectory(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = UiLanguage.T("对话工作目录") };
        if (Directory.Exists(ChatPath.Text)) picker.InitialDirectory = ChatPath.Text;
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        if (picker.FolderName.StartsWith(@"\\"))
        {
            Hint.Text = UiLanguage.T("只支持本地路径");
            return;
        }
        if (Preferences.InAppFolder(picker.FolderName))
        {
            Hint.Text = UiLanguage.T("请勿将数据放在程序文件夹内，卸载时该文件夹会被删除。");
            return;
        }
        SetChatDirectory(picker.FolderName);
    }

    void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var proxy = ProxyUrl.Text.Trim();
            if (proxy != "" && (!Uri.TryCreate(proxy, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
                || !uri.IsWellFormedOriginalString() || uri.Port == 0 || proxy.TrimEnd('/').Count(c => c == '/') != 2
                || proxy.IndexOfAny(['@', '?', '#', '\\']) >= 0))
            {
                General.IsChecked = true;
                ToolsGroup.IsChecked = true;
                SelectTab(General, e);
                Proxy.IsChecked = true;
                ProxyUrl.BringIntoView();
                ProxyUrl.Focus();
                Hint.Text = UiLanguage.T("请填写 HTTP 或 HTTPS 代理地址，不含账号、密码、路径或参数。");
                return;
            }
            agentDraft?.Global.Validate();
            if (agentDraft != null && root != null) agentDraft.For(root).Validate();
            if (ModelPanel.Content is ModelPanel panel) panel.ApplyTo(options);
            options.ExpandSteps = ExpandSteps.IsChecked == true;
            options.ExpandThinking = ExpandThinking.IsChecked == true;
            options.SelectionMenu = SelectionMenu.IsChecked == true;
            options.ShowInput = ShowInput.IsChecked == true;
            options.ShowOutput = ShowOutput.IsChecked == true;
            options.ShowCache = ShowCache.IsChecked == true;
            options.ShowCost = ShowCost.IsChecked == true;
            options.ShowContext = ShowContext.IsChecked == true;
            options.CacheMiss = CacheMiss.IsChecked == true;
            options.CacheWarm = CacheWarm.IsChecked == true;
            options.CompactionCost = CompactionCost.IsChecked == true;
            options.DroppedReasoning = DroppedReasoning.IsChecked == true;
            options.UsePowerShell = UsePowerShell.IsChecked == true;
            options.SystemProxy = Proxy.IsChecked == true;
            options.Notifications = Notifications.IsChecked == true;
            options.NotifyComplete = NotifyComplete.IsChecked == true;
            options.NotifyInput = NotifyInput.IsChecked == true;
            options.CtrlEnter = CtrlEnterKey.IsChecked == true;
            options.SteerAll = SteerAll.IsChecked == true;
            options.QueueWhileBusy = QueueWhileBusy.IsChecked == true;
            options.FilesTab = FilesTab.IsChecked == true;
            options.ProxyUrl = proxy;
            static string[] Selected(Panel panel) => panel.Children.Cast<ToggleButton>().Where(b => b.IsChecked == true).Select(b => (string)b.Content).ToArray();
            var previous = (options.ChatDirectory, options.RetentionDays, options.Fonts, options.Tools, options.WebTools);
            options.Tools = Selected(Tools);
            options.WebTools = Selected(WebTools);
            options.Language = (string)Languages.Children.Cast<RadioButton>().Single(b => b.IsChecked == true).Tag;
            var retention = Retention.Children.Cast<RadioButton>().Single(b => b.IsChecked == true);
            options.Fonts = AppearancePanel.SelectedFonts;
            options.ChatDirectory = ChatPath.Text;
            options.RetentionDays = int.Parse((string)retention.Tag);
            var previousAgents = options.Subagents;
            if (agentDraft != null) options.Subagents = agentDraft;
            try { options.Save(Theme.Current); }
            catch
            {
                options.Subagents = previousAgents;
                (options.ChatDirectory, options.RetentionDays, options.Fonts, options.Tools, options.WebTools) = previous;
                throw;
            }
            Close?.Invoke(true);
        }
        catch (Exception ex) { Hint.Text = ex.Message; }
    }
}
