using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        Tree.OpenFile = path =>
        {
            if (active == null) return;
            Viewer.Open(active.Root, path);
            RightPanel.Visibility = Visibility.Visible;
            ArrangePanes();
        };
        Tree.SwitchRoot = root => Select(root);
        Viewer.CloseRequested = () => CloseFile();
        Viewer.ExpandRequested = () => { expanded = !expanded; ArrangePanes(); };
        Viewer.Mention = path =>
        {
            expanded = false;
            ArrangePanes();
            Input.SelectedText = path.Contains(' ') ? $"@\"{path}\" " : $"@{path} ";
            Input.CaretIndex = Input.SelectionStart + Input.SelectionLength;
            Input.Focus();
        };
        RebuildList();
        UpdateControls();
    }

    void OnResize(object sender, SizeChangedEventArgs e)
    {
        Tree.MaxHeight = Layout.ActualHeight * .44;
        if (RightPanel.IsVisible && !expanded)
            FileCol.MaxWidth = Math.Max(295, Layout.ActualWidth - SideCol.Width.Value - 316);
    }

    void ArrangePanes()
    {
        bool files = RightPanel.Visibility == Visibility.Visible;
        bool left = sidebar && !expanded;
        Side.Visibility = left ? Visibility.Visible : Visibility.Collapsed;
        SideCol.Width = new(left ? 286 : 0);
        Chat.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ChatCol.Width = expanded ? new(0) : new(1, GridUnitType.Star);
        Divider.Visibility = files && !expanded ? Visibility.Visible : Visibility.Collapsed;
        FileCol.MinWidth = files && !expanded ? 295 : 0;
        FileCol.MaxWidth = expanded ? double.PositiveInfinity : Math.Max(295, Layout.ActualWidth - SideCol.Width.Value - 316);
        FileCol.Width = expanded ? new(1, GridUnitType.Star) : new(files ? Math.Clamp(Layout.ActualWidth * .255, 320, 520) : 0);
        Viewer.IsExpanded = expanded;
    }

    bool CloseFile()
    {
        if (!Viewer.TryClose()) return false;
        expanded = false;
        RightPanel.Visibility = Visibility.Collapsed;
        ArrangePanes();
        return true;
    }

    void ToggleSide(object sender, RoutedEventArgs e)
    {
        sidebar = !sidebar;
        ArrangePanes();
    }

    void RebuildList()
    {
        Projects.Children.Clear();
        string filter = Filter.Text.Trim();
        foreach (string root in state.Roots)
        {
            var rows = state.Sessions.Where(s => s.Root == root &&
                (s.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || root.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
            if (rows.Count == 0 && filter.Length > 0 && !root.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            bool hidden = filter == "" && collapsed.Contains(root);
            var row = new DockPanel();
            var toggle = new Button { Width = 19, Content = new Icon { Kind = hidden ? "chevRight" : "chevDown", Width = 12, Height = 12 },
                Padding = new(0), ToolTip = "展开或收起会话" };
            toggle.Click += (_, _) =>
            {
                if (!collapsed.Add(root)) collapsed.Remove(root);
                RebuildList();
            };
            row.Children.Add(toggle);
            var name = new DirectoryInfo(root).Name;
            var project = RowButton(name, root);
            project.FontWeight = FontWeights.SemiBold;
            project.Click += (_, _) => Select(root);
            row.Children.Add(project);
            Projects.Children.Add(row);
            if (hidden) continue;
            foreach (var saved in rows)
            {
                var entry = RowButton(saved.Title, $"{saved.Engine} · {saved.Title}");
                entry.Padding = new(20, 2, 10, 2);
                if (saved == active)
                {
                    entry.Background = new SolidColorBrush(Color.FromRgb(228, 228, 228));
                    entry.FontWeight = FontWeights.Medium;
                }
                entry.Click += (_, _) => Select(root, saved);
                Projects.Children.Add(entry);
            }
        }
        OpenLabel.Text = state.Roots.Count == 0 ? "打开项目…" : "打开其他项目…";
    }

    static Button RowButton(string text, string tip) => new()
    {
        Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
        ToolTip = tip, Height = 28, Padding = new(1, 2, 4, 2), HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Foreground = new SolidColorBrush(Color.FromRgb(32, 32, 32))
    };

    void Find(object sender, RoutedEventArgs e)
    {
        sidebar = true;
        expanded = false;
        ArrangePanes();
        if (Filter.Visibility == Visibility.Visible)
        {
            Filter.Clear();
            Filter.Visibility = Visibility.Collapsed;
        }
        else
        {
            Filter.Visibility = Visibility.Visible;
            Filter.Focus();
        }
    }

    void FilterChanged(object sender, TextChangedEventArgs e) => RebuildList();

    void Pick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择可信项目文件夹" };
        if (picker.ShowDialog(this) == true) Select(picker.FolderName);
    }

    void NewTask(object sender, RoutedEventArgs e)
    {
        if (active == null) Pick(sender, e);
        else Select(active.Root);
    }

    async void Select(string root, Session? saved = null)
    {
        if (busy || connecting || sending) { Notify("请等待当前任务结束，或先停止任务。"); return; }
        if (!Directory.Exists(root)) { Notify("找不到该项目目录。", true); return; }
        root = state.Roots.Find(p => p.Equals(root, StringComparison.OrdinalIgnoreCase)) ?? root;
        if (!state.Roots.Contains(root) && !Dialog.Confirm($"信任并打开此项目？\n\n{root}\n\nAgent 可读取项目文件，并按所选引擎的权限运行工具。")) return;
        bool changed = root != active?.Root;
        if (changed && !CloseFile()) return;
        Disconnect();
        if (active != null && (Input.Text.Length != 0 || Pictures.Children.Count > 0))
            drafts[(active.Root, state.Sessions.Contains(active) ? active.Id : null)] = (Input.Text, Images());
        active = saved ?? new Session { Root = root, Engine = state.Engine };
        if (!state.Roots.Contains(root)) state.Roots.Insert(0, root);
        collapsed.Remove(root);
        Filter.Clear();
        Filter.Visibility = Visibility.Collapsed;
        RebuildList();
        SaveState();
        Tree.Visibility = Visibility.Visible;
        if (changed) _ = Tree.LoadAsync(root);
        Messages.Children.Clear();
        historyBuffer.Clear();
        Pictures.Children.Clear();
        streaming = null;
        follow = true;
        Input.Clear();
        if (drafts.Remove((root, active.Id), out var draft))
        {
            Input.Text = draft.Text;
            foreach (var path in draft.Images) AddImage(path);
        }
        Heading.Text = new DirectoryInfo(root).Name + "  /  " + active.Title;
        Prompt.Text = "今天想完成什么？";
        StartButton.Visibility = Visibility.Collapsed;
        Welcome.Visibility = Visibility.Visible;
        Notify("");
        UpdateControls();
        Input.Focus();
        if (saved != null) await Connect();
    }

    void SaveState()
    {
        try { state.Save(); }
        catch (Exception ex) { Notify("未能保存会话索引。 " + ex.Message, true); }
    }

    void ShowSettings(object sender, RoutedEventArgs e)
    {
        var settings = new Settings(state, active?.Root, sender == Model);
        settings.Close = saved =>
        {
            Overlay.Child = null;
            Overlay.Visibility = Visibility.Collapsed;
            Layout.IsEnabled = true;
            if (saved && !busy && !connecting)
            {
                Disconnect();
                if (active != null && !state.Sessions.Contains(active))
                    active = new Session { Root = active.Root, Engine = state.Engine };
                Notify("");
                UpdateControls();
            }
            Input.Focus();
        };
        Overlay.Child = settings;
        Overlay.Visibility = Visibility.Visible;
        Layout.IsEnabled = false;
        settings.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    void Keys(object sender, KeyEventArgs e)
    {
        if (Overlay.Child is Settings settings)
        {
            if (e.Key == Key.Escape) { settings.Close?.Invoke(false); e.Handled = true; }
            return;
        }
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
        if ((busy && !Dialog.Confirm("仍有任务在运行，停止任务并退出？")) ||
            ((Input.Text.Length != 0 || Pictures.Children.Count > 0 || drafts.Count != 0) && !Dialog.Confirm("仍有未发送的消息，放弃草稿并退出？")) ||
            !Viewer.TryClose()) { e.Cancel = true; return; }
        Disconnect();
    }
}
