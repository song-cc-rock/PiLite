using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;

namespace PiLite;

internal sealed partial class Workspace
{
    public Action<string>? Mention;
    public Action? Terminal;
    public Func<string, bool>? TryClosePath;

    void OpenTerminal(object sender, RoutedEventArgs e) => Terminal?.Invoke();

    void DismissProblem(object sender, RoutedEventArgs e) => Problem.Visibility = Visibility.Collapsed;

    void ShowProblem(string message)
    {
        SetOpen(true);
        ProblemText.Text = message;
        Problem.Visibility = Visibility.Visible;
    }

    static string ErrorText(Exception ex)
    {
        const string conflict = "已存在同名文件或文件夹";
        return ex.Message.StartsWith(conflict, StringComparison.Ordinal)
            ? UiLanguage.T(conflict) + ex.Message[conflict.Length..] : UiLanguage.T(ex.Message);
    }

    async Task Execute(string root, Func<Task> action)
    {
        if (root.Length == 0 || Location.Text != root) return;
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException)
        {
            if (Location.Text == root) ShowProblem(ErrorText(ex));
        }
    }

    void AddAction(ContextMenu menu, string label, string kind, Func<Task> action, Key key = Key.None, bool danger = false)
    {
        var root = Location.Text;
        var icon = new Icon { Kind = kind };
        var item = new MenuItem { Header = UiLanguage.T(label), Icon = icon };
        if (danger) item.Foreground = icon.Stroke = Theme.Danger;
        item.Click += async (_, _) =>
        {
            menu.IsOpen = false;
            await Execute(root, action);
        };
        if (key != Key.None)
        {
            item.InputGestureText = key.ToString();
            menu.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != key || Keyboard.Modifiers != ModifierKeys.None) return;
                e.Handled = true;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            };
        }
        menu.Items.Add(item);
    }

    void ShowWorkspaceMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = WorkspaceMore, Placement = PlacementMode.Bottom, MinWidth = 208, VerticalOffset = 4 };
        AddAction(menu, "新建文件夹", "folderPlus", () => { BeginEdit(Files); return Task.CompletedTask; });
        AddAction(menu, "上传文件", "document", () => ImportItems(false));
        AddAction(menu, "上传文件夹", "folder", () => ImportItems(true));
        menu.Items.Add(new Separator());
        AddAction(menu, "刷新文件和工作树", "refresh", RefreshAsync);
        AddAction(menu, showHidden ? "隐藏忽略项" : "显示忽略项", "eye", () =>
        {
            showHidden = !showHidden;
            return RenderAsync();
        });
        menu.IsOpen = true;
    }

    async Task ImportItems(bool folder)
    {
        var root = Location.Text;
        string[] paths;
        if (folder)
        {
            var picker = new OpenFolderDialog { Title = UiLanguage.T("上传文件夹") };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            paths = [picker.FolderName];
        }
        else
        {
            var picker = new OpenFileDialog { Title = UiLanguage.T("上传文件"), Multiselect = true };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            paths = picker.FileNames;
        }
        var errors = new List<string>();
        foreach (var path in paths)
        {
            if (Location.Text != root) return;
            try { await WorkspaceFiles.ImportAsync(root, root, path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(path)} · {ErrorText(ex)}");
            }
        }
        if (Location.Text == root) await RefreshAsync();
        if (Location.Text == root && errors.Count > 0) ShowProblem(string.Join("\n", errors));
    }

    void InsertPath(FileSystemInfo file) =>
        Mention?.Invoke(Path.GetRelativePath(Location.Text, file.FullName).Replace('\\', '/') + (file is DirectoryInfo ? "/" : ""));

    void MentionPath(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).TemplatedParent is TreeViewItem { Tag: FileSystemInfo file }) InsertPath(file);
    }

    void More(object sender, RoutedEventArgs e)
    {
        if (sender is Button { TemplatedParent: TreeViewItem node } button) ShowMenu(node, button);
    }

    void RowMenu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { TemplatedParent: TreeViewItem node } row || editing == node) return;
        e.Handled = true;
        ShowMenu(node, row, atCursor: true);
    }

    void ShowMenu(TreeViewItem node, FrameworkElement anchor, bool atCursor = false)
    {
        if (node.Tag is not FileSystemInfo file) return;
        var root = Location.Text;
        var path = file.FullName;
        var menu = new ContextMenu
        {
            PlacementTarget = anchor, MinWidth = 208,
            Placement = atCursor ? PlacementMode.MousePoint : PlacementMode.Custom,
            CustomPopupPlacementCallback = (popup, target, _) =>
            [
                new(new Point(target.Width - popup.Width, target.Height + 4), PopupPrimaryAxis.Horizontal),
                new(new Point(target.Width - popup.Width, -popup.Height - 4), PopupPrimaryAxis.Horizontal)
            ]
        };
        AddAction(menu, "将路径插入聊天", "mention", () => { InsertPath(file); return Task.CompletedTask; });
        AddAction(menu, "复制绝对路径", "copy", () => { Clipboard.SetText(path); return Task.CompletedTask; }, Key.C);
        // Git 变更列表还会展示磁盘上已删除的文件和目录。
        if (!Path.Exists(path))
        {
            menu.IsOpen = true;
            return;
        }
        if (file is FileInfo) AddAction(menu, "另存为副本", "download", async () =>
        {
            var picker = new SaveFileDialog { Title = UiLanguage.T("另存为副本"), OverwritePrompt = false,
                AddExtension = false, FileName = $"{Path.GetFileNameWithoutExtension(path)}-copy{file.Extension}" };
            if (picker.ShowDialog(Window.GetWindow(this)) != true || Location.Text != root) return;
            var target = picker.FileName;
            await Task.Run(() => WorkspaceFiles.SaveCopy(root, path, target));
            if (Location.Text == root) await RefreshAsync();
        });
        AddAction(menu, "在资源管理器中显示", "reveal", () => { WorkspaceFiles.Reveal(path); return Task.CompletedTask; });
        menu.Items.Add(new Separator());
        AddAction(menu, "重命名", "edit", () => { Rename(node); return Task.CompletedTask; }, Key.R);
        if (file is DirectoryInfo)
            AddAction(menu, "新建文件夹", "folderPlus", () => { BeginEdit(node); return Task.CompletedTask; }, Key.N);
        menu.Items.Add(new Separator());
        AddAction(menu, "删除…", "trash", () =>
        {
            ConfirmRecycle(file);
            return Task.CompletedTask;
        }, Key.D, danger: true);
        menu.IsOpen = true;
    }

    void ConfirmRecycle(FileSystemInfo file)
    {
        SetOpen(true);
        RecyclePrompt.Text = string.Format(UiLanguage.T("将“{0}”移入回收站？"), file.Name);
        RecyclePrompt.ToolTip = file.FullName;
        RecycleBar.Visibility = Visibility.Visible;
        RecycleBar.Tag = file;
        CancelRecycle.Focus();
    }

    void RecycleKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        RecycleChoice(CancelRecycle, e);
    }

    async void RecycleChoice(object sender, RoutedEventArgs e)
    {
        var file = RecycleBar.Tag as FileSystemInfo;
        RecycleBar.Visibility = Visibility.Collapsed;
        RecycleBar.Tag = null;
        if (file == null || sender == CancelRecycle) return;
        var root = Location.Text;
        await Execute(root, async () =>
        {
            if (TryClosePath?.Invoke(file.FullName) == false || Location.Text != root) return;
            WorkspaceFiles.Recycle(root, file.FullName);
            await RefreshAsync();
        });
    }
}
