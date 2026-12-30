using System.Windows;
using System.Windows.Input;

namespace PiLite;

public partial class App : Application
{
    static App()
    {
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(SuppressAltFocus));
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyUpEvent, new KeyEventHandler(SuppressAltFocus));
    }

    static void SuppressAltFocus(object sender, KeyEventArgs e)
    {
        // 只拦截 Alt 本身触发的 WPF 焦点提示，保留 Alt 组合键和 Tab 导航。
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt) e.Handled = true;
    }
}
