using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace PiLite;

public partial class MainWindow : Window
{
    readonly Preferences state;
    readonly HashSet<string> collapsed = new(StringComparer.OrdinalIgnoreCase);
    Session? active;
    bool expanded;
    bool sidebar = true;

    public MainWindow()
    {
        InitializeComponent();
        try { state = Preferences.Load(); }
        catch (Exception ex)
        {
            MessageBox.Show($"无法读取本地配置，已保留原文件。\n{ex.Message}", "PiLite");
            Loaded += (_, _) => Close();
            state = new();
            return;
        }
        try { state.InitializeSessions(); }
        catch (Exception ex)
        {
            MessageBox.Show($"无法切换会话目录，原记录已保留。请检查设置和磁盘权限后重启。\n当前目录：{Preferences.SessionsPath}\n{ex.Message}", "PiLite");
        }
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            // 让 DWM 管理圆角和贴边状态。玻璃边框为零时，WPF 会自行设置窗口裁剪区域。
            WindowChrome.GetWindowChrome(this).GlassFrameThickness = new(1);
            SourceInitialized += (_, _) =>
            {
                const int cornerPreference = 33;
                int round = 2;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, cornerPreference, ref round, sizeof(int));
            };
        }
        Theme.Apply(state.ThemeName);
        ApplyFonts();
        UiLanguage.Apply(this, state.Language);
        ApplyUsageDisplay();
        PreviewMouseDown += (_, _) => { if (!Suggestions.IsMouseOver && !Input.IsMouseOver) DismissSuggestions(); };
        SystemEvents.UserPreferenceChanged += SystemThemeChanged;
        StateChanged += (_, _) => FitMaximizedWindow();
        DpiChanged += (_, _) => FitMaximizedWindow();
        SourceInitialized += (_, _) => InitializeTray();
        Loaded += CleanExpiredChats;
        Loaded += RecoverImageTitles;
        Midnight.Tick += CleanExpiredChats;
        Activated += (_, _) => { ClearReminder(); ReadCompletion(); };
        Closed += (_, _) =>
        {
            RemoveTray();
            Midnight.Tick -= CleanExpiredChats;
            SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
        };
        Tree.OpenFile = (path, diff) =>
        {
            if (active == null) return;
            ShowViewer();
            Viewer.Open(active.Root, path, diff);
        };
        Tree.Terminal = () =>
        {
            if (active == null) return;
            ShowViewer();
            Viewer.OpenTerminal(active.Root);
        };
        Tree.TryClosePath = Viewer.TryClosePath;
        Tree.Body.IsVisibleChanged += (_, _) => FitFilesHeight();
        TreeDivider.DragCompleted += (_, e) =>
        {
            if (!e.Canceled && e.VerticalChange != 0 && TreeRow.Height.IsAbsolute)
                SaveFilesHeight(TreeRow.Height.Value);
        };
        Viewer.Saved = () => _ = Tree.RefreshAsync();
        Tree.SwitchRoot = root => Select(root);
        Tree.CanSwitchBranch = () => !busy && !sending && !connecting && background.Count == 0;
        Viewer.CloseRequested = CloseFile;
        Viewer.HidePane.Click += ToggleFilePane;
        Viewer.ExpandRequested = () => { expanded = !expanded; ArrangePanes(); };
        Tree.Mention = Viewer.Mention = path =>
        {
            if (active?.IsArchive == true) { Notify(UiLanguage.T("旧版对话 · 仅供查看")); return; }
            if (!Input.IsEnabled) return;
            expanded = false;
            ArrangePanes();
            var space = Input.SelectionStart > 0 && !char.IsWhiteSpace(Input.Text[Input.SelectionStart - 1]) ? " " : "";
            Input.SelectedText = space + (path.Contains(' ') ? $"@\"{path}\" " : $"@{path} ");
            Input.CaretIndex = Input.SelectionStart + Input.SelectionLength;
            Input.Focus();
        };
        RebuildList();
        UpdateControls();
    }

    void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.InvokeAsync(() => { if (Theme.Current == Theme.System) Theme.Apply(Theme.System); });

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index, uint dpi);

    void FitMaximizedWindow()
    {
        // 最大化时 Windows 将可调整大小的边框放到屏幕外，内容需退回工作区。
        const int sizeFrame = 32, paddedBorder = 92;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        uint dpi = (uint)Math.Round(96 * scale);
        Frame.Margin = WindowState == WindowState.Maximized
            ? new Thickness((GetSystemMetricsForDpi(sizeFrame, dpi) + GetSystemMetricsForDpi(paddedBorder, dpi)) / scale)
            : new Thickness(0);
    }

    void Minimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    void Maximize(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    void ExitWindow(object sender, RoutedEventArgs e) => Close();

    void OnResize(object sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged) FitFilesHeight();
        LimitPanes();
    }

    void FitFilesHeight()
    {
        bool stacked = !state.FilesTab && Tree.Visibility == Visibility.Visible && Tree.Body.Visibility == Visibility.Visible;
        TreeDivider.Visibility = stacked ? Visibility.Visible : Visibility.Collapsed;
        double available = SideBody.ActualHeight;
        TreeRow.MaxHeight = stacked ? Math.Clamp(available - 120, 30, 2000) : double.PositiveInfinity;
        TreeRow.MinHeight = stacked ? Math.Min(220, TreeRow.MaxHeight) : 0;
        // 仅限制实际显示高度，窗口放大时恢复用户上次拖到的位置。
        TreeRow.Height = stacked ? new(Math.Clamp(state.FilesHeight ?? Math.Round(available * .45),
            TreeRow.MinHeight, TreeRow.MaxHeight)) : GridLength.Auto;
    }

    void SaveFilesHeight(double? value)
    {
        if (state.FilesHeight == value) return;
        state.FilesHeight = value;
        FitFilesHeight();
        SaveState();
    }

    void LimitPanes()
    {
        // 三栏并排时先留出聊天区，再按左栏实际可用宽度限制右栏。
        double available = Math.Max(550, Layout.ActualWidth - 420);
        SideCol.MaxWidth = available - FileCol.MinWidth;
        FileCol.MaxWidth = expanded ? double.PositiveInfinity :
            Math.Clamp(available - Math.Min(SideCol.Width.Value, SideCol.MaxWidth), 300, 1200);
    }

    const double DefaultSideWidth = 286;
    double sideWidth = DefaultSideWidth;
    double DefaultFileWidth => Math.Clamp(Layout.ActualWidth * .42, 360, 640);
    double fileWidth;

    void ToggleFilePane(object sender, RoutedEventArgs e)
    {
        expanded = false;
        RightPanel.Visibility = RightPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        RestorePane.Visibility = RightPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ArrangePanes();
    }

    void ResetDivider(object sender, MouseButtonEventArgs e)
    {
        if (sender == TreeDivider) SaveFilesHeight(null);
        else if (sender == SideDivider) SideCol.Width = new(DefaultSideWidth);
        else FileCol.Width = new(DefaultFileWidth);
        e.Handled = true;
    }

    void DividerKey(object sender, KeyEventArgs e)
    {
        double step = ((GridSplitter)sender).KeyboardIncrement = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 32 : 12;
        if (sender == TreeDivider)
        {
            if (e.Key == Key.Enter) SaveFilesHeight(null);
            else if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
            {
                double height = e.Key switch
                {
                    Key.Up => TreeRow.ActualHeight + step, Key.Down => TreeRow.ActualHeight - step,
                    Key.Home => TreeRow.MinHeight, _ => TreeRow.MaxHeight
                };
                SaveFilesHeight(Math.Clamp(height, TreeRow.MinHeight, TreeRow.MaxHeight));
            }
            else return;
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Enter or Key.Home or Key.End)) return;
        var column = sender == SideDivider ? SideCol : FileCol;
        var normal = sender == SideDivider ? DefaultSideWidth : DefaultFileWidth;
        column.Width = new(e.Key == Key.Enter ? normal : e.Key == Key.Home ? column.MinWidth : column.MaxWidth);
        e.Handled = true;
    }

    void ArrangePanes()
    {
        bool files = RightPanel.Visibility == Visibility.Visible;
        if (SideCol.Width.Value > 0) sideWidth = SideCol.Width.Value;
        if (FileCol.Width.IsAbsolute && FileCol.Width.Value > 0) fileWidth = FileCol.Width.Value;
        bool left = sidebar && !expanded;
        Side.Visibility = left ? Visibility.Visible : Visibility.Collapsed;
        RestoreSide.Visibility = left ? Visibility.Collapsed : Visibility.Visible;
        SideCol.MinWidth = left ? 220 : 0;
        SideCol.Width = new(left ? sideWidth : 0);
        Chat.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ChatCol.Width = expanded ? new(0) : new(1, GridUnitType.Star);
        Divider.Visibility = files && !expanded ? Visibility.Visible : Visibility.Collapsed;
        FileCol.MinWidth = files && !expanded ? 300 : 0;
        LimitPanes();
        if (fileWidth == 0 && files) fileWidth = DefaultFileWidth;
        FileCol.Width = expanded ? new(1, GridUnitType.Star) : new(files ? fileWidth : 0);
        Viewer.IsExpanded = expanded;
        ReadCompletion();
    }

    void CloseFile()
    {
        expanded = false;
        RestorePane.Visibility = Visibility.Collapsed;
        RightPanel.Visibility = Visibility.Collapsed;
        ArrangePanes();
    }

    void ShowViewer()
    {
        RestorePane.Visibility = Visibility.Collapsed;
        RightPanel.Visibility = Visibility.Visible;
        ArrangePanes();
    }

    void ToggleSide(object sender, RoutedEventArgs e)
    {
        sidebar = !sidebar;
        if (!sidebar) CloseSearch();
        ArrangePanes();
    }

    // 空键只用于侧栏分组，打开会话时仍使用它自己的工作目录。
    static string GroupKey(Session session) => session.Independent ? "" : session.Root;

    string? ProjectRoot => active is { Independent: false } ? active.Root : null;

    string ProjectName(string root) => root == "" ? UiLanguage.T("会话") :
        state.ProjectNames.GetValueOrDefault(root) ?? new DirectoryInfo(root).Name;

    IEnumerable<string> ProjectRoots()
    {
        // Roots 同时记录已信任的目录。旧版独立对话删除后可能只剩时间戳目录。
        var independent = state.Sessions.Where(s => s.Independent).Select(s => s.Root).ToHashSet();
        if (active is { Independent: true }) independent.Add(active.Root);
        var projects = state.Sessions.Where(s => !s.Independent).Select(s => s.Root).ToHashSet();
        if (active is { Independent: false }) projects.Add(active.Root);
        return state.Roots.Where(root => projects.Contains(root) || !independent.Contains(root) &&
            !(Path.GetFileName(Path.GetDirectoryName(root)) == "workspaces" &&
              DateTime.TryParseExact(Path.GetFileName(root), "yyyy-MM-dd HH-mm-ss-fff", null, System.Globalization.DateTimeStyles.None, out _)))
            .OrderByDescending(state.PinnedRoots.Contains);
    }

    List<string> SidebarGroups()
    {
        var keys = ProjectRoots().ToList();
        if (state.Sessions.Any(s => GroupKey(s) == "")) keys.Add("");
        return keys;
    }

    string? archiveRoot;

    void RebuildList()
    {
        Projects.Children.Clear();
        string filter = Filter.Text.Trim();
        if (archiveRoot != null)
        {
            var back = RowButton("‹  " + UiLanguage.T("已归档") + " · " + ProjectName(archiveRoot), UiLanguage.T("返回会话"));
            back.FontWeight = FontWeights.SemiBold;
            back.Click += (_, _) => { archiveRoot = null; RebuildList(); };
            Projects.Children.Add(back);
        }
        var groups = state.Sessions.ToLookup(GroupKey);
        foreach (string root in SidebarGroups())
        {
            if (archiveRoot != null && archiveRoot != root) continue;
            bool match = root.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                ProjectName(root).Contains(filter, StringComparison.OrdinalIgnoreCase);
            var rows = groups[root].Where(s => (s.ArchivedAt != null) == (archiveRoot != null) &&
                (match || s.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))).OrderByDescending(s => s.Pinned)
                .ThenByDescending(s => s.Independent ? Modified(s) : null).ToList();
            if (!match && rows.Count == 0) continue;
            bool hidden = archiveRoot == null && filter == "" && collapsed.Contains(root);
            if (archiveRoot == null) AddSidebarRow(root, null, hidden);
            if (!hidden) foreach (var saved in rows) AddSidebarRow(saved.Root, saved, false);
        }
    }

    static Button RowButton(string text, string tip) => new()
    {
        Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
        ToolTip = tip, Height = 28, Padding = new(0, 0, 4, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Foreground = Theme.Ink
    };

    void SidePage(object sender, RoutedEventArgs e) => ShowSide(sender == FilesButton);

    void ShowSide(bool files)
    {
        bool hasProject = ProjectRoot != null;
        bool tabs = state.FilesTab && hasProject;
        files &= tabs;
        if (files) CloseSearch();
        SideTabs.Visibility = tabs ? Visibility.Visible : Visibility.Collapsed;
        ProjectList.Visibility = files ? Visibility.Collapsed : Visibility.Visible;
        FilesButton.Background = files ? Theme.Selected : Brushes.Transparent;
        SessionsButton.Background = files ? Brushes.Transparent : Theme.Selected;
        Grid.SetRow(Tree, tabs ? 0 : 1);
        Tree.Visibility = hasProject && (!tabs || files) ? Visibility.Visible : Visibility.Collapsed;
        FitFilesHeight();
    }

    void Find(object sender, RoutedEventArgs e)
    {
        if (Filter.IsVisible)
        {
            CloseSearch();
            SearchButton.Focus();
            return;
        }
        ShowSide(false);
        sidebar = true;
        expanded = false;
        ArrangePanes();
        SideTitle.Visibility = Visibility.Collapsed;
        Filter.Visibility = FilterHint.Visibility = Visibility.Visible;
        SearchButton.Background = Theme.Selected;
        Filter.Focus();
    }

    void CloseSearch()
    {
        Filter.Clear();
        Filter.Visibility = FilterHint.Visibility = Visibility.Collapsed;
        SideTitle.Visibility = Visibility.Visible;
        SearchButton.ClearValue(BackgroundProperty);
    }

    void FilterChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildList();
    }

    void Pick(object sender, RoutedEventArgs e)
    {
        var start = ProjectRoot ?? ProjectRoots().FirstOrDefault() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        SetOverlay(new FolderPicker(start, path =>
        {
            SetOverlay(null);
            if (path != null) Select(path);
            else (active == null ? (Control)StartButton : Input).Focus();
        }));
    }

    void NewTask(object sender, RoutedEventArgs e)
    {
        if (active == null) Input.Focus();
        else Select(active.Independent ? "" : active.Root);
    }

    Action? pendingSelection;

    async void Select(string root, Session? saved = null, string sidePrompt = "", bool newWorkspace = false)
    {
        // 首次发送要等 Pi 确认接收并登记会话。只保留最后一次切换，不等模型回答。
        if (sending)
        {
            pendingSelection = () => Select(root, saved, sidePrompt, newWorkspace);
            return;
        }
        pendingSelection = null;
        if (saved != null && !state.Sessions.Contains(saved)) return;
        if (saved != null && saved == active && (busy || connecting)) { CloseSearch(); Input.Focus(); return; }
        if (root.Length > 0)
        {
            if (!Directory.Exists(root)) { Notify("找不到该项目目录。", true); return; }
            root = state.Roots.Find(p => p.Equals(root, StringComparison.OrdinalIgnoreCase)) ?? root;
            if (!newWorkspace && !state.Roots.Contains(root) && !Dialog.Trust(root)) return;
        }
        var previousProject = ProjectRoot;
        bool changed = root != active?.Root;
        if (changed)
        {
            var pane = Viewer.SwitchProject(root, RestorePane.Visibility == Visibility.Visible, expanded);
            expanded = pane.Expanded;
            RightPanel.Visibility = pane.HasTabs && !pane.Hidden ? Visibility.Visible : Visibility.Collapsed;
            RestorePane.Visibility = pane.Hidden ? Visibility.Visible : Visibility.Collapsed;
            ArrangePanes();
        }
        LeaveChat();
        if (Input.Text.Length != 0 || Pictures.Children.Count > 0)
        {
            // 首页先输入再选择目录时带上草稿，不覆盖已有项目的草稿。
            string from = active?.Root ?? (saved == null && !drafts.ContainsKey((root, null)) ? root : "");
            drafts[(from, active != null && state.Sessions.Contains(active) ? active.Id : null)] = (Input.Text, Attachments(), SelectedApproval);
        }
        active = root.Length == 0 ? null : saved ?? new Session { Root = root, Independent = newWorkspace, Model = pendingModel ?? state.DefaultModel, Approval = pendingApproval,
            OutsideScope = pendingModel != null && state.Disabled.Contains(pendingModel) };
        pendingApproval = Session.NewApproval;
        if (saved != null) saved.Unread = saved.CompletedUnread = false;
        else if (active != null) pendingModel = null;
        if (saved?.ArchivedAt == null) archiveRoot = null;
        if (root.Length > 0 && !state.Roots.Contains(root)) state.Roots.Insert(0, root);
        collapsed.Remove(active == null ? "" : GroupKey(active));
        CloseSearch();
        RebuildList();
        SaveState();
        ShowSide(ProjectList.Visibility != Visibility.Visible);
        if (previousProject != ProjectRoot) _ = Tree.LoadAsync(ProjectRoot ?? "");
        Messages.Children.Clear();
        historyBuffer.Clear();
        Pictures.Children.Clear();
        follow = true;
        Input.Clear();
        if (drafts.Remove((root, active?.Id), out var draft))
        {
            if (active == null) pendingApproval = draft.Approval;
            else active.Approval = draft.Approval;
            Input.Text = draft.Text;
            foreach (var attachment in draft.Attachments) AddAttachment(attachment);
        }
        UpdateHeading();
        UpdateWelcomeProject();
        Welcome.Visibility = saved == null ? Visibility.Visible : Visibility.Collapsed;
        Notify("");
        if (active != null) ResumeChat(active);
        UpdateControls();
        Input.Focus();
        if (active == null) return;
        if (active.IsArchive) await ShowArchive(active);
        else if (saved != null && !busy)
        {
            if (sidePrompt != "") Input.Text = sidePrompt;
            if (!await Connect() || active != saved) return;
            if (saved.BackgroundError is { } error)
            {
                saved.BackgroundError = null;
                Notify(error, true);
            }
            if (sidePrompt != "" && Input.Text == sidePrompt) Submit(Send, new());
        }
    }

    async void RecoverImageTitles(object sender, RoutedEventArgs e)
    {
        Loaded -= RecoverImageTitles;
        var candidates = state.Sessions.Where(s => s.Engine == "Pi" && SessionFiles.IsImageTitle(s.Title))
            .Select(s => (Session: s, s.Title)).ToArray();
        if (candidates.Length == 0) return;
        var titles = await Task.Run(() => candidates.Select(c => SessionFiles.RecoverImageTitle(c.Session)).ToArray());
        if (!IsLoaded) return;
        bool changed = false;
        for (int i = 0; i < candidates.Length; i++)
        {
            var (session, original) = candidates[i];
            if (titles[i] is not string title || title == original || session.Title != original || !state.Sessions.Contains(session)) continue;
            session.Title = title;
            changed = true;
        }
        if (!changed) return;
        UpdateHeading();
        RebuildList();
        SaveState();
    }

    void UpdateHeading()
    {
        Heading.Text = active == null ? "" : (ProjectRoot is { } root ? ProjectName(root) + "  /  " : "") +
            (!state.Sessions.Contains(active) && active.Title == "新任务" ? UiLanguage.T("新任务") : active.Title);
    }

    void SaveState()
    {
        try { state.Save(); }
        catch (Exception ex) { Notify("未能保存会话索引。 " + ex.Message, true); }
    }

    void SetOverlay(UserControl? panel)
    {
        DismissSuggestions();
        Overlay.Child = panel;
        Overlay.Visibility = panel == null ? Visibility.Collapsed : Visibility.Visible;
        Layout.IsEnabled = panel == null;
        ReadCompletion();
        panel?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    void ApplyFonts()
    {
        Appearance.ApplyFonts(state.Fonts);
        // 只缩放会话正文，文件预览和技能说明沿用原来的排版。
        Messages.Resources["ChatZoom"] = (double)FindResource("ChatSize") * 100 / 14;
        Viewer.RefreshTerminalFonts();
    }

    void ShowSettings(object sender, RoutedEventArgs e)
    {
        var settings = new Settings(state, active?.Root, sender == Model) {
            AgentModels = EnabledModels.Concat(state.Providers.SelectMany(p => p.Models.Select(m => p.Id + "/" + m)))
                .Where(m => !state.Disabled.Contains(m)).Distinct().ToArray(), Independent = active?.Independent == true
        };
        var previousAgents = System.Text.Json.JsonSerializer.Serialize(state.Subagents);
        int retention = state.RetentionDays;
        var fonts = state.Fonts;
        var previous = EngineSettings();
        settings.Close = saved =>
        {
            if (settings.ModelPanel.Content != null && (agent == null || saved)) ResetModelCatalog();
            if (!saved) Theme.Apply(state.ThemeName);
            SetOverlay(null);
            if (settings.PluginsChanged)
            {
                commands = null;
                foreach (var chat in background.Values) chat.Reconnect = true;
                if (busy || connecting) reconnect = true;
                else Disconnect();
            }
            if (saved)
            {
                if (settings.ModelPanel.Content != null && pendingModel is { } id &&
                    !state.Providers.Any(p => id.StartsWith(p.Id + "/", StringComparison.Ordinal))) pendingModel = null;
                if (!state.Notifications) ClearReminder();
                if (fonts != state.Fonts) ApplyFonts();
                UiLanguage.Apply(this, state.Language);
                if (retention != state.RetentionDays) CleanExpiredChats(this, EventArgs.Empty);
                UpdateWelcomeProject();
                RebuildList();
                UpdateHeading();
                ShowSide(ProjectList.Visibility != Visibility.Visible);
                reconnect |= previous != EngineSettings() || settings.ModelPanel.Content != null ||
                    previousAgents != System.Text.Json.JsonSerializer.Serialize(state.Subagents);
                if (reconnect) foreach (var chat in background.Values) chat.Reconnect = true;
                if (reconnect && !busy && !connecting)
                {
                    Disconnect();
                    if (active != null && !state.Sessions.Contains(active))
                        active = new Session { Root = active.Root, Independent = active.Independent, Approval = active.Approval, Model = state.DefaultModel };
                    Notify("");
                }
                ApplyUsageDisplay();
                UpdateControls();
            }
            Input.Focus();
        };
        SetOverlay(settings);
    }

    (bool, string, string, bool, bool, bool, bool) EngineSettings() =>
        (state.SystemProxy, state.ProxyUrl, string.Join(',', state.EnabledTools.Order()), state.UsePowerShell, state.FollowAll, state.SteerAll, state.CacheMiss);

    void Keys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Projects.IsKeyboardFocusWithin) return;
        if (ModelPopup.IsOpen || Suggestions.IsVisible && e.Key == Key.Escape) return;
        if (Overlay.Child is FolderPicker) return;
        if (Overlay.Child is Settings settings)
        {
            if (e.Key == Key.Escape)
            {
                if (settings.Picker.IsVisible) settings.DismissPicker(sender, e);
                else settings.Close?.Invoke(false);
                e.Handled = true;
            }
            return;
        }
        if (Keyboard.FocusedElement is Microsoft.Terminal.Wpf.TerminalControl || Tree.IsKeyboardFocusWithin && e.Key == Key.Escape) return;
        if (e.Key == Key.Escape && expanded) { expanded = false; ArrangePanes(); e.Handled = true; return; }
        if (e.Key == Key.Escape && Filter.IsVisible) { Find(sender, e); e.Handled = true; return; }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.N: NewTask(sender, e); break;
            case Key.B: ToggleSide(sender, e); break;
            case Key.K: Find(sender, e); break;
            case Key.OemComma: ShowSettings(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (tray.Window != 0 && !quitting)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (((busy || sending || background.Count > 0) && !Dialog.Confirm(UiLanguage.T("仍有任务在运行，停止任务并退出？"), "停止并退出")) ||
            ((Input.Text.Length != 0 || Pictures.Children.Count > 0 || drafts.Count != 0 || queues.Count != 0) && !Dialog.Confirm(UiLanguage.T("仍有未发送的消息，放弃草稿并退出？"), "放弃并退出")) ||
            !Viewer.TryClose()) { e.Cancel = true; return; }
        pendingSelection = null;
        foreach (var chat in background.Values) chat.Client.Dispose();
        background.Clear();
        Disconnect();
        foreach (var session in queues.Keys.ToArray()) ClearQueue(session);
        foreach (var file in Attachments().Concat(drafts.Values.SelectMany(d => d.Attachments))) DeleteScreenshot(file);
    }
}
