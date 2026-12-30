using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PiLite;

public partial class MainWindow
{
    const int ImageLimit = 20 * 1024 * 1024;
    sealed record Attachment(string Path, string? Quote = null, string? Title = null, bool Temporary = false, string? FileText = null)
    {
        public bool Image => Quote == null && PiAgent.ImageMime(Path) != null;
        public string Label => Title ?? System.IO.Path.GetFileName(Path);
        public string Prompt => Quote ?? (FileText == null ? $"本地附件：@\"{Path}\"" :
            $"<file source=\"PiLite\" name=\"{SecurityElement.Escape(Label)}\">\n{SecurityElement.Escape(FileText)}\n</file>");
    }

    void AttachFiles(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Multiselect = true, Title = UiLanguage.T("添加图片或文件") };
        if (picker.ShowDialog(this) == true) AddFiles(picker.FileNames);
        Input.Focus();
    }

    static bool AttachmentError(Exception ex) => ex is IOException or UnauthorizedAccessException or NotSupportedException
        or ArgumentException or FormatException or ExternalException or InvalidOperationException;

    void AddFiles(string[] paths)
    {
        foreach (var path in paths)
        {
            try
            {
                if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.AsSpan(2).Contains(':'))
                    throw new IOException(UiLanguage.T("只支持本地路径"));
                if (Attachments().Any(a => a.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                using var file = File.OpenRead(path);
                string? text = null;
                // Pi 的消息只支持文本和图片。小文本随消息发送，其他文件保留本地路径，由工具按原审批规则读取。
                if (PiAgent.ImageMime(path) == null && file.Length <= 128 * 1024)
                {
                    var bytes = new byte[file.Length];
                    file.ReadExactly(bytes);
                    try
                    {
                        if (!bytes.Contains((byte)0)) text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
                    }
                    catch (DecoderFallbackException) { }
                }
                AddAttachment(new(path, FileText: text));
            }
            catch (Exception ex) when (AttachmentError(ex)) { Notify(UiLanguage.T("无法添加附件") + " · " + ex.Message, true); }
        }
    }

    bool PasteClipboard()
    {
        try { return TryPaste(Clipboard.GetDataObject()); }
        catch (Exception ex) when (AttachmentError(ex))
        {
            Notify(ex is ExternalException ? UiLanguage.T("剪贴板正忙，请重试。") : ex.Message, true);
            return true;
        }
    }

    bool TryPaste(IDataObject? data)
    {
        if (data == null || !Input.IsEnabled || Input.IsReadOnly) return false;
        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            AddFiles(files);
            return true;
        }
        BitmapSource? source = null;
        if ((data.GetData("PNG") ?? data.GetData("image/png")) is Stream png)
        {
            if (png.CanSeek) png.Position = 0;
            source = BitmapFrame.Create(png, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        }
        source ??= data.GetData(DataFormats.Bitmap) as BitmapSource;
        if (source == null) return false;
        CheckPixels(source);
        string folder = Attachments().FirstOrDefault(a => a.Temporary) is { } previous
            ? Path.GetDirectoryName(previous.Path)! : Path.Combine(state.ChatRoot, "temp", Guid.NewGuid().ToString("N"));
        SessionFiles.CreatePrivateDirectory(folder);
        var path = Path.Combine(folder, $"Screenshot-{Guid.NewGuid():N}.png");
        var item = new Attachment(path, Title: UiLanguage.T("截图") + DateTime.Now.ToString(" HH:mm:ss"), Temporary: true);
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (file)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                encoder.Save(file);
            }
            AddAttachment(item);
        }
        catch { DeleteScreenshot(item); throw; }
        return true;
    }

    static void DeleteScreenshot(Attachment item)
    {
        if (!item.Temporary) return;
        try
        {
            File.Delete(item.Path);
            Directory.Delete(Path.GetDirectoryName(item.Path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void CheckPixels(BitmapSource image)
    {
        if ((long)image.PixelWidth * image.PixelHeight > 32_000_000)
            throw new IOException(UiLanguage.T("图片分辨率过高。"));
    }

    static BitmapImage DecodeImage(Stream file, int? size = null)
    {
        var frame = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        CheckPixels(frame);
        file.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = file;
        if (size is int limit)
        {
            if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(frame.PixelWidth, limit * 2);
            else image.DecodePixelHeight = Math.Min(frame.PixelHeight, limit * 2);
        }
        image.EndInit();
        image.Freeze();
        return image;
    }

    static Image Thumbnail(Stream file, int size) => new()
    {
        Source = DecodeImage(file, size), MaxWidth = size, MaxHeight = size, Stretch = Stretch.Uniform
    };

    Button PreviewButton(UIElement content, string label, Func<Stream> open)
    {
        var button = new Button { Content = content, Padding = new(2), ToolTip = UiLanguage.T("预览") + " " + label };
        AutomationProperties.SetName(button, (string)button.ToolTip);
        button.Click += (_, _) =>
        {
            try
            {
                BitmapImage source;
                using (var stream = open())
                {
                    if (stream.Length > ImageLimit) throw new IOException(UiLanguage.T("每次发送的图片合计不能超过 20 MB。"));
                    source = DecodeImage(stream);
                }
                ShowImage(source, label);
            }
            catch (Exception ex) when (AttachmentError(ex)) { Notify(ex.Message, true); }
        };
        return button;
    }

    void ShowImage(BitmapImage source, string label)
    {
        var image = new Image { Source = source, Stretch = Stretch.Uniform, Cursor = System.Windows.Input.Cursors.Hand };
        var viewer = new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var dialog = new Window { Owner = this, Title = label, Content = viewer, Background = Theme.Paper,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Width = ActualWidth * .9, Height = ActualHeight * .9 };
        image.MouseLeftButtonDown += (_, e) =>
        {
            if (!double.IsNaN(image.Width))
            {
                image.Width = image.Height = double.NaN;
                viewer.HorizontalScrollBarVisibility = viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                return;
            }
            var point = e.GetPosition(image);
            double scale = Math.Max(2, source.PixelWidth / image.ActualWidth);
            image.Width = image.ActualWidth * scale;
            image.Height = image.ActualHeight * scale;
            viewer.HorizontalScrollBarVisibility = viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            viewer.UpdateLayout();
            viewer.ScrollToHorizontalOffset(point.X * scale - viewer.ViewportWidth / 2);
            viewer.ScrollToVerticalOffset(point.Y * scale - viewer.ViewportHeight / 2);
        };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) dialog.Close(); };
        dialog.ShowDialog();
    }

    Grid ImageTile(Attachment attachment, Button remove)
    {
        const int size = 80;
        var thumbnail = new Border { Width = size, Height = size, CornerRadius = new(8) };
        try
        {
            using var stream = File.OpenRead(attachment.Path);
            if (stream.Length <= ImageLimit)
                thumbnail.Background = new ImageBrush(DecodeImage(stream, size)) { Stretch = Stretch.UniformToFill };
        }
        catch (Exception ex) when (AttachmentError(ex)) { }
        if (thumbnail.Background == null) thumbnail.Child = new Icon { Kind = "document", Width = 22, Height = 22 };

        var show = PreviewButton(thumbnail, attachment.Label, () => File.OpenRead(attachment.Path));
        show.Template = (ControlTemplate)FindResource("ImagePreviewTemplate");
        show.ToolTip = null;
        show.Margin = new(0, 5, 5, 0);
        remove.Style = (Style)FindResource("RemoveImage");
        return new Grid { Background = Brushes.Transparent, Children = { show, remove } };
    }

    static void FileTile(Attachment attachment, Button remove)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var preview = new Border { Width = 34, Height = 34, CornerRadius = new(5), Background = Theme.Selected };
        preview.Child = new Icon { Kind = attachment.Quote != null ? "chat" : PiLite.Icon.FileKind(attachment.Path), Width = 18, Height = 18 };
        content.Children.Add(preview);
        var caption = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 10, 0) };
        caption.Children.Add(new TextBlock { Text = attachment.Label, MaxWidth = 150, Foreground = Theme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.Medium });
        caption.Children.Add(new TextBlock { FontSize = 11, Foreground = Theme.Muted, Text = UiLanguage.T(
            attachment.Quote != null ? "引用" : attachment.FileText == null ? "本地路径引用" : "随消息发送") });
        content.Children.Add(caption);
        content.Children.Add(new Icon { Kind = "close" });
        remove.Content = content;
        remove.Padding = new(5, 4, 8, 4);
        remove.ToolTip = UiLanguage.T("移除") + " " + (attachment.Title ?? attachment.Path);
    }

    void AddAttachment(Attachment attachment)
    {
        if (Attachments().Any(a => a.Path == attachment.Path)) return;
        var remove = new Button();
        AutomationProperties.SetName(remove, UiLanguage.T("移除") + " " + attachment.Label);
        var tag = new Border { Tag = attachment, Margin = new(0, 0, 6, 6), VerticalAlignment = VerticalAlignment.Center };
        if (attachment.Image) tag.Child = ImageTile(attachment, remove);
        else
        {
            FileTile(attachment, remove);
            tag.CornerRadius = new(7);
            tag.BorderBrush = Theme.Line;
            tag.BorderThickness = new(1);
            tag.Child = remove;
        }
        remove.Click += (_, _) => { Pictures.Children.Remove(tag); DeleteScreenshot(attachment); Changed(); Input.Focus(); };
        Pictures.Children.Add(tag);
        Changed();
    }
}
