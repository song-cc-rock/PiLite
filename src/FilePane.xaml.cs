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
        public int Number => number;
        public string Title { get; } = (System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path)
            + (number > 1 ? $" ({number})" : "");
        public Icon Glyph { get; } = new() { Kind = kind, Width = 13, Height = 13 };
        public UIElement View => view;
        public TextBlock? Mark => (view as FileDocument)?.Modified;
    }

    public FilePane() => InitializeComponent();

    public void Open(string root, string path, bool diff = false)
    {
        root = Path.GetFullPath(root);
        path = Path.GetFullPath(path, root);
        var tab = Tabs.Items.Cast<Tab>().FirstOrDefault(t => t.View is FileDocument && t.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (tab == null)
        {
            var document = new FileDocument(root, path, this, diff);
            string kind = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".md" or ".markdown" => "markdown", ".toml" => "toml", _ => "document"
            };
            tab = new(path, kind, document);
            Add(tab);
        }
        else Tabs.SelectedItem = tab;
        if (diff) ((FileDocument)tab.View).OpenDiff();
    }

    public void OpenTerminal(string root, bool createNew = false)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var terminals = Tabs.Items.Cast<Tab>().Where(t => t.View is not FileDocument && t.Path.Equals(root, StringComparison.OrdinalIgnoreCase));
        if (!createNew && terminals.FirstOrDefault() is { } tab) Tabs.SelectedItem = tab;
        else Add(new(root, "terminal", new TerminalPane(root, () => OpenTerminal(root, true)), (terminals.LastOrDefault()?.Number ?? 0) + 1));
    }

    void Add(Tab tab)
    {
        Tabs.Items.Add(tab);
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

    public bool TryClose() => CloseTabs(Tabs.Items.Cast<Tab>().ToArray(), notify: false);

    public bool TryClosePath(string path) => CloseTabs(Tabs.Items.Cast<Tab>().Where(tab =>
    {
        if (tab.View is not FileDocument doc) return false;
        string relative = Path.GetRelativePath(Path.GetFullPath(path, doc.Root), tab.Path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(@"..\");
    }).ToArray());

    bool CloseTabs(Tab[] tabs, bool notify = true)
    {
        if (tabs.Any(t => t.View is TerminalPane { Running: true }) &&
            !Dialog.Confirm(UiLanguage.T("关闭终端会结束其中的进程，继续吗？"), "关闭")) return false;
        // 所有草稿确认完再移除，取消关闭时仍保留其它标签的编辑状态。
        foreach (var tab in tabs)
            if (tab.View is FileDocument doc && !doc.ConfirmClose()) return false;
        int index = Tabs.SelectedIndex;
        foreach (var tab in tabs)
        {
            Tabs.Items.Remove(tab);
            Pages.Children.Remove(tab.View);
            (tab.View as IDisposable)?.Dispose();
        }
        if (Tabs.Items.Count > 0 && Tabs.SelectedIndex < 0) Tabs.SelectedIndex = Math.Min(index, Tabs.Items.Count - 1);
        if (notify && tabs.Length > 0 && Tabs.Items.Count == 0) CloseRequested?.Invoke();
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
