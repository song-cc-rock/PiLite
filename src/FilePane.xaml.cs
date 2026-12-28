using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PiLite;

internal sealed partial class FilePane : UserControl
{
    public Action? CloseRequested, ExpandRequested, HideRequested;
    public Action<string>? Mention;
    public bool IsExpanded { set => ExpandIcon.Kind = value ? "compress" : "expand"; }

    static readonly UTF8Encoding Utf8 = new(false, true);
    string root = "", file = "", relative = "", original = "";
    byte[] snapshot = [];
    bool Dirty => !Editor.IsReadOnly && Editor.Text != original;

    public FilePane() => InitializeComponent();

    public void Open(string root, string path)
    {
        if (!TryClose()) return;
        Title.Text = Path.GetFileName(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        FileIcon.Kind = ext switch { ".md" or ".markdown" => "markdown", ".toml" => "toml", _ => "document" };
        Modes.Visibility = Visibility.Collapsed;
        try
        {
            this.root = Path.GetFullPath(root);
            file = Path.GetFullPath(path, this.root);
            relative = Path.GetRelativePath(this.root, file);
            CheckPath();
            Location.Text = relative.Replace('\\', '/');
            Title.ToolTip = file;
            bool image = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".ico" or ".webp" or ".tiff";
            using var stream = File.OpenRead(file);
            int limit = image ? 20 : 2;
            if (stream.Length > limit * 1024 * 1024) throw new IOException($"文件超过 {limit} MB，无法在此打开。");
            snapshot = new byte[stream.Length];
            stream.ReadExactly(snapshot);
            if (image)
            {
                var frame = BitmapFrame.Create(new MemoryStream(snapshot), BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                if ((long)frame.PixelWidth * frame.PixelHeight > 32_000_000) throw new IOException("图片分辨率过高。");
                Show(new Image { Source = frame, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
            }
            else
            {
                int start = snapshot.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
                original = Utf8.GetString(snapshot, start, snapshot.Length - start);
                if (original.Contains('\0')) throw new IOException("此文件不是可编辑的 UTF-8 文本。");
                Editor.Text = original;
                Editor.ScrollToHome();
                bool markdown = (ext is ".md" or ".markdown") && snapshot.Length <= 128 * 1024;
                if (markdown) Modes.Visibility = Visibility.Visible;
                Show(markdown ? Markdown.Render(original) : null);
            }
            EditButton.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
            SaveButton.Visibility = Visibility.Collapsed;
            ShowMetadata(image);
            Actions.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException)
        {
            Show(new TextBlock { Text = ex is DecoderFallbackException ? "仅支持 UTF-8 文本。" : ex.Message,
                TextWrapping = TextWrapping.Wrap, Foreground = Theme.Muted });
        }
    }

    void ShowMetadata(bool image = false)
    {
        string type = Path.GetExtension(file).TrimStart('.').ToLowerInvariant() switch
        {
            "md" => "markdown", "cs" => "csharp", "ts" => "typescript", "js" => "javascript",
            "" => "text", var extension => extension
        };
        int bytes = snapshot.Length;
        string size = bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024d:F1} KB" : $"{bytes / 1048576d:F1} MB";
        Metadata.Text = image ? $"{type} · {size}" : $"{type} · {original.AsSpan().Count('\n') + 1} lines · {size}";
        Location.ToolTip = $"{file}\n{Metadata.Text}";
    }

    void FitDetails(object sender, SizeChangedEventArgs e)
    {
        int inset = ActualWidth <= 380 ? 8 : 12;
        Toolbar.Padding = new(inset, 5, inset, 5);
        Metadata.Visibility = e.NewSize.Width < 128 ? Visibility.Collapsed : Visibility.Visible;
        Metadata.MaxWidth = Math.Max(0, e.NewSize.Width - 76);
    }

    // 每次读写都检查各级目录，防止经符号链接或目录联接离开项目。
    void CheckPath()
    {
        if (root.StartsWith(@"\\") || Path.IsPathRooted(relative) || relative.Contains(':') ||
            File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("只能打开本地项目中的文件。");
        string current = root;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (part.EndsWith('.') || part.EndsWith(' ') || File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("不能访问项目外的文件或链接。");
        }
    }

    bool Save()
    {
        if (!Dirty) return true;
        try
        {
            string text = Editor.Text;
            if (!snapshot.AsSpan().Contains((byte)'\r')) text = text.Replace("\r\n", "\n");
            byte[] bytes = Utf8.GetBytes(text);
            if (snapshot.AsSpan().StartsWith(Encoding.UTF8.Preamble)) bytes = [.. Encoding.UTF8.Preamble, .. bytes];
            ReplaceUnchanged(bytes);
            snapshot = bytes;
            original = Editor.Text;
            ShowMetadata();
            Changed();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Dialog.Error("未能保存文件", ex.Message);
            return false;
        }
    }

    void SaveCopy(object sender, RoutedEventArgs e)
    {
        if (Dirty) return;
        var dialog = new SaveFileDialog
        {
            Title = UiLanguage.T("另存为副本"),
            FileName = $"{Path.GetFileNameWithoutExtension(file)}-copy{Path.GetExtension(file)}",
            OverwritePrompt = false, AddExtension = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            CheckPath();
            if (File.Exists(dialog.FileName))
                throw new IOException(UiLanguage.T("请选择新的文件名，不能覆盖已有文件。"));
            // 只导出当前已加载的字节。即使用户选择了原件的别名，也不覆盖现有文件。
            using var output = new FileStream(dialog.FileName, FileMode.CreateNew, FileAccess.Write);
            output.Write(snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Dialog.Error("未能保存文件", ex.Message);
        }
    }

    void ReplaceUnchanged(byte[] bytes)
    {
        CheckPath();
        string temp = Path.Combine(Path.GetDirectoryName(file)!, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temp, bytes);
            // 先写同目录临时文件，再逐字节核对磁盘版本，最后原子替换。
            using var disk = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var current = new byte[snapshot.Length];
            if (disk.Length == current.Length) disk.ReadExactly(current);
            if (disk.Length != current.Length || !current.AsSpan().SequenceEqual(snapshot))
                throw new IOException("文件已被其他程序修改。请先复制当前内容，再重新打开文件。");
            File.Replace(temp, file, null);
        }
        finally { File.Delete(temp); }
    }

    public bool TryClose()
    {
        if (Dirty)
        {
            var choice = Dialog.SaveChanges(file);
            if (choice == MessageBoxResult.Cancel || choice == MessageBoxResult.Yes && !Save()) return false;
        }
        Editor.IsReadOnly = true;
        Editor.IsUndoEnabled = false;
        Editor.Clear();
        Editor.IsUndoEnabled = true;
        Display.Content = null;
        Actions.Visibility = Visibility.Collapsed;
        snapshot = [];
        Title.ToolTip = Location.ToolTip = null;
        file = relative = original = Title.Text = Location.Text = Metadata.Text = "";
        Changed();
        return true;
    }

    void Show(FrameworkElement? content)
    {
        Display.Content = content;
        Display.ScrollToTop();
        Display.Visibility = content == null ? Visibility.Collapsed : Visibility.Visible;
        Editor.Visibility = content == null ? Visibility.Visible : Visibility.Collapsed;
        WrapButton.Visibility = Editor.Visibility;
        SourceFrame.Background = content == null ? Theme.Selected : Brushes.Transparent;
        PreviewFrame.Background = content != null ? Theme.Selected : Brushes.Transparent;
        Source.Foreground = content == null ? Theme.Ink : Theme.Muted;
        Preview.Foreground = content != null ? Theme.Ink : Theme.Muted;
    }

    void ToggleWrap(object sender, RoutedEventArgs e)
    {
        bool wrap = Editor.TextWrapping == TextWrapping.NoWrap;
        Editor.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        Editor.HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        WrapButton.Background = wrap ? Theme.Selected : Brushes.Transparent;
        WrapButton.BorderBrush = wrap ? Theme.Accent : Theme.Line;
    }

    void Edit(object sender, RoutedEventArgs e)
    {
        Show(null);
        EditButton.Visibility = Visibility.Collapsed;
        SaveButton.Visibility = Visibility.Visible;
        Editor.IsReadOnly = false;
        Editor.Focus();
    }

    void Changed(object? sender = null, TextChangedEventArgs? e = null)
    {
        bool dirty = Dirty;
        var mark = dirty ? Visibility.Visible : Visibility.Collapsed;
        if (Modified.Visibility == mark) return;
        Modified.Visibility = mark;
        Status.Fill = dirty ? Theme.Accent : Theme.Success;
        Status.SetResourceReference(ToolTipProperty, dirty ? "有未保存的修改" : "已载入文件");
        CopyButton.IsEnabled = !dirty;
        CopyButton.SetResourceReference(ToolTipProperty, dirty ? "请先保存修改，再另存为副本。" : "另存为副本");
    }

    void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.S || Keyboard.Modifiers != ModifierKeys.Control || Editor.IsReadOnly) return;
        e.Handled = true;
        Save();
    }

    void Close(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    void HidePanel(object sender, RoutedEventArgs e) => HideRequested?.Invoke();
    void Expand(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke();
    void Reference(object sender, RoutedEventArgs e) => Mention?.Invoke(relative);
    void ShowSource(object sender, RoutedEventArgs e) => Show(null);
    void ShowPreview(object sender, RoutedEventArgs e) => Show(Markdown.Render(Editor.Text));
    void SaveClicked(object sender, RoutedEventArgs e) => Save();
}
