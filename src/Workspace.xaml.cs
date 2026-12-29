using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PiLite;

internal sealed partial class Workspace : UserControl
{
    public Action<string, bool>? OpenFile;
    public Action<string>? SwitchRoot;
    readonly HashSet<string> expanded = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> collapsedChanges = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource loading = new(), listing = new();
    WorkspaceIndex? index;
    bool showHidden, changes, flat;
    string? selected;
    bool Searching => !string.IsNullOrWhiteSpace(Query.Text);

    public Workspace() => InitializeComponent();

    public Task RefreshAsync() => LoadAsync(Location.Text);

    public async Task LoadAsync(string root)
    {
        loading.Cancel();
        loading.Dispose();
        loading = new();
        var token = loading.Token;
        listing.Cancel();
        index = null;
        if (Location.Text != root)
        {
            expanded.Clear();
            collapsedChanges.Clear();
            selected = null;
            changes = false;
            SearchBar.Visibility = Visibility.Collapsed;
            Query.Clear();
            Files.Items.Clear();
            CountLabel.Text = "";
            Branch.Visibility = Visibility.Collapsed;
        }
        Location.Text = root;
        Location.ToolTip = root;
        Tools.IsEnabled = root.Length > 0;
        if (root.Length == 0) return;
        var trees = LoadTrees(root, token);
        try
        {
            var loaded = await WorkspaceIndex.LoadAsync(root, token);
            if (token.IsCancellationRequested) return;
            index = loaded;
            int count = index.Changes.Count;
            ChangesButton.IsEnabled = count > 0;
            CountLabel.Text = count == 0 ? "" : $" · {count}";
            if (count == 0) changes = false;
            await Task.WhenAll(RenderAsync(), trees);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested) Message(Files, "无法读取目录", ex.Message);
        }
    }

    async Task LoadTrees(string root, CancellationToken token)
    {
        try
        {
            var result = await Git(root, "worktree", "list", "--porcelain", "-z");
            if (!token.IsCancellationRequested) BindTrees(root, result);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            if (!token.IsCancellationRequested) Branch.Visibility = Visibility.Collapsed;
        }
    }

    static void Message(ItemsControl parent, string text, string? reason = null)
    {
        parent.Items.Clear();
        parent.Items.Add(new TreeViewItem { Header = UiLanguage.T(text), ToolTip = reason, IsEnabled = false });
    }

    static void Highlight(Button button, bool on)
    {
        ((Icon)button.Content).Stroke = on ? Theme.Accent : Theme.Muted;
        if (on) button.Background = Theme.Selected;
        else button.ClearValue(BackgroundProperty);
    }

    async Task RenderAsync(bool debounce = false, bool openFirst = false)
    {
        listing.Cancel();
        listing.Dispose();
        listing = new();
        var token = listing.Token;
        Highlight(HiddenButton, showHidden);
        Highlight(ChangesButton, changes);
        Highlight(SearchButton, SearchBar.Visibility == Visibility.Visible);
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChangesBar.Visibility = changes ? Visibility.Visible : Visibility.Collapsed;
        if (index == null) return;
        try
        {
            if (Searching)
            {
                Message(Files, "正在读取…");
                if (debounce) await Task.Delay(160, token);
                var results = await index.SearchAsync(Query.Text, showHidden, token);
                if (token.IsCancellationRequested) return;
                Files.Items.Clear();
                if (results.Count == 0) Message(Files, "未找到匹配的文件");
                else
                {
                    AddMatches(Files, Location.Text, results);
                    if (openFirst) OpenNode(FirstFile(Files));
                }
            }
            else if (changes)
            {
                ChangesLabel.Text = UiLanguage.T("查看变更") + CountLabel.Text;
                ViewMode.SetResourceReference(ContentProperty, flat ? "切换为目录树" : "切换为列表");
                Files.Items.Clear();
                var files = index.Changes.Keys.Select(path => new FileInfo(path));
                if (flat)
                {
                    foreach (var file in files) AddRow(Files, file, label: Path.GetRelativePath(Location.Text, file.FullName));
                }
                else AddMatches(Files, Location.Text, files);
            }
            else await LoadFiles(Files, Location.Text, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested) Message(Files, "无法读取目录", ex.Message);
        }
    }

    record Row(Icon Symbol, string? Mark, Brush Color);

    TreeViewItem AddRow(ItemsControl parent, FileSystemInfo entry, bool hidden = false, string? label = null)
    {
        var path = entry.FullName;
        var status = index!.Status(path);
        string kind = entry is DirectoryInfo ? "folder" : entry.Extension.ToLowerInvariant() switch
        {
            ".md" or ".markdown" => "markdown", ".toml" => "toml", _ => "document"
        };
        var color = status switch { "?" or "A" => Theme.Success, "D" or "C" => Theme.Danger, "R" => Theme.Accent, _ => Theme.Warning };
        var node = new TreeViewItem
        {
            Header = label ?? entry.Name, ToolTip = path, Tag = entry,
            DataContext = new Row(new Icon { Kind = kind, Opacity = hidden ? .6 : 1 },
                status switch { "." => "●", "?" => "U", _ => status }, color),
            Padding = new(parent is TreeViewItem folder ? folder.Padding.Left + 14 : 8, 0, 6, 0),
            Foreground = hidden ? Theme.Muted : Theme.Ink
        };
        parent.Items.Add(node);
        if (string.Equals(path, selected, StringComparison.OrdinalIgnoreCase)) node.IsSelected = true;
        return node;
    }

    // 搜索和变更只展开结果所在的目录，不读取无关的同级文件。
    void AddMatches(ItemsControl parent, string directory, IEnumerable<FileInfo> files)
    {
        var groups = files.GroupBy(file =>
        {
            string relative = Path.GetRelativePath(directory, file.FullName);
            int slash = relative.IndexOf(Path.DirectorySeparatorChar);
            return slash < 0 ? "" : relative[..slash];
        }, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups.OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key.Length == 0)
            {
                foreach (var file in group) AddRow(parent, file);
                continue;
            }
            var folder = new DirectoryInfo(Path.Combine(directory, group.Key));
            var node = AddRow(parent, folder);
            AddMatches(node, folder.FullName, group);
            node.IsExpanded = !changes || !collapsedChanges.Contains(folder.FullName);
        }
    }

    static TreeViewItem FirstFile(ItemsControl parent)
    {
        var first = (TreeViewItem)parent.Items[0];
        return first.Tag is FileInfo ? first : FirstFile(first);
    }

    async Task LoadFiles(ItemsControl parent, string path, CancellationToken token)
    {
        try
        {
            var children = await index!.ListAsync(path, showHidden, token);
            if (token.IsCancellationRequested) return;
            parent.Items.Clear();
            foreach (var (child, hidden) in children)
            {
                var node = AddRow(parent, child, hidden);
                if (child is DirectoryInfo)
                {
                    node.Items.Add(UiLanguage.T("正在读取…"));
                    if (expanded.Contains(child.FullName)) node.IsExpanded = true;
                }
            }
            if (children.Count == 0) Message(parent, "空文件夹");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested) Message(parent, "无法读取目录", ex.Message);
        }
    }

    async void ExpandFolder(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not TreeViewItem { Tag: DirectoryInfo folder, DataContext: Row row } node) return;
        row.Symbol.Kind = "folderOpen";
        if (Searching) return;
        if (changes) collapsedChanges.Remove(folder.FullName);
        else if (index != null)
        {
            expanded.Add(folder.FullName);
            if (node.Items.Count > 0 && node.Items[0] is string)
                await LoadFiles(node, folder.FullName, listing.Token);
        }
    }

    void CollapseFolder(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not TreeViewItem { Tag: DirectoryInfo folder, DataContext: Row row }) return;
        row.Symbol.Kind = "folder";
        if (Searching) return;
        if (changes) collapsedChanges.Add(folder.FullName);
        else expanded.Remove(folder.FullName);
    }

    void OpenRow(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount != 1 || ((Border)sender).TemplatedParent is not TreeViewItem node) return;
        node.Focus();
        node.IsSelected = true;
        OpenNode(node);
    }

    void OpenByKey(object sender, KeyEventArgs e)
    {
        if (Files.SelectedItem is not TreeViewItem { Tag: FileSystemInfo } node) return;
        if (e.Key == Key.Enter) OpenNode(node);
        else if (e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
            ShowMenu(node, (FrameworkElement)node.Template.FindName("PART_Header", node));
        else return;
        e.Handled = true;
    }

    void OpenNode(TreeViewItem node)
    {
        if (node.Tag is FileInfo file)
        {
            selected = file.FullName;
            OpenFile?.Invoke(file.FullName, changes || index?.Status(file.FullName) == "D");
        }
        else if (node.Tag is DirectoryInfo) node.IsExpanded = !node.IsExpanded;
    }

    void FitTools(object sender, SizeChangedEventArgs e)
    {
        Tools.Width = Math.Clamp(e.NewSize.Width - 70, 140, 168);
        Branch.MaxWidth = e.NewSize.Width * .55;
    }

    void SetOpen(bool open)
    {
        Body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        Chevron.LayoutTransform = new RotateTransform(open ? 0 : -90);
    }

    void Toggle(object sender, RoutedEventArgs e) => SetOpen(Body.Visibility != Visibility.Visible);

    async void Refresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    void RevealFolder(string path)
    {
        SetOpen(true);
        changes = false;
        SearchBar.Visibility = Visibility.Collapsed;
        Query.Clear();
        var root = Path.TrimEndingDirectorySeparator(Location.Text);
        for (var dir = new DirectoryInfo(path); dir != null && !dir.FullName.Equals(root, StringComparison.OrdinalIgnoreCase); dir = dir.Parent)
            expanded.Add(dir.FullName);
    }

    async void ToggleHidden(object sender, RoutedEventArgs e)
    {
        showHidden = !showHidden;
        await RenderAsync();
    }

    async void ToggleChanges(object sender, RoutedEventArgs e)
    {
        changes = !changes || Body.Visibility != Visibility.Visible;
        SetOpen(true);
        SearchBar.Visibility = Visibility.Collapsed;
        Query.Clear();
        await RenderAsync();
    }

    async void ToggleView(object sender, RoutedEventArgs e)
    {
        flat = !flat;
        await RenderAsync();
    }

    async void ToggleSearch(object sender, RoutedEventArgs e)
    {
        bool open = SearchBar.Visibility != Visibility.Visible || Body.Visibility != Visibility.Visible;
        SetOpen(true);
        changes = false;
        SearchBar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open) Query.Focus();
        else { Query.Clear(); SearchButton.Focus(); }
        await RenderAsync();
    }

    async void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchBar.Visibility == Visibility.Visible) await RenderAsync(debounce: true);
    }

    async void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape && !(e.Key == Key.Enter && Searching)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) ToggleSearch(sender, e);
        else await RenderAsync(openFirst: true);
    }

    void SelectTree(object sender, RoutedEventArgs e) => Branch.ContextMenu!.IsOpen = true;

    void BindTrees(string root, string result)
    {
        var menu = new ContextMenu { PlacementTarget = Branch, Placement = PlacementMode.Bottom,
            VerticalOffset = 4, MinWidth = 258, MaxWidth = 360, MaxHeight = 400 };
        string? main = null, current = null;
        foreach (var record in result.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\0');
            var path = Path.GetFullPath(fields[0]["worktree ".Length..]);
            if (fields.Contains("bare") || !Directory.Exists(path)) continue;
            main ??= path;
            const string prefix = "branch refs/heads/";
            var branch = fields.FirstOrDefault(f => f.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
            var head = fields.FirstOrDefault(f => f.StartsWith("HEAD ", StringComparison.Ordinal))?[5..];
            var label = branch ?? (head is { Length: >= 8 } ? $"detached HEAD  {head[..8]}" : "detached HEAD");
            // 长路径优先显示末尾的工作树目录，同一提交也能区分不同副本。
            var folder = path;
            if (path.Length > 34)
            {
                int start = path.Length - 33;
                int separator = path.IndexOf(Path.DirectorySeparatorChar, start);
                if (separator >= 0 && separator < path.LastIndexOf(Path.DirectorySeparatorChar)) start = separator;
                folder = "…" + path[start..];
            }
            bool selected = Path.GetRelativePath(path, root) == ".";
            var item = new MenuItem
            {
                Header = new StackPanel { Children = {
                    new TextBlock { Text = label, FontFamily = Location.FontFamily, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = folder, FontSize = 11, Foreground = Theme.Muted,
                        Margin = new(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis }
                } },
                Icon = selected ? null : new Icon { Kind = "branch" },
                ToolTip = label + "\n" + path, IsChecked = selected, IsEnabled = !selected
            };
            ToolTipService.SetShowOnDisabled(item, true);
            System.Windows.Automation.AutomationProperties.SetName(item, $"{label}  {path}");
            item.Click += (_, _) => SwitchRoot?.Invoke(path);
            menu.Items.Add(item);
            if (selected || current == null && root.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                current = branch ?? "detached HEAD";
        }
        if (main == null || current == null) { Branch.Visibility = Visibility.Collapsed; return; }
        BranchCount.Text = menu.Items.Count > 1 ? $"{menu.Items.Count} " : "";
        var create = new MenuItem { Icon = new Icon { Kind = "plus", Width = 13, Height = 13 } };
        create.SetResourceReference(HeaderedItemsControl.HeaderProperty, "新建分支和工作树…");
        create.Click += async (_, _) => await CreateTree(root, main);
        menu.Items.Add(new Separator { Background = Theme.Line });
        menu.Items.Add(create);
        Branch.ContextMenu = menu;
        BranchName.Text = current;
        Branch.Visibility = Visibility.Visible;
    }

    async Task CreateTree(string root, string main)
    {
        var name = Dialog.Ask(UiLanguage.T("新分支名（基于当前提交创建工作树）"))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        try
        {
            if (name.Replace('/', '-').IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                (await Git(root, "check-ref-format", "--branch", name)).Trim() != name)
                throw new InvalidOperationException("分支名无效。");
            var path = Path.Combine(main + "-worktrees", name.Replace('/', '-'));
            if (Path.Exists(path)) throw new InvalidOperationException($"目录已存在。\n{path}");
            await Git(root, "worktree", "add", "-b", name, "--", path, "HEAD");
            if (Location.Text == root) SwitchRoot?.Invoke(path);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or IOException)
        {
            Dialog.Error("创建工作树失败", ex.Message);
        }
    }

    static async Task<string> Git(string root, params string[] args)
    {
        var info = new ProcessStartInfo("git.exe") {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException((await error).Trim());
        return await output;
    }
}
