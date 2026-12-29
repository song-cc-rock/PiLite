using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EasyWindowsTerminalControl;
using EasyWindowsTerminalControl.Internals;
using Microsoft.Terminal.Wpf;

namespace PiLite;

internal sealed partial class TerminalPane : UserControl, IDisposable
{
    readonly TerminalControl console = new() { AutoResize = true, Focusable = true };
    readonly MainWindow window = (MainWindow)Application.Current.MainWindow;
    readonly string root;
    TermPTY? session;
    int mode;
    public bool Running => session != null;

    public TerminalPane(string root, Action add)
    {
        InitializeComponent();
        this.root = root;
        Folder.Text = root;
        Folder.ToolTip = root;
        New.Click += (_, _) => add();
        KeyboardNavigation.SetTabNavigation(console, KeyboardNavigationMode.Contained);
        KeyboardNavigation.SetDirectionalNavigation(console, KeyboardNavigationMode.Contained);
        Host.Child = console;
        window.Overlay.IsVisibleChanged += OverlayChanged;
        window.Scrim.IsVisibleChanged += OverlayChanged;
        Theme.Paper.Changed += ThemeChanged;
        console.Loaded += BeginSession;
        console.IsVisibleChanged += (_, _) => { if (console.IsVisible && Running) console.Focus(); };
    }

    void FitPath(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var label = new TextBlock { FontFamily = Folder.FontFamily, FontSize = Folder.FontSize, Text = root };
        // 空间不够时从左侧省略，保留当前目录名和完整路径提示。
        for (int i = 0; i < root.Length;)
        {
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (label.DesiredSize.Width <= e.NewSize.Width) break;
            i = root.IndexOf(Path.DirectorySeparatorChar, i + 1);
            if (i < 0) break;
            label.Text = "…" + root[i..];
        }
        Folder.Text = label.Text;
    }

    // 终端使用原生子窗口，打开设置或确认框时避免它盖在 WPF 遮罩上面。
    void OverlayChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        console.Visibility = window.Overlay.IsVisible || window.Scrim.IsVisible ? Visibility.Hidden : Visibility.Visible;

    void BeginSession(object sender, RoutedEventArgs e)
    {
        console.Loaded -= BeginSession;
        ApplyTheme();
        Start();
    }

    void CycleTheme(object sender, RoutedEventArgs e)
    {
        mode = (mode + 1) % 3;
        ApplyTheme();
        console.Focus();
    }

    void ThemeChanged(object? sender, EventArgs e)
    {
        if (mode == 0 && console.IsLoaded) ApplyTheme();
    }

    internal void RefreshFont()
    {
        if (console.IsLoaded) ApplyTheme();
    }

