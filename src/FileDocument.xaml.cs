using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PiLite;

internal sealed partial class FileDocument : UserControl, IDisposable
{
    static readonly UTF8Encoding Utf8 = new(false, true);
    readonly FilePane pane;
    readonly string file, relative;
    readonly CancellationTokenSource lifetime = new();
    public string Root { get; }
    public TextBlock Modified { get; } = new() { Text = "*", Margin = new(3,0,0,0), Foreground = Theme.Accent, Visibility = Visibility.Collapsed };
    string original = "";
    byte[] snapshot = [];
    bool editable;
    int revision;
    bool Dirty => !Editor.IsReadOnly && Editor.Text != original;

    internal string Folder => Path.GetDirectoryName(file)!;

    public FileDocument(string root, string path, FilePane pane, bool diff, bool externalPreview = false)
    {
        InitializeComponent();
        this.pane = pane;
        Root = root;
        file = path;
        relative = Path.GetRelativePath(root, file);
        Location.Text = relative.Replace('\\', '/');
        Editor.Resources[SystemColors.ControlBrushKey] = FindResource("Surface");
        // 行号背景跟随栏宽，去掉编辑器默认的虚线分隔。
        ((FrameworkElement)Editor.TextArea.LeftMargins[0]).MinWidth = 24;
        Editor.TextArea.LeftMargins[1] = new Border { Width = 14 };
        Modified.SetResourceReference(ToolTipProperty, "有未保存的修改");
        string ext = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            if (externalPreview) WorkspaceFiles.Local(file);
            else CheckPath();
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
                editable = true;
                CodeHighlighting.Apply(Editor, ext);
                Editor.Text = original;
                Editor.ScrollToHome();
                bool markdown = (ext is ".md" or ".markdown") && snapshot.Length <= 128 * 1024;
                if (markdown) Preview.Visibility = Modes.Visibility = Visibility.Visible;
                if (!diff)
                {
                    Show(markdown ? Markdown.Render(original) : null);
                    if (!externalPreview) CheckDiff();
                }
            }
            if (externalPreview) { ShowMetadata(image); return; } // 项目外文件仅预览，不提供编辑、引用或 Git 操作。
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

    internal void GoTo(int line, int column)
    {
        if (!editable) return;
        Show(null);
        var row = Editor.Document.GetLineByNumber(Math.Clamp(line, 1, Editor.Document.LineCount));
        int offset = Math.Clamp(column, 1, row.Length + 1) - 1;
        Editor.Select(row.Offset + offset, column > 0 ? 0 : row.Length);
        Editor.CaretOffset = row.Offset + offset;
        Dispatcher.InvokeAsync(() => Editor.ScrollTo(row.LineNumber, offset + 1), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void ShowMetadata(bool image = false)
    {
        string type = Path.GetExtension(file).TrimStart('.').ToLowerInvariant() switch
        {
            "md" => "markdown", "cs" => "csharp", "ts" => "typescript", "js" => "javascript", "yml" => "yaml",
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
        Status.Margin = ActualWidth <= 380 ? new(0,0,1,0) : new(8,0,4,0);
        Location.Visibility = e.NewSize.Width < 48 ? Visibility.Collapsed : Visibility.Visible;
        Metadata.Visibility = e.NewSize.Width < 128 ? Visibility.Collapsed : Visibility.Visible;
        Metadata.MaxWidth = Math.Max(0, e.NewSize.Width - 76);
    }

    // 每次读写都检查各级目录，防止经符号链接或目录联接离开项目。
    void CheckPath(bool allowMissing = false)
    {
        if (Root.StartsWith(@"\\") || Path.IsPathRooted(relative) || relative.Contains(':') ||
            File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("只能打开本地项目中的文件。");
        string current = Root;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (part.EndsWith('.') || part.EndsWith(' '))
                throw new IOException("不能访问项目外的文件或链接。");
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("不能访问项目外的文件或链接。");
            }
            catch (IOException ex) when (allowMissing && ex is FileNotFoundException or DirectoryNotFoundException) { return; }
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
            pane.Saved?.Invoke();
            if (Diff.IsChecked == true) OpenDiff();
            else CheckDiff();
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

    public bool ConfirmClose()
    {
        if (Dirty)
        {
            var choice = Dialog.SaveChanges(file);
            if (choice == MessageBoxResult.Cancel || choice == MessageBoxResult.Yes && !Save()) return false;
        }
        return true;
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }

    void Show(FrameworkElement? content)
    {
        Patch.Visibility = Visibility.Collapsed;
        Patch.ItemsSource = null;
        Display.Content = content;
        Display.ScrollToTop();
        Display.Visibility = content == null ? Visibility.Collapsed : Visibility.Visible;
        Code.Visibility = WrapButton.Visibility = content == null ? Visibility.Visible : Visibility.Collapsed;
        Source.IsChecked = content == null;
        Preview.IsChecked = content != null;
        Diff.IsChecked = false;
    }

    async void CheckDiff()
    {
        var version = ++revision;
        var token = lifetime.Token;
        try
        {
            string status = await Task.Run(() => GitPatch.StatusAsync(Root, relative, token), token);
            if (version != revision || token.IsCancellationRequested) return;
            Diff.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Modes.Visibility = Diff.Visibility == Visibility.Visible ? Visibility.Visible : Preview.Visibility;
        }
        catch (OperationCanceledException) { }
        catch (IOException) { } // 未安装 Git 或项目不在仓库中时仍可正常阅读。
    }

    void ShowDiff(object sender, RoutedEventArgs e) => OpenDiff();

    public async void OpenDiff()
    {
        var version = ++revision;
        var token = lifetime.Token;
        void Message(string text)
        {
            Display.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Muted };
            Display.Visibility = Visibility.Visible;
        }
        Code.Visibility = WrapButton.Visibility = Patch.Visibility = Visibility.Collapsed;
        Patch.ItemsSource = null;
        Diff.IsChecked = true;
        if (editable) Modes.Visibility = Diff.Visibility = Visibility.Visible;
        Message(UiLanguage.T("正在读取…"));
        try
        {
            CheckPath(allowMissing: true);
            if (!File.Exists(file)) Metadata.Text = UiLanguage.T("已删除");
            var rows = await Task.Run(() => GitPatch.ReadAsync(Root, relative, token), token);
            if (version != revision || token.IsCancellationRequested || Diff.IsChecked != true) return;
            if (rows.Count == 0) { Message(UiLanguage.T("没有文件变更")); return; }
            Display.Visibility = Visibility.Collapsed;
            Patch.Visibility = Visibility.Visible;
            Patch.ItemsSource = rows;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (version == revision && !token.IsCancellationRequested && Diff.IsChecked == true) Message(ex.Message);
        }
    }

    void ToggleWrap(object sender, RoutedEventArgs e)
    {
        Editor.WordWrap = !Editor.WordWrap;
        WrapButton.Background = Editor.WordWrap ? Theme.Selected : Brushes.Transparent;
    }

    void Edit(object sender, RoutedEventArgs e)
    {
        Show(null);
        EditButton.Visibility = Visibility.Collapsed;
        SaveButton.Visibility = Visibility.Visible;
        Editor.IsReadOnly = false;
        Editor.Focus();
    }

    void Changed(object? sender = null, EventArgs? e = null)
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

    void Reference(object sender, RoutedEventArgs e) => pane.Mention?.Invoke(relative);
    void ShowSource(object sender, RoutedEventArgs e) => Show(null);
    void ShowPreview(object sender, RoutedEventArgs e) => Show(Markdown.Render(Editor.Text));
    void SaveClicked(object sender, RoutedEventArgs e) => Save();
}
