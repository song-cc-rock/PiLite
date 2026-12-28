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
    public Action<string>? OpenFile;
    public Action<string>? SwitchRoot;
    int generation;

    public Workspace() => InitializeComponent();

    public async Task LoadAsync(string root)
    {
        var version = ++generation;
        Location.Text = root;
        Location.ToolTip = root;
        Files.Items.Clear();
        Branch.Visibility = Visibility.Collapsed;
        if (root.Length == 0) return;
        var listing = LoadFiles(Files, root, version);
        try
        {
            var result = await Git(root, "worktree", "list", "--porcelain", "-z");
            if (version == generation) BindTrees(root, result);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            // 未安装 Git 或普通文件夹仍可正常浏览。
        }
        await listing;
    }

    async Task LoadFiles(ItemsControl parent, string path, int version)
    {
        try
        {
            var children = await Task.Run(() => new DirectoryInfo(path)
                .EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
                .Where(f => !f.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f is FileInfo).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray());
            if (version != generation) return;
            parent.Items.Clear();
            foreach (var child in children)
            {
                var node = new TreeViewItem { Header = child.Name, Tag = child, ToolTip = child.FullName };
                if (child is DirectoryInfo) node.Items.Add(UiLanguage.T("正在读取…"));
                parent.Items.Add(node);
            }
            if (children.Length == 0) parent.Items.Add(new TreeViewItem { Header = UiLanguage.T("空文件夹") });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (version != generation) return;
            parent.Items.Clear();
            parent.Items.Add(new TreeViewItem { Header = UiLanguage.T("无法读取目录"), ToolTip = ex.Message, IsEnabled = false });
        }
    }

    async void ExpandFolder(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem { Tag: DirectoryInfo folder } node && node.Items[0] is string)
            await LoadFiles(node, folder.FullName, generation);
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
        if (e.Key != Key.Enter || Files.SelectedItem is not TreeViewItem node) return;
        e.Handled = true;
        OpenNode(node);
    }

    void OpenNode(TreeViewItem node)
    {
        if (node.Tag is FileInfo file) OpenFile?.Invoke(file.FullName);
        else if (node.Tag is DirectoryInfo) node.IsExpanded = !node.IsExpanded;
    }

    void Toggle(object sender, RoutedEventArgs e)
    {
        Body.Visibility = Body.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Chevron.LayoutTransform = new RotateTransform(Body.Visibility == Visibility.Visible ? 0 : -90);
    }

    async void Refresh(object sender, RoutedEventArgs e) => await LoadAsync(Location.Text);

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
        if (main == null || current == null) return;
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
