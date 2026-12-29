using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace PiLite;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TrayIcon
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, Mask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Message;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public uint InfoFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FlashInfo
    {
        public int Size;
        public nint Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIcon(uint operation, ref TrayIcon icon);
    [DllImport("user32.dll")]
    static extern bool FlashWindowEx(ref FlashInfo flash);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")]
    static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")]
    static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(nint window, int command);

    const uint AddIcon = 0, ModifyIcon = 1, DeleteIcon = 2, Info = 0x10;
    const int TrayCallback = 0x8001, GetIcon = 0x7F, SetIcon = 0x80;
    static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");
    static readonly int TaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");
    TrayIcon tray;
    bool quitting, reminding;

    void InitializeTray()
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)!.AddHook(TrayMessage);
        RegisterTray(handle);
    }

    void RegisterTray(nint handle)
    {
        const uint messageIconTip = 7;
        tray = new TrayIcon
        {
            Size = Marshal.SizeOf<TrayIcon>(), Window = handle, Flags = messageIconTip, Callback = TrayCallback,
            Icon = SendMessage(handle, GetIcon, 0, 0), Tip = "PiLite"
        };
        // 资源管理器重启时重建图标。注册失败时不能留下无法唤回的隐藏窗口。
        if (!Shell_NotifyIcon(AddIcon, ref tray) && !Shell_NotifyIcon(ModifyIcon, ref tray))
        {
            tray = default;
            if (IsLoaded && !IsVisible) Show();
        }
    }

    nint TrayMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == TaskbarCreated) RegisterTray(hwnd);
        if (message == TaskbarButtonCreated)
        {
            // 按钮就绪后再同步窗口大图标，托盘仍使用小图标。
            const int big = 1;
            var icon = SendMessage(hwnd, GetIcon, big, 0);
            if (icon != 0) SendMessage(hwnd, SetIcon, big, icon);
        }
        if (message != TrayCallback) return 0;
        handled = true;
        const int leftUp = 0x202, rightUp = 0x205, balloonClick = 0x405;
        switch ((int)lParam)
        {
            case leftUp or balloonClick: RestoreFromTray(); break;
            case rightUp:
                var menu = TrayMenu();
                menu.Opened += (_, _) => SetForegroundWindow(((HwndSource)PresentationSource.FromVisual(menu)).Handle);
                menu.IsOpen = true;
                break;
        }
        return 0;
    }

    void RestoreFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) ShowWindow(tray.Window, 9); // SW_RESTORE 保留之前的最大化状态
        if (IsWindowEnabled(tray.Window)) Activate();
        else SetForegroundWindow(GetLastActivePopup(tray.Window));
    }

    ContextMenu TrayMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint, MinWidth = 208, MaxWidth = 320 };
        var open = new MenuItem { Header = UiLanguage.T("打开 PiLite"), Icon = new Icon { Kind = "panel" } };
        open.Click += (_, _) => RestoreFromTray();
        menu.Items.Add(open);
        menu.Items.Add(new Separator { Background = Theme.Line });
        if (active is { IsArchive: false } session && (busy || sending))
        {
            var title = session.Title.ReplaceLineEndings(" ");
            var labels = new StackPanel();
            labels.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
            labels.Children.Add(new TextBlock { Text = UiLanguage.T("进行中的对话") + " · " + new DirectoryInfo(session.Root).Name,
                FontSize = 11, Foreground = Theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis });
            var task = new MenuItem { Header = labels, ToolTip = title, Icon = new Icon { Kind = "bot" } };
            System.Windows.Automation.AutomationProperties.SetName(task, title);
            task.Click += (_, _) =>
            {
                if (expanded) { expanded = false; ArrangePanes(); }
                RestoreFromTray();
            };
            menu.Items.Add(task);
        }
        else menu.Items.Add(new MenuItem { Header = UiLanguage.T("暂无进行中的对话"), IsEnabled = false, Foreground = Theme.Muted });
        menu.Items.Add(new Separator { Background = Theme.Line });
        var quit = new MenuItem { Header = UiLanguage.T("退出 PiLite"),
            Icon = new TextBlock { Text = "\uE7E8", FontFamily = new FontFamily("Segoe MDL2 Assets"), Foreground = Theme.Muted } };
        quit.Click += (_, _) =>
        {
            RestoreFromTray();
            if (!IsWindowEnabled(tray.Window)) return;
            quitting = true;
            try { Close(); }
            finally { quitting = false; }
        };
        menu.Items.Add(quit);
        return menu;
    }

    void Remind(bool needsInput)
    {
        if (!state.Notifications || !(needsInput ? state.NotifyInput : state.NotifyComplete)
            || (IsActive && WindowState != WindowState.Minimized)) return;
        if (tray.Window == 0) return;
        const uint trayUntilForeground = 0xE;
        var flash = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = tray.Window, Flags = trayUntilForeground, Count = uint.MaxValue };
        FlashWindowEx(ref flash);
        reminding = true;
        tray.Flags = Info;
        tray.Title = "PiLite";
        tray.Message = UiLanguage.T(needsInput ? "需要输入" : "任务完成");
        tray.InfoFlags = 1;
        Shell_NotifyIcon(ModifyIcon, ref tray);
    }

    void ClearReminder()
    {
        if (!reminding || tray.Window == 0) return;
        reminding = false;
        var flash = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = tray.Window };
        FlashWindowEx(ref flash);
        tray.Flags = Info;
        tray.Message = "";
        Shell_NotifyIcon(ModifyIcon, ref tray);
    }

    void RemoveTray()
    {
        if (tray.Window != 0) Shell_NotifyIcon(DeleteIcon, ref tray);
        tray = default;
    }
}
