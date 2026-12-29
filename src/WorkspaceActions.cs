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
            if (Location.Text == root) Dialog.Error("文件操作失败", ErrorText(ex));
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

    void Import(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = PlacementMode.Bottom, MinWidth = 208, VerticalOffset = 4 };
        AddAction(menu, "上传文件", "document", () => ImportItems(false));
        AddAction(menu, "上传文件夹", "folder", () => ImportItems(true));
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
        if (Location.Text == root && errors.Count > 0) Dialog.Error("文件操作失败", string.Join("\n", errors));
    }

    async void NewFolder(object sender, RoutedEventArgs e) =>
        await Execute(Location.Text, () => CreateFolder(Location.Text));

    Task CreateFolder(string directory)
    {
        var root = Location.Text;
        var name = Dialog.Ask(UiLanguage.T("新建目录名"))?.Trim();
        if (string.IsNullOrEmpty(name) || Location.Text != root) return Task.CompletedTask;
        WorkspaceFiles.CreateFolder(root, directory, name);
        RevealFolder(directory);
        return RefreshAsync();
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
        if (sender is not Border { TemplatedParent: TreeViewItem node } row) return;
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
        AddAction(menu, "重命名", "edit", async () =>
        {
            var dot = file is FileInfo ? file.Name.LastIndexOf('.') : -1;
            var name = Dialog.Ask(UiLanguage.T("重命名"), initial: file.Name, selectionLength: dot > 0 ? dot : null)?.Trim();
            if (string.IsNullOrEmpty(name) || name == file.Name || Location.Text != root) return;
            if (TryClosePath?.Invoke(path) == false || Location.Text != root) return;
            WorkspaceFiles.Rename(root, path, name);
            await RefreshAsync();
        }, Key.R);
        if (file is DirectoryInfo) AddAction(menu, "新建文件夹", "folderPlus", () => CreateFolder(path), Key.N);
        menu.Items.Add(new Separator());
        AddAction(menu, "删除…", "trash", async () =>
        {
            if (!Dialog.Confirm(UiLanguage.T("将以下项目移入回收站？") + "\n" + path, "移入回收站") || Location.Text != root) return;
            if (TryClosePath?.Invoke(path) == false || Location.Text != root) return;
            WorkspaceFiles.Recycle(root, path);
            await RefreshAsync();
        }, Key.D, danger: true);
        menu.IsOpen = true;
    }
}