    string TerminalFont()
    {
        // 原生终端只接受一个系统字体名，遇到内置字体包即结束用户指定的列表。
        var source = ((FontFamily)FindResource("MonoFont")).Source;
        foreach (var name in source.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.StartsWith("pack:", StringComparison.OrdinalIgnoreCase)) break;
            var font = Fonts.SystemFontFamilies.FirstOrDefault(f => f.FamilyNames.Values.Contains(name, StringComparer.OrdinalIgnoreCase));
            if (font != null) return font.Source;
        }
        return "Consolas";
    }

    void ApplyTheme()
    {
        ThemeIcon.Kind = mode switch { 1 => "sun", 2 => "moon", _ => "monitor" };
        Cycle.SetResourceReference(ToolTipProperty, mode switch
        {
            1 => "切换到深色终端", 2 => "终端跟随应用主题", _ => "切换到浅色终端"
        });
        bool dark = mode == 2 || mode == 0 && Theme.Surface.Color.G < Theme.Ink.Color.G;
        SolidColorBrush Brush(string light, string night) => new(Theme.Parse(dark ? night : light));
        var bg = Theme.Parse(dark ? "#111318" : "#FBFBFC");
        Background = Host.Background = new SolidColorBrush(bg);
        Header.Background = Brush("#F3F4F6", "#181B21");
        Header.BorderBrush = Brush("#E5E7EB", "#2F3540");
        Resources["Hover"] = Brush("#E5E7EB", "#242932");
        Resources["Muted"] = Foreground = Brush("#6B7280", "#9CA3AF");
        var border = Brush("#D1D5DB", "#343A46");
        foreach (var button in new[] { Cycle, New, Restart })
        {
            button.BorderBrush = border;
            ((Icon)button.Content).Stroke = Foreground;
        }
        // WPF 使用 96 DPI 逻辑像素，终端按整数磅设置字号并自行处理显示缩放。
        var points = Convert.ToInt16((double)FindResource("ChatSize") * 72 / 96);
        console.SetTheme(new TerminalTheme
        {
            DefaultBackground = EasyTerminalControl.ColorToVal(bg),
            DefaultForeground = EasyTerminalControl.ColorToVal(Theme.Parse(dark ? "#D7DCE5" : "#24292F")),
            DefaultSelectionBackground = EasyTerminalControl.ColorToVal(Theme.Parse(dark ? "#365B8A" : "#BFD7FB")),
            CursorStyle = CursorStyle.BlinkingBar,
            ColorTable = dark
                ? [0x2B221D,0x7171F8,0x80DE4A,0x15CCFA,0xFAA560,0xFC84C0,0xEED322,0xEBE7E5,
                   0x80726B,0xA5A5FC,0xACEF86,0x47E0FD,0xFDC593,0xFEB4D8,0xF9E867,0xFFFFFF]
                : [0x2F2924,0x2E22CF,0x296311,0x004E7D,0xDA6909,0xDF5082,0x837C1B,0x81776E,
                   0x6A6057,0x260EA4,0x377F1A,0x013C63,0xFF8B21,0xF975A4,0xAA9231,0x9F958C]
        }, TerminalFont(), points, bg);
    }

    static string PowerShell()
    {
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"PowerShell\7\pwsh.exe");
        var store = Environment.ExpandEnvironmentVariables(@"%LOCALAPPDATA%\Microsoft\WindowsApps\pwsh.exe");
        return File.Exists(program) ? program : File.Exists(store) ? store :
            Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    }

    // 从带重定向的控制台启动 PiLite 时，子进程可能沿用宿主的输入输出。
    // 仅在创建 PowerShell 的瞬间解除继承，避免不同终端互相占用流。
    sealed class ShellProcess : IProcessFactory
    {
        static readonly Lock Gate = new();
        [DllImport("kernel32.dll")] static extern nint GetStdHandle(int kind);
        [DllImport("kernel32.dll")] static extern bool SetStdHandle(int kind, nint handle);

        public IProcess Start(string command, nuint attributes, PseudoConsole console, string workingDirectory)
        {
            lock (Gate)
            {
                nint[] handles = [GetStdHandle(-10), GetStdHandle(-11), GetStdHandle(-12)];
                try
                {
                    for (int i = 0; i < handles.Length; i++) SetStdHandle(-10 - i, 0);
                    return ProcessFactory.Start(command, attributes, console, workingDirectory);
                }
                finally
                {
                    for (int i = 0; i < handles.Length; i++) SetStdHandle(-10 - i, handles[i]);
                }
            }
        }
    }

    async void Start()
    {
        var pty = session = new TermPTY();
        Notice.Visibility = Visibility.Collapsed;
        Restart.IsEnabled = false;
        Status.Fill = new SolidColorBrush(Theme.Parse("#FACC15"));
        Status.SetResourceReference(ToolTipProperty, "终端正在启动");
        // 黄灯与启动并行，只在当前连接就绪后转绿。
        var yellow = Task.Delay(300);
        async Task ShowReady()
        {
            await yellow;
            if (session != pty) return;
            Restart.IsEnabled = true;
            Status.Fill = new SolidColorBrush(Theme.Parse("#4ADE80"));
            Status.SetResourceReference(ToolTipProperty, "终端运行中");
        }
        pty.TermReady += (_, _) => Dispatcher.Invoke(() =>
        {
            if (session != pty) { pty.StopExternalTermOnly(); return; }
            console.Connection = pty;
            pty.Win32DirectInputMode(true);
            pty.Resize(console.Columns, console.Rows);
            pty.ClearUITerminal();
            _ = ShowReady();
            if (console.IsVisible) console.Focus();
        });
        int cols = console.Columns, rows = console.Rows;
        string? failure = null;
        try
        {
            await Task.Run(() => pty.Start($"\"{PowerShell()}\" -NoProfile", cols, rows, factory: new ShellProcess(), workingDirectory: root));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or ArgumentException or DllNotFoundException)
        {
            failure = ex.Message;
        }
        if (session != pty) return;
        session = null;
        console.Connection = null;
        Restart.IsEnabled = true;
        Status.Fill = new SolidColorBrush(Theme.Parse("#F87171"));
        Status.SetResourceReference(ToolTipProperty, failure == null ? "终端已退出" : "无法启动终端");
        Notice.Text = failure == null ? UiLanguage.T("终端已退出") : $"{UiLanguage.T("无法启动终端")} · {failure}";
        Notice.Visibility = Visibility.Visible;
    }

    void RestartSession(object sender, RoutedEventArgs e)
    {
        if (!Restart.IsEnabled) return;
        Stop();
        Start();
    }

    void Stop()
    {
        var previous = session;
        session = null;
        console.Connection = null;
        if (previous?.TermProcIsStarted == true)
        {
            try { previous.StopExternalTermOnly(); }
            catch (InvalidOperationException) { }
        }
    }

    public void Dispose()
    {
        window.Overlay.IsVisibleChanged -= OverlayChanged;
        window.Scrim.IsVisibleChanged -= OverlayChanged;
        Theme.Paper.Changed -= ThemeChanged;
        console.Loaded -= BeginSession;
        Stop();
    }
}
