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
    TermPTY? session;
    int mode;
    public bool Running => session != null;

    public TerminalPane(string root, Action add)
    {
        InitializeComponent();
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

    void ApplyTheme()
    {
        ThemeIcon.Kind = mode switch { 1 => "sun", 2 => "moon", _ => "monitor" };
        Cycle.SetResourceReference(ToolTipProperty, mode switch
        {
            1 => "切换到深色终端", 2 => "终端跟随应用主题", _ => "切换到浅色终端"
        });
        bool dark = mode == 2 || mode == 0 && Theme.Surface.Color.G < Theme.Ink.Color.G;
        var bg = Theme.Parse(dark ? "#101419" : "#FAFAFB");
        Host.Background = new SolidColorBrush(bg);
        console.SetTheme(new TerminalTheme
        {
            DefaultBackground = EasyTerminalControl.ColorToVal(bg),
            DefaultForeground = EasyTerminalControl.ColorToVal(Theme.Parse(dark ? "#E1E6ED" : "#1F2937")),
            DefaultSelectionBackground = EasyTerminalControl.ColorToVal(Theme.Parse(dark ? "#385682" : "#BDDBFE")),
            CursorStyle = CursorStyle.BlinkingBar,
            ColorTable = dark
                ? [0x101010,0x6D6BFA,0x79CF78,0x65D2F7,0xFFAD71,0xE68CD8,0xD7D466,0xDADADA,
                   0x989898,0x8D8AFF,0x99E39D,0x87E8FF,0xFAC58F,0xF9ACED,0xEAE88C,0xFFFFFF]
                : [0x161616,0x2525B2,0x28671C,0x08569D,0xB34917,0x943580,0x776600,0x545454,
                   0x747474,0x3838CA,0x35802B,0x136DA9,0xE05F18,0xAD459C,0x957E10,0x676767]
        }, "Consolas", 11, bg);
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
        Status.Fill = Theme.Warning;
        Status.SetResourceReference(ToolTipProperty, "终端正在启动");
        pty.TermReady += (_, _) => Dispatcher.Invoke(() =>
        {
            if (session != pty) { pty.StopExternalTermOnly(); return; }
            console.Connection = pty;
            pty.Win32DirectInputMode(true);
            pty.Resize(console.Columns, console.Rows);
            pty.ClearUITerminal();
            Status.Fill = Theme.Success;
            Status.SetResourceReference(ToolTipProperty, "终端运行中");
            if (console.IsVisible) console.Focus();
        });
        string root = Folder.Text;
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
        Status.Fill = failure == null ? Theme.Muted : Theme.Danger;
        Status.SetResourceReference(ToolTipProperty, failure == null ? "终端已退出" : "无法启动终端");
        Notice.Text = failure == null ? UiLanguage.T("终端已退出") : $"{UiLanguage.T("无法启动终端")} · {failure}";
        Notice.Visibility = Visibility.Visible;
    }

    void RestartSession(object sender, RoutedEventArgs e)
    {
        if (Running && !Dialog.Confirm(UiLanguage.T("重启将结束当前终端中的进程，继续吗？"), "重启终端")) return;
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
