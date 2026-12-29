using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static PiLite.UiLanguage;

namespace PiLite;

public partial class MainWindow
{
    static DateTime? Modified(Session session)
    {
        if (session.UpdatedAt is { } time) return time;
        if (session.IsArchive || !string.Equals(Path.GetDirectoryName(session.Id), Preferences.SessionsPath,
            StringComparison.OrdinalIgnoreCase) || !File.Exists(session.Id)) return null;
        try { return session.UpdatedAt = File.GetLastWriteTimeUtc(session.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static string Age(Session session)
    {
        if (Modified(session) is not { } time) return "";
        var age = DateTime.UtcNow - time;
        if (age.TotalMinutes < 1) return T("刚刚");
        if (age.TotalHours < 1) return string.Format(T("{0}分钟前"), age.Minutes);
        if (age.TotalDays < 1) return string.Format(T("{0}小时前"), age.Hours);
        return string.Format(T("{0}天前"), age.Days);
    }

    void AddSidebarRow(string root, Session? saved, bool hidden)
    {
        bool project = saved == null;
        bool pinned = saved?.Pinned ?? state.PinnedRoots.Contains(root);
        var line = new DockPanel { Height = 28, Margin = new(0, 0, 4, 0) };
        var row = new Border { Child = line, Style = (Style)FindResource("ProjectRow"),
            Margin = new(0, project && Projects.Children.Count > 0 ? 8 : 0, 0, 0) };
        Projects.Children.Add(row);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        DockPanel.SetDock(actions, Dock.Right);
        line.Children.Add(actions);
        var age = new TextBlock { Text = saved == null ? "" : Age(saved), FontSize = 11, Margin = new(4, 0, 5, 0),
            Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(age, Dock.Right);
        line.Children.Add(age);

        Button ActionButton(string kind, string tip) => new() { Style = (Style)FindResource("PanelAction"),
            Width = 24, Height = 24, Content = new Icon { Kind = kind, Width = 13, Height = 13 }, ToolTip = T(tip) };
        if (saved == null)
        {
            var toggle = ActionButton(hidden ? "chevRight" : "chevDown", "展开或收起会话");
            toggle.Width = 20;
            toggle.Click += (_, _) =>
            {
                if (!collapsed.Add(root)) collapsed.Remove(root);
                RebuildList();
            };
            line.Children.Add(toggle);
            var add = ActionButton("plus", "新建对话");
            add.Click += (_, _) => Select(root);
            actions.Children.Add(add);
        }
        else
        {
            var mark = new Grid { Width = 20 };
            if (saved.Unread) mark.Children.Add(new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Theme.Accent });
            line.Children.Add(mark);
            bool archived = saved.ArchivedAt != null;
            var archive = ActionButton(archived ? "restore" : "archive", archived ? "取消归档" : "归档");
            archive.Click += (_, _) => ArchiveSessions([saved], !archived);
            actions.Children.Add(archive);
            if (saved == active) row.Background = Theme.Selected;
        }
        if (pinned) line.Children.Add(new Icon { Kind = "pin", Width = 12, Height = 12, Margin = new(0, 0, 4, 0) });
        var entry = RowButton(saved?.Title ?? ProjectName(root), saved == null ? root : $"{saved.Engine} · {saved.Title}");
        entry.Background = Brushes.Transparent;
        if (saved == null || saved.Unread) entry.FontWeight = FontWeights.SemiBold;
        else if (saved == active) entry.FontWeight = FontWeights.Medium;
        ToolTipService.SetPlacement(entry, PlacementMode.Right);
        ToolTipService.SetHorizontalOffset(entry, 8);
        entry.Click += (_, _) => Select(root, saved);
        line.Children.Add(entry);

        var more = ActionButton("more", "更多操作");
        actions.Children.Add(more);
        ContextMenu? menu = null;
        void Hover()
        {
            bool show = row.IsMouseOver || row.IsKeyboardFocusWithin || menu?.IsOpen == true;
            actions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            age.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        }
        void OpenMenu(bool cursor)
        {
            menu = SidebarMenu(row, root, saved);
            menu.PlacementTarget = more;
            menu.Placement = cursor ? PlacementMode.MousePoint : PlacementMode.Custom;
            menu.CustomPopupPlacementCallback = (size, target, _) =>
                [new(new Point(target.Width - size.Width, target.Height + 4), PopupPrimaryAxis.Horizontal),
                 new(new Point(target.Width - size.Width, -size.Height - 4), PopupPrimaryAxis.Horizontal)];
            menu.Closed += (_, _) => Hover();
            menu.IsOpen = true;
        }
        row.MouseEnter += (_, _) => Hover();
        row.MouseLeave += (_, _) => { if (saved != null) age.Text = Age(saved); Hover(); };
        row.IsKeyboardFocusWithinChanged += (_, _) => Hover();
        more.Click += (_, _) => OpenMenu(false);
        line.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenMenu(true); };
        line.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F2) RenameRow(row, root, saved);
            else if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) OpenMenu(false);
            else return;
            e.Handled = true;
        };
    }

    void SaveSidebar()
    {
        if (archiveRoot != null && !state.Sessions.Any(s => s.Root == archiveRoot && s.ArchivedAt != null)) archiveRoot = null;
        RebuildList();
        UpdateHeading();
        UpdateWelcomeProject();
        SaveState();
    }

    void RenameRow(Border row, string root, Session? saved)
    {
        var input = new TextBox { Text = saved?.Title ?? ProjectName(root), Margin = new(19, 2, 4, 2), Height = 24,
            Padding = new(5, 0, 5, 0), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, T("重命名"));
        row.Child = input;
        bool done = false;
        void Finish(bool commit)
        {
            if (done) return;
            done = true;
            string name = input.Text.Trim();
            if (!commit || name == "" || name == (saved?.Title ?? ProjectName(root))) { RebuildList(); return; }
            if (saved != null) saved.Title = name;
            else state.ProjectNames[root] = name;
            SaveSidebar();
        }
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            Finish(e.Key == Key.Enter);
        };
        input.LostKeyboardFocus += (_, _) => Finish(true);
        Dispatcher.InvokeAsync(() => { input.Focus(); input.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    bool Running(Session session) => session == active && (busy || connecting || sending);

    bool HasDraft(Session session) => session == active
        ? Input.Text.Length != 0 || Pictures.Children.Count != 0
        : drafts.ContainsKey((session.Root, session.Id));

    bool CanDelete(Session session) => !Running(session) && !HasDraft(session) &&
        (session != active || Directory.Exists(session.Root));

    void ArchiveSessions(Session[] sessions, bool archive)
    {
        foreach (var session in sessions)
        {
            if (Running(session)) { Notify(T("请等待当前任务结束，或先停止任务。")); continue; }
            session.ArchivedAt = archive ? DateTime.UtcNow : null;
            session.Pinned = session.Unread = false;
        }
        SaveSidebar();
    }

    ContextMenu SidebarMenu(Border row, string root, Session? saved)
    {
        var menu = new ContextMenu { MinWidth = saved == null ? 262 : 208, MaxWidth = 360 };
        void Add(string label, string kind, Action action, Key key = Key.None, bool enabled = true, int? count = null, bool danger = false)
        {
            var icon = new Icon { Kind = kind, Width = 13, Height = 13 };
            var item = new MenuItem { Header = T(label) + (count == null ? "" : $" · {count}"), Icon = icon,
                IsEnabled = enabled && count != 0 };
            if (danger) item.Foreground = icon.Stroke = Theme.Danger;
            item.Click += (_, _) => { menu.IsOpen = false; action(); };
            if (key != Key.None)
            {
                item.InputGestureText = key.ToString();
                menu.PreviewKeyDown += (_, e) =>
                {
                    if (!item.IsEnabled || e.Key != key || Keyboard.Modifiers != ModifierKeys.None) return;
                    e.Handled = true;
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                };
            }
            menu.Items.Add(item);
        }

        if (saved != null)
        {
            bool archived = saved.ArchivedAt != null;
            if (archived) Add("取消归档", "restore", () => ArchiveSessions([saved], false), Key.A);
            Add(saved.Pinned ? "取消置顶" : "置顶", saved.Pinned ? "unpin" : "pin", () =>
            {
                saved.ArchivedAt = null;
                saved.Pinned = !saved.Pinned;
                SaveSidebar();
            }, Key.P);
            Add("重命名", "edit", () => RenameRow(row, root, saved), Key.R);
            Add("分支", "fork", () => ForkSession(saved), Key.F, !saved.IsArchive && !saved.IsSide && !busy && !connecting && !sending);
            if (!archived)
            {
                Add(saved.Unread ? "标为已读" : "标为未读", saved.Unread ? "read" : "unread",
                    () => { saved.Unread = !saved.Unread; SaveSidebar(); }, Key.U);
                Add("归档", "archive", () => ArchiveSessions([saved], true), Key.A, !Running(saved));
            }
            Add("插入到对话", "chat", () =>
            {
                if (active == null) Select(root);
                InsertSession(saved);
            }, Key.I, !saved.IsArchive && active?.IsArchive != true && !sending);
            Add("复制会话 ID", "copy", () => CopySessionId(saved), Key.C, !string.IsNullOrWhiteSpace(saved.Id));
            menu.Items.Add(new Separator());
            Add("删除…", "trash", () => AskDelete(row, root, [saved], false), Key.D, CanDelete(saved), danger: true);
            return menu;
        }

        bool pinned = state.PinnedRoots.Contains(root);
        Add(pinned ? "取消置顶项目" : "置顶项目", pinned ? "unpin" : "pin", () =>
        {
            if (!state.PinnedRoots.Add(root)) state.PinnedRoots.Remove(root);
            SaveSidebar();
        });
        Add("重命名…", "edit", () => RenameRow(row, root, null));
        if (state.ProjectNames.ContainsKey(root)) Add("重置名称", "refresh", () => { state.ProjectNames.Remove(root); SaveSidebar(); });
        Add("在文件中打开", "folder", () =>
        {
            if (active?.Root != root) Select(root);
            if (active?.Root != root) return;
            ShowSide(true);
            Tree.SetOpen(true);
            Tree.Files.Focus();
        });
        Add("在资源管理器中打开", "reveal", () =>
        {
            if (!Directory.Exists(root)) { Notify(T("找不到该项目目录。"), true); return; }
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe")) { ArgumentList = { Path.GetFullPath(root) } }); }
            catch (Win32Exception ex) { Notify(ex.Message, true); }
        }, enabled: Directory.Exists(root));

        menu.Items.Add(new Separator());
        var band = state.Roots.Where(r => state.PinnedRoots.Contains(r) == pinned).ToList();
        int index = band.IndexOf(root);
        void Move(int offset)
        {
            int first = state.Roots.IndexOf(root), second = state.Roots.IndexOf(band[index + offset]);
            (state.Roots[first], state.Roots[second]) = (state.Roots[second], state.Roots[first]);
            SaveSidebar();
        }
        Add("上移", "chevUp", () => Move(-1), enabled: index > 0);
        Add("下移", "chevDown", () => Move(1), enabled: index < band.Count - 1);
        Add("折叠其他项目", "chevRight", () =>
        {
            collapsed.UnionWith(state.Roots);
            collapsed.Remove(root);
            RebuildList();
        }, enabled: collapsed.Contains(root) || state.Roots.Any(r => r != root && !collapsed.Contains(r)));
        Add("展开全部项目", "chevDown", () => { collapsed.Clear(); RebuildList(); }, enabled: collapsed.Count > 0);

        menu.Items.Add(new Separator());
        var all = state.Sessions.Where(s => s.Root == root).ToArray();
        var ready = all.Where(s => s.ArchivedAt == null && !s.Pinned && !s.Unread && s != active).ToArray();
        var cutoff = DateTime.UtcNow.AddDays(-7);
        var older = ready.Where(s => Modified(s) < cutoff).ToArray();
        var deletable = all.Where(CanDelete).ToArray();
        Add("归档 7 天前的会话", "archive", () => ArchiveSessions(older, true), count: older.Length);
        Add("归档全部会话", "archive", () => ArchiveSessions(ready, true), count: ready.Length);
        Add("查看已归档", "archive", () => { archiveRoot = root; CloseSearch(); RebuildList(); }, count: all.Count(s => s.ArchivedAt != null));
        Add("删除全部会话…", "trash", () => AskDelete(row, root, deletable, true), count: deletable.Length, danger: true);
        return menu;
    }

    async void ForkSession(Session source)
    {
        if (busy || connecting || sending) { Notify(T("请等待当前任务结束，或先停止任务。")); return; }
        if (!Directory.Exists(source.Root)) { Notify(T("找不到该项目目录。"), true); return; }
        var title = source.Title + " · " + T("分支");
        string path;
        try
        {
            sending = true;
            UpdateControls();
            path = await SessionFiles.ForkAsync(source, title);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Notify(ex.Message, true); return; }
        finally { sending = false; UpdateControls(); }

        var copy = new Session { Root = source.Root, Model = source.Model, Effort = source.Effort,
            OutsideScope = source.OutsideScope, Id = path, Title = title, UpdatedAt = DateTime.UtcNow };
        state.Sessions.Insert(0, copy);
        archiveRoot = null;
        SaveSidebar();
        Select(copy.Root, copy);
    }

    void CopySessionId(Session session)
    {
        try
        {
            Clipboard.SetText(session.IsArchive ? session.Id! : SessionFiles.ReadId(session));
            Notify(T("已复制"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        { Notify(ex.Message, true); }
    }

    void AskDelete(Border row, string root, Session[] sessions, bool all)
    {
        var panel = new StackPanel { Margin = new(9, 6, 9, 6) };
        row.Child = panel;
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = all
            ? string.Format(T("删除“{0}”的 {1} 个会话（含已归档）？"), ProjectName(root), sessions.Length)
            : string.Format(T("删除“{0}”？"), sessions[0].Title) });
        panel.Children.Add(new TextBlock { Text = T("会话文件将移入回收站，旧版对话仅从列表移除。"),
            Foreground = Theme.Muted, FontSize = 11, Margin = new(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap });
        var cancel = new Button { Content = T("取消") };
        var remove = new Button { Content = T("删除"), Foreground = Theme.Danger, Margin = new(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(remove);
        panel.Children.Add(buttons);
        cancel.Click += (_, _) => RebuildList();
        panel.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; RebuildList(); } };
        Dispatcher.InvokeAsync(() => cancel.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        remove.Click += (_, _) =>
        {
            string? error = null;
            foreach (var session in sessions)
            {
                if (!CanDelete(session) || !state.Sessions.Contains(session)) continue;
                try
                {
                    // 旧版对话归其他应用管理，仅移除本机索引。
                    if (session == active) Disconnect();
                    if (!session.IsArchive && File.Exists(session.Id)) SessionFiles.Recycle(session);
                    state.Sessions.Remove(session);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; break; }
            }
            if (active != null && sessions.Contains(active) && !state.Sessions.Contains(active)) Select(root);
            SaveSidebar();
            if (error != null) Notify(error, true);
        };
    }
}
