using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PiLite;

internal sealed partial class Workspace
{
    public Func<bool>? CanSwitchBranch;
    bool switchingBranch;

    sealed record Checkout(string Path, string? Branch, string Head)
    {
        public string Label => Branch ?? $"detached HEAD · {Head}";
    }
    sealed record BranchList(Checkout Current, List<Checkout> Trees, Dictionary<string, string> Local);

    // 工作树可能嵌套在主仓库中。按最长匹配找当前目录，不把 detached HEAD 算作分支。
    static async Task<BranchList> ReadBranches(string root, bool tracking)
    {
        var trees = new List<Checkout>();
        var output = await Git(root, "worktree", "list", "--porcelain", "-z");
        foreach (var record in output.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\0');
            if (fields.Contains("bare")) continue;
            var path = Path.GetFullPath(fields[0]["worktree ".Length..]);
            if (!Directory.Exists(path)) continue;
            const string prefix = "branch refs/heads/";
            var branch = fields.FirstOrDefault(f => f.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
            var head = fields.FirstOrDefault(f => f.StartsWith("HEAD ", StringComparison.Ordinal))?[5..];
            trees.Add(new(path, branch, head is { Length: >= 8 } ? head[..8] : ""));
        }
        var current = trees.Where(t => Path.GetRelativePath(t.Path, root) == "." ||
            root.StartsWith(t.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .MaxBy(t => t.Path.Length) ?? throw new InvalidOperationException(root);

        // 只在打开菜单时计算与本地上游引用的差距，不执行 fetch。
        var format = "--format=%(refname:strip=2)" + (tracking ? "%09%(upstream:track,nobracket)" : "");
        var refs = await Git(root, "for-each-ref", "--sort=refname", format, "refs/heads/");
        var local = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in refs.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.TrimEnd('\r').Split('\t');
            var track = fields.Length == 2 ? fields[1] : "";
            local[fields[0]] = track == "gone" ? "" : track.Replace("behind ", "↙ ").Replace("ahead ", "↗ ").Replace(", ", "  ");
        }
        if (current.Branch != null) local.TryAdd(current.Branch, ""); // 尚无首次提交
        return new(current, trees, local);
    }

    void ShowBranch(BranchList repo)
    {
        BranchName.Text = repo.Current.Label;
        Branch.ToolTip = repo.Current.Label + "\n" + UiLanguage.T("本地分支") + " · " + repo.Local.Count;
        BranchCount.Text = repo.Local.Count.ToString();
        BranchBadge.Visibility = repo.Local.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Branch.Visibility = Visibility.Visible;
    }

    public async void SelectTree(object sender, RoutedEventArgs e)
    {
        if (switchingBranch) return;
        var root = Location.Text;
        try
        {
            var repo = await ReadBranches(root, tracking: true);
            if (Location.Text != root || sender is not Button { IsVisible: true } button) return;
            ShowBranch(repo);
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom,
                VerticalOffset = 4, MinWidth = 280, MaxWidth = 500, MaxHeight = 460 };
            AddBranches(menu, root, repo);
            AddCreateTree(menu, root, repo.Trees[0].Path);
            menu.IsOpen = true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            if (Location.Text == root) Dialog.Error(UiLanguage.T("无法读取分支"), ex.Message);
        }
    }

    void AddBranches(ContextMenu menu, string root, BranchList repo)
    {
        void Group(string title) => menu.Items.Add(new MenuItem { Header = UiLanguage.T(title),
            Icon = new Icon { Kind = "folderOpen" }, Foreground = Theme.Muted, Focusable = false, IsHitTestVisible = false });
        MenuItem Row(string name, string hint, bool current, string icon = "branch", bool tracking = false)
        {
            var header = new DockPanel();
            var note = new TextBlock { Text = hint, Foreground = tracking ? Theme.Accent : Theme.Muted,
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
            DockPanel.SetDock(note, Dock.Right);
            if (hint.Length > 0) header.Children.Add(note);
            header.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            var item = new MenuItem {
                Header = header,
                Icon = new Icon { Kind = current ? "branchTag" : icon, Stroke = current ? Theme.Warning : Theme.Muted },
                Background = current ? Theme.Selected : System.Windows.Media.Brushes.Transparent,
                ToolTip = name,
                Margin = new Thickness(14, 0, 0, 0)
            };
            System.Windows.Automation.AutomationProperties.SetName(item, name);
            menu.Items.Add(item);
            return item;
        }
        if (repo.Current.Branch == null) Row(repo.Current.Label, "", true);
        Group("本地分支");
        foreach (var (name, track) in repo.Local.OrderByDescending(pair => pair.Key == repo.Current.Branch))
        {
            bool current = name == repo.Current.Branch;
            var tree = repo.Trees.FirstOrDefault(t => t.Branch == name);
            var hint = current ? UiLanguage.T("当前分支") : tree == null ? track : UiLanguage.T("打开工作树");
            var item = Row(name, hint, current, tracking: tree == null);
            if (current) continue;
            if (tree != null)
            {
                item.ToolTip = name + "\n" + tree.Path;
                item.Click += (_, _) => { if (Location.Text == root) SwitchRoot?.Invoke(tree.Path); };
            }
            else item.Click += async (_, _) => await SwitchBranch(root, repo.Current, name);
        }
        var detached = repo.Trees.Where(t => t != repo.Current && t.Branch == null).ToArray();
        if (detached.Length == 0) return;
        menu.Items.Add(new Separator());
        Group("其他工作树（分离 HEAD）");
        foreach (var tree in detached)
        {
            var item = Row(Path.GetFileName(tree.Path), tree.Head, false, "folder");
            item.ToolTip = tree.Label + "\n" + tree.Path;
            item.Click += (_, _) => { if (Location.Text == root) SwitchRoot?.Invoke(tree.Path); };
        }
    }

    async Task SwitchBranch(string root, Checkout current, string name)
    {
        if (switchingBranch || Location.Text != root) return;
        switchingBranch = true;
        try
        {
            if (CanSwitchBranch?.Invoke() == false) throw new InvalidOperationException(UiLanguage.T("请等待当前任务结束，或先停止任务。"));
            async Task EnsureClean()
            {
                var status = await Git(root, "status", "--porcelain=v1", "--untracked-files=normal");
                if (status.Length != 0) throw new InvalidOperationException(UiLanguage.T("工作树有未提交的更改，请先提交或暂存到 stash。"));
            }
            await EnsureClean();
            if (Location.Text != root || !Dialog.Confirm(string.Format(UiLanguage.T("在当前工作树中切换分支？\n{0} → {1}\n{2}"), current.Label, name, current.Path), "切换分支")) return;
            if (Location.Text != root || TryClosePath?.Invoke(current.Path) == false) return;
            await EnsureClean(); // 关闭编辑器时可能保存了新的更改。
            if (Location.Text != root || CanSwitchBranch?.Invoke() == false) return;
            await Git(root, "switch", "--no-guess", "--no-overwrite-ignore", "--", name);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Dialog.Error(UiLanguage.T("切换分支失败"), ex.Message);
        }
        finally
        {
            switchingBranch = false;
            if (Location.Text == root) await RefreshAsync();
        }
    }
}
