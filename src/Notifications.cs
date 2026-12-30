using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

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
    const int TrayCallback = 0x8001, GetIcon = 0x7F, Destroy = 0x02;
    static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");
    TrayIcon tray;
    bool quitting, reminding;

    void InitializeTray()
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)!.AddHook(TrayMessage);
        SetTaskbarIdentity(handle);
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
        if (message == Destroy) SetTaskbarIdentity(hwnd, clear: true);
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
        const int previewCount = 3, historyLimit = 10;
        var menu = new ContextMenu { Name = "TrayMenu", Placement = PlacementMode.MousePoint, Width = 300, MaxHeight = 440 };
        void OpenChat(Action navigate)
        {
            RestoreFromTray();
            if (Overlay.Child != null || !IsWindowEnabled(tray.Window)) return;
            navigate();
            if (expanded) { expanded = false; ArrangePanes(); }
        }
        bool Running(Session session) => IsRunning(session) || (session == active && sending);

        // 首次发送尚未登记到历史时，也能从托盘回到正在运行的对话。
        IEnumerable<Session> sessions = background.Keys;
        if (active is { IsArchive: false } current && (busy || sending)) sessions = sessions.Prepend(current);
        var recent = sessions.Concat(state.Sessions).Distinct().Where(s => s.ArchivedAt == null)
            .OrderByDescending(Running)
            .ThenByDescending(Modified).Take(historyLimit).ToArray();
        menu.Items.Add(new MenuItem { Header = UiLanguage.T(recent.Length == 0 ? "暂无历史对话" : "最近对话"),
            FontSize = 11, Foreground = Theme.Muted, Focusable = false, IsHitTestVisible = false });
        var extra = new List<MenuItem>();
        for (int i = 0; i < recent.Length; i++)
        {
            var session = recent[i];
            var title = session.Title.ReplaceLineEndings(" ");
            var running = Running(session);
            var item = new MenuItem {
                Header = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = title, Tag = session,
                InputGestureText = running ? UiLanguage.T("运行中") : Age(session)
            };
            System.Windows.Automation.AutomationProperties.SetName(item, title);
            item.Click += (_, _) => OpenChat(() =>
            {
                if (session != active && state.Sessions.Contains(session)) Select(session.Root, session);
            });
            if (i >= previewCount)
            {
                item.Visibility = Visibility.Collapsed;
                extra.Add(item);
            }
            menu.Items.Add(item);
        }
        if (extra.Count != 0)
        {
            var more = new MenuItem { Header = UiLanguage.T("查看更多"), Foreground = Theme.Muted, StaysOpenOnClick = true };
            more.Click += (_, _) =>
            {
                bool open = extra[0].Visibility == Visibility.Collapsed;
                foreach (var row in extra) row.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                more.Header = UiLanguage.T(open ? "收起" : "查看更多");
            };
            menu.Items.Add(more);
        }
        menu.Items.Add(new Separator { Background = Theme.Line });
        var create = new MenuItem { Header = UiLanguage.T("新建对话"), InputGestureText = "Ctrl+N" };
        create.Click += (sender, e) => OpenChat(() => NewTask(sender, e));
        menu.Items.Add(create);
        menu.Items.Add(new Separator { Background = Theme.Line });
        var quit = new MenuItem { Header = UiLanguage.T("退出 PiLite") };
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
