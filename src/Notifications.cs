using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PiLite;

public partial class MainWindow
{
    // 仅在后台提醒时向系统托盘登记图标，不把会话内容发送到通知中心。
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

    TrayIcon tray;

    void Remind(bool needsInput)
    {
        if (!state.Notifications || !(needsInput ? state.NotifyInput : state.NotifyComplete)
            || (IsActive && WindowState != WindowState.Minimized)) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        const uint add = 0, modify = 1, iconAndInfo = 0x12, getIcon = 0x7F, trayUntilForeground = 0xE;
        var flash = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = handle, Flags = trayUntilForeground, Count = uint.MaxValue };
        FlashWindowEx(ref flash);
        tray = new TrayIcon
        {
            Size = Marshal.SizeOf<TrayIcon>(), Window = handle, Flags = iconAndInfo, Icon = SendMessage(handle, getIcon, 0, 0),
            Title = "PiLite", Message = UiLanguage.T(needsInput ? "需要输入" : "任务完成"), InfoFlags = 1
        };
        if (!Shell_NotifyIcon(add, ref tray)) Shell_NotifyIcon(modify, ref tray);
    }

    void ClearReminder()
    {
        if (tray.Window == 0) return;
        var flash = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = tray.Window };
        FlashWindowEx(ref flash);
        const uint remove = 2;
        Shell_NotifyIcon(remove, ref tray);
        tray = default;
    }
}
