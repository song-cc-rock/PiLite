using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PiLite;

internal sealed partial class FilePane : UserControl
{
    public Action? CloseRequested, ExpandRequested, Saved;
    public Action<string>? Mention;
    public bool IsExpanded { set => ExpandIcon.Kind = value ? "compress" : "expand"; }

    sealed class Tab(string path, string kind, UIElement view, int number = 1)
    {
        public string Path => path;
        public string Root => (view as FileDocument)?.Root ?? path;
        public int Number => number;
        public string Title { get; } = (System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path)
            + (number > 1 ? $" ({number})" : "");
        public Icon Glyph { get; } = new() { Kind = kind, Width = 13, Height = 13 };
        public UIElement View => view;
        public TextBlock? Mark => (view as FileDocument)?.Modified;
    }

    sealed class ProjectTabs(string root) : ObservableCollection<Tab>
    {
        public string Root => root;
        public Tab? Selected;
        public bool Hidden, Expanded;
    }

    readonly Dictionary<string, ProjectTabs> projects = new(StringComparer.OrdinalIgnoreCase);
    ProjectTabs current = new("");

    public FilePane()
    {
        InitializeComponent();
        Tabs.ItemsSource = current;
    }

    public (bool HasTabs, bool Hidden, bool Expanded) SwitchProject(string root, bool hidden, bool expanded)
    {
        // 只切换标签栏，页面始终挂在原来的可视树上，保留原生终端和编辑器状态。
        current.Selected = Tabs.SelectedItem as Tab;
        current.Hidden = hidden;
        current.Expanded = expanded;
        if (root.Length > 0) root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        current = projects.GetValueOrDefault(root) ?? new(root);
        Tabs.ItemsSource = current;
        Tabs.SelectedItem = current.Selected;
        return (current.Count > 0, current.Hidden, current.Expanded);
    }

    string SelectRoot(string root)
    {
        if (!current.Root.Equals(root, StringComparison.OrdinalIgnoreCase)) SwitchProject(root, false, false);
        return current.Root;
    }

    public void Open(string root, string path, bool diff = false, int line = 0, int column = 0, bool externalPreview = false)
    {
        root = SelectRoot(root);
        path = Path.GetFullPath(path, root);
        var tab = current.FirstOrDefault(t => t.View is FileDocument && t.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (tab == null)
        {
            var document = new FileDocument(root, path, this, diff, externalPreview);
            tab = new(path, Icon.FileKind(path), document);
            Add(tab);
        }
        else Tabs.SelectedItem = tab;
        if (diff) ((FileDocument)tab.View).OpenDiff();
        else if (line > 0) ((FileDocument)tab.View).GoTo(line, column);
    }

    internal void RefreshTerminalFonts()
    {
        foreach (var terminal in Pages.Children.OfType<TerminalPane>()) terminal.RefreshFont();
    }

    public void OpenTerminal(string root, bool createNew = false)
    {
        root = SelectRoot(root);
        var terminals = current.Where(t => t.View is not FileDocument && t.Path.Equals(root, StringComparison.OrdinalIgnoreCase));
        if (!createNew && terminals.FirstOrDefault() is { } tab) Tabs.SelectedItem = tab;
        else Add(new(root, "terminal", new TerminalPane(root, () => OpenTerminal(root, true)), (terminals.LastOrDefault()?.Number ?? 0) + 1));
    }

    void Add(Tab tab)
    {
        if (current.Count == 0) projects[tab.Root] = current;
        current.Add(tab);
        Pages.Children.Add(tab.View);
        Tabs.SelectedItem = tab;
    }

    void SwitchTab(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedIndex < 0 && e.RemovedItems.Count > 0 && Tabs.Items.Contains(e.RemovedItems[0]))
        {
            Tabs.SelectedItem = e.RemovedItems[0];
            return;
        }
        foreach (Tab tab in e.RemovedItems) tab.View.Visibility = Visibility.Collapsed;
        foreach (Tab tab in e.AddedItems)
        {
            tab.View.Visibility = Visibility.Visible;
            Tabs.ScrollIntoView(tab);
        }
    }

    void ScrollTabs(object sender, MouseWheelEventArgs e)
    {
        if (Tabs.Template.FindName("PART_ScrollViewer", Tabs) is not ScrollViewer scroll || scroll.ScrollableWidth <= 0) return;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    IEnumerable<Tab> AllTabs => projects.Values.SelectMany(tabs => tabs);

    public bool TryClose() => CloseTabs(AllTabs.ToArray(), notify: false);

    public bool TryClosePath(string path) => CloseTabs(AllTabs.Where(tab =>
    {
        if (tab.View is not FileDocument doc) return false;
        string relative = Path.GetRelativePath(Path.GetFullPath(path, doc.Root), tab.Path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\");
    }).ToArray());

    bool CloseTabs(Tab[] tabs, bool notify = true)
    {
        // 所有草稿确认完再移除，取消关闭时仍保留其它标签的编辑状态。
        foreach (var tab in tabs)
            if (tab.View is FileDocument doc && !doc.ConfirmClose()) return false;
        int index = Tabs.SelectedIndex;
        foreach (var tab in tabs)
        {
            var group = projects[tab.Root];
            group.Remove(tab);
            if (group.Selected == tab) group.Selected = group.FirstOrDefault();
            if (group.Count == 0) projects.Remove(tab.Root);
            Pages.Children.Remove(tab.View);
            (tab.View as IDisposable)?.Dispose();
        }
        if (current.Count > 0 && Tabs.SelectedIndex < 0) Tabs.SelectedIndex = Math.Clamp(index, 0, current.Count - 1);
        if (notify && index >= 0 && current.Count == 0) CloseRequested?.Invoke();
        return true;
    }

    void Shortcut(object sender, KeyEventArgs e)
    {
        if (Tabs.SelectedItem is not Tab { View: FileDocument } tab || Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.W) CloseTabs([tab]);
        else if (e.Key == Key.Tab) Tabs.SelectedIndex = (Tabs.SelectedIndex + 1) % Tabs.Items.Count;
        else return;
        e.Handled = true;
    }

    void MiddleClose(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        e.Handled = true;
        CloseTab(sender, e);
    }

    void CloseTab(object sender, RoutedEventArgs e) => CloseTabs([(Tab)((FrameworkElement)sender).DataContext]);
    void Expand(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke();
}
