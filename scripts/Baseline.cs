// Built only in the disposable v0.2.34 checkout on the Windows acceptance runner.
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PiLite;

public partial class App
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () => {
            try {
                var window = Windows.OfType<PiLite.MainWindow>().Single();
                window.WindowState = WindowState.Normal;
                var folder = Environment.GetEnvironmentVariable("PILITE_REFERENCE_DIR")!;
                var png = new[]{"welcome.png", "installed.png"}.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists);
                if (png != null) {
                    using var file = File.OpenRead(png);
                    var frame = BitmapFrame.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var dpi = VisualTreeHelper.GetDpi(window);
                    window.Width = frame.PixelWidth / dpi.DpiScaleX;
                    window.Height = frame.PixelHeight / dpi.DpiScaleY;
                }
                await Task.Delay(750);
                window.CaptureReference("welcome");
                window.ReferenceSettings();
                await Task.Delay(750);
                window.CaptureReference("settings");
                Shutdown(0);
            } catch (Exception error) {
                File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("PILITE_REFERENCE_DIR")!, "failure.txt"),error.ToString());
                Shutdown(1);
            }
        }));
    }
}

public partial class MainWindow
{
    internal void ReferenceSettings() => ShowSettings(this, new RoutedEventArgs());
    internal void CaptureReference(string page)
    {
        var root = (FrameworkElement)Content;
        root.UpdateLayout();
        var target = new RenderTargetBitmap((int)Math.Round(root.ActualWidth), (int)Math.Round(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        target.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        var dest = Environment.GetEnvironmentVariable("PILITE_REFERENCE_DIR")!;
        using var stream = File.Create(Path.Combine(dest, $"wpf-{page}.png"));
        encoder.Save(stream);
        var dpi = VisualTreeHelper.GetDpi(root);
        File.WriteAllText(Path.Combine(dest, "wpf-layout.json"), System.Text.Json.JsonSerializer.Serialize(new {
            dpi = dpi.PixelsPerInchX, width = root.ActualWidth, height = root.ActualHeight,
            sidebar = SideCol.ActualWidth, sendWidth = Send.ActualWidth, sendHeight = Send.ActualHeight
        }));
    }
}
