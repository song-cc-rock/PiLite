using System.Runtime.InteropServices;

namespace PiLite;

public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey { public Guid Format; public uint Id; }

    // PROPVARIANT 的 VT_LPWSTR 和 VT_EMPTY 两种布局，前 8 字节包含类型和保留位。
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellString { public long Type; public string? Text; public nint Reserved; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(in PropertyKey key, nint value);
        [PreserveSig] int SetValue(in PropertyKey key, in ShellString value);
    }

    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(nint hwnd, in Guid iid, out IPropertyStore store);

    static void SetTaskbarIdentity(nint hwnd, bool clear = false)
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "PiTaskbar.ico");
        var exe = Path.Combine(AppContext.BaseDirectory, "PiLite.exe");
        if (!clear && (!File.Exists(icon) || !File.Exists(exe))) return;
        if (SHGetPropertyStoreForWindow(hwnd, typeof(IPropertyStore).GUID, out var store) < 0) return;
        try
        {
            // 任务栏单独指定图标，避免沿用桌面快捷方式的留白。最后设置应用标识，让 Shell 一次读取整组属性。
            var format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
            bool Set(uint id, string text) => store.SetValue(new PropertyKey { Format = format, Id = id },
                clear ? default : new ShellString { Type = 31, Text = text }) >= 0;
            if (Set(2, $"\"{exe}\"") && Set(3, $"{icon},0") && Set(4, "PiLite")) Set(5, "PiLite.Desktop");
        }
        finally { Marshal.ReleaseComObject(store); }
    }
}
