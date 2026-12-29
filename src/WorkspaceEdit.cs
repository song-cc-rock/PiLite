using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace PiLite;

internal sealed partial class Workspace
{
    TreeViewItem? editing;
    bool refreshPending;

    void CancelEdit()
    {
        if (editing is not { } node) return;
        editing = null;
        if (node.Tag is ItemsControl parent) parent.Items.Remove(node);
        else node.DataContext = ((Row)node.DataContext) with { Editor = null };
        Problem.Visibility = Visibility.Collapsed;
    }

    void Rename(TreeViewItem node) => BeginEdit(ItemsControl.ItemsControlFromItemContainer(node), node);

    async void BeginEdit(ItemsControl parent, TreeViewItem? rename = null, string? main = null)
    {
        // 菜单打开期间，后台刷新可能已经替换了原节点。
        if (rename is { IsVisible: false } || parent is TreeViewItem { IsVisible: false }) return;
        CancelEdit();
        RecycleBar.Visibility = Problem.Visibility = Visibility.Collapsed;
        SetOpen(true);
        var root = Location.Text;
        if (parent == Files && rename == null && (changes || SearchBar.IsVisible))
        {
            RevealFolder(root);
            await RenderAsync();
            if (Location.Text != root || editing != null || changes || SearchBar.IsVisible) return;
        }

        var file = rename?.Tag as FileSystemInfo;
        var folder = parent as TreeViewItem;
        string directory = (folder?.Tag as DirectoryInfo)?.FullName ?? root;
        var label = UiLanguage.T(file != null ? "重命名" : main == null ? "新建目录名" : "新分支名（基于当前提交创建工作树）");
        var input = new TextBox
        {
            Text = file?.Name ?? "", ToolTip = label, Height = 21,
            Padding = new(6, 0, 6, 0), VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(input, label);
        if (rename == null)
        {
            if (folder != null) folder.IsExpanded = true;
            editing = new TreeViewItem
            {
                Tag = parent, Header = label, Padding = new(folder == null ? 8 : folder.Padding.Left + 14, 0, 6, 0),
                DataContext = new Row(new Icon { Kind = main == null ? "folder" : "branch" }, null, Theme.Muted, Editor: input)
            };
            parent.Items.Insert(0, editing);
        }
        else
        {
            editing = rename;
            rename.DataContext = ((Row)rename.DataContext) with { Editor = input };
        }

        bool Current() => editing?.DataContext is Row row && row.Editor == input && Location.Text == root;

        // 移除输入框也会触发失焦，同一次编辑只提交一次。
        async Task Finish(bool submit, bool blur)
        {
            if (!Current() || input.IsReadOnly) return;
            input.IsReadOnly = true;
            string name = input.Text.Trim();
            if (submit && name.Length != 0 && name != file?.Name)
            {
                try
                {
                    if (main != null)
                    {
                        var path = await CreateTree(root, main, name);
                        if (path == null || !Current()) return;
                        SwitchRoot?.Invoke(path);
                    }
                    else if (file == null)
                    {
                        WorkspaceFiles.CreateFolder(root, directory, name);
                        RevealFolder(directory);
                    }
                    else
                    {
                        string path = WorkspaceFiles.Rename(root, file.FullName, name,
                            path => TryClosePath?.Invoke(path) != false && Location.Text == root);
                        if (path != file.FullName) UpdatePaths(file.FullName, path);
                    }
                    if (!Current()) return;
                    refreshPending = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Win32Exception)
                {
                    if (!Current()) return;
                    if (blur)
                    {
                        CancelEdit();
                        if (refreshPending) await RefreshAsync();
                        if (Location.Text != root || editing != null) return;
                    }
                    else { input.IsReadOnly = false; input.Focus(); }
                    ShowProblem(ErrorText(ex));
                    return;
                }
            }
            CancelEdit();
            if (!blur) (rename ?? folder ?? (Control)Files).Focus();
            if (refreshPending) await RefreshAsync();
        }

        input.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            await Finish(e.Key == Key.Enter, false);
        };
        input.LostKeyboardFocus += async (_, _) => await Finish(main == null, true);
        await Dispatcher.InvokeAsync(() =>
        {
            if (!input.IsVisible) { _ = Finish(false, true); return; }
            input.BringIntoView();
            input.Focus();
            int dot = file is FileInfo ? file.Name.LastIndexOf('.') : -1;
            input.Select(0, dot > 0 ? dot : input.Text.Length);
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void UpdatePaths(string oldPath, string newPath)
    {
        bool Affected(string path) => path.Equals(oldPath, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(oldPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (selected != null && Affected(selected)) selected = newPath + selected[oldPath.Length..];
        foreach (var paths in new[] { expanded, collapsedChanges })
            foreach (var path in paths.Where(Affected).ToArray())
            {
                paths.Remove(path);
                paths.Add(newPath + path[oldPath.Length..]);
            }
    }
}
