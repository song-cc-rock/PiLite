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
        Directory.CreateDirectory(folder);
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

    static Image Thumbnail(Stream file, int size)
    {
        var frame = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        CheckPixels(frame);
        file.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = file;
        if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(frame.PixelWidth, size * 2);
        else image.DecodePixelHeight = Math.Min(frame.PixelHeight, size * 2);
        image.EndInit();
        image.Freeze();
        return new Image { Source = image, MaxWidth = size, MaxHeight = size, Stretch = Stretch.Uniform };
    }

    void AddAttachment(Attachment attachment)
    {
        if (Attachments().Any(a => a.Path == attachment.Path)) return;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var preview = new Border { Width = 34, Height = 34, CornerRadius = new(5), Background = Theme.Selected };
        preview.Child = new Icon { Kind = attachment.Quote != null ? "chat" : PiLite.Icon.FileKind(attachment.Path), Width = 18, Height = 18 };
        if (attachment.Image)
        {
            try
            {
                using var stream = File.OpenRead(attachment.Path);
                if (stream.Length <= ImageLimit) preview.Child = Thumbnail(stream, 34);
            }
            catch (Exception ex) when (AttachmentError(ex)) { }
        }
        content.Children.Add(preview);
        var caption = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 10, 0) };
        caption.Children.Add(new TextBlock { Text = attachment.Label, MaxWidth = 150, Foreground = Theme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.Medium });
        caption.Children.Add(new TextBlock { FontSize = 11, Foreground = Theme.Muted, Text = UiLanguage.T(
            attachment.Quote != null ? "引用" : attachment.Image ? "图片" : attachment.FileText == null ? "本地路径引用" : "随消息发送") });
        content.Children.Add(caption);
        content.Children.Add(new Icon { Kind = "close" });
        var tag = new Button { Tag = attachment, ToolTip = UiLanguage.T("移除") + " " + (attachment.Title ?? attachment.Path),
            BorderBrush = Theme.Line, BorderThickness = new(1), Content = content, Padding = new(5, 4, 8, 4), Margin = new(0, 0, 6, 6) };
        AutomationProperties.SetName(tag, UiLanguage.T("移除") + " " + attachment.Label);
        tag.Click += (_, _) => { Pictures.Children.Remove(tag); DeleteScreenshot(attachment); Changed(); Input.Focus(); };
        Pictures.Children.Add(tag);
        Changed();
    }
}
