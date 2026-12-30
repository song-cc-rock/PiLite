using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PiLite;

internal static class PreviewPages
{
    static TextBlock Text(string value, double size = 12, bool bold = false, Brush? color = null) => new()
    {
        Text = UiLanguage.T(value), FontSize = size, Foreground = color ?? Theme.Muted, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
    };

    static StackPanel Group(string title, FrameworkElement content) => new()
    {
        Margin = new(0, 16, 0, 0), Children = { new Border { Child = Text(title, 11, true), Height = 18,
            Margin = new(0, 0, 0, 3) }, content }
    };

    public static FrameworkElement Mcp()
    {
        var root = new DockPanel();
        var list = new StackPanel { Margin = new(6, 9, 6, 9) };
        var detail = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(20, 20, 20, 0) };
        var action = new Button { IsEnabled = false, Height = 30, Padding = new(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = UiLanguage.T("＋  添加 MCP") };
        var bottom = new Border { BorderThickness = new(0, 1, 0, 0), BorderBrush = Theme.Line, Padding = new(6, 8, 6, 8), Child = action };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var left = new DockPanel { Children = { bottom, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
        var empty = Text("还没有 MCP 服务器。全局配置 ~/.pi/agent/mcp.json 和项目配置 .pi/mcp.json 中的服务器会显示在这里。");
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        detail.VerticalContentAlignment = VerticalAlignment.Center;
        detail.Content = empty;
        var label = Text("代码模式", color: Theme.Ink);
        var dot = new Border { Width = 7, Height = 7, Margin = new(0, 0, 8, 0), Background = Theme.Accent, CornerRadius = new(4) };
        var auto = Text("自动", 10);
        DockPanel.SetDock(auto, Dock.Right);
        var button = new Button { Height = 30, Padding = new(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { dot, auto, label } } };
        AutomationProperties.SetName(button, label.Text);
        button.Click += (_, _) => {
            button.Background = Theme.Selected;
            detail.Content = Group("代码模式", new Border { Height = 34, Background = Theme.Paper, BorderBrush = Theme.Line,
                BorderThickness = new(1), Padding = new(9, 0, 9, 0), CornerRadius = new(5), Child = Text("自动") });
            detail.ScrollToTop();
        };
        list.Children.Add(button);
        foreach (var scope in new[] { "项目", "全局" })
            list.Children.Add(new Border { Padding = new(8, 0, 0, 0), Child = Group(scope, Text("没有服务器", 11)) });
        root.Children.Add(new Border { Width = 240, Background = Theme.Paper, BorderBrush = Theme.Line,
            BorderThickness = new(0, 0, 1, 0), Child = left });
        root.Children.Add(detail);
        return root;
    }
}
