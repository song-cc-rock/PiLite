using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PiLite;

public partial class App : Application
{
    static App()
    {
        // ContextMenu 使用独立的弹出窗口，按键事件不一定经过宿主 Window。
        foreach (var type in new[] { typeof(Window), typeof(ContextMenu) })
        {
            EventManager.RegisterClassHandler(type, Keyboard.PreviewKeyDownEvent, new KeyEventHandler(SuppressAltFocus));
            EventManager.RegisterClassHandler(type, Keyboard.PreviewKeyUpEvent, new KeyEventHandler(SuppressAltFocus));
        }
    }

    static void SuppressAltFocus(object sender, KeyEventArgs e)
    {
        // 只拦截 Alt 本身，避免菜单提前关闭；组合键中的其他按键照常传递。
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftAlt or Key.RightAlt) e.Handled = true;
    }
}
