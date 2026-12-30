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

    static Border Field(string value, int height = 34, bool mono = false)
    {
        var label = Text(value);
        if (mono) label.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        return new Border { Height = height, Background = Theme.Paper, BorderBrush = Theme.Line,
            BorderThickness = new(1), Padding = new(9, 0, 9, 0), CornerRadius = new(5), Child = label };
    }

    static StackPanel Group(string title, FrameworkElement content) => new()
    {
        Margin = new(0, 16, 0, 0), Children = { new Border { Child = Text(title, 11, true), Height = 18,
            Margin = new(0, 0, 0, 3) }, content }
    };

    static DockPanel Pair(FrameworkElement left, FrameworkElement right)
    {
        DockPanel.SetDock(right, Dock.Right);
        return new DockPanel { Children = { right, left } };
    }

    public static FrameworkElement Panel(int page)
    {
        var root = new DockPanel();
        var list = new StackPanel { Margin = new(6, 9, 6, 9) };
        var detail = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(20, page == 4 ? 26 : 20, 20, 0) };
        var action = new Button { IsEnabled = false, Height = 30, Padding = new(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = UiLanguage.T(page == 4 ? "＋  添加插件" : "＋  添加 MCP") };
        var bottom = new Border { BorderThickness = new(0, 1, 0, 0), BorderBrush = Theme.Line, Padding = new(6, 8, 6, 8), Child = action };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var left = new DockPanel { Children = { bottom, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };

        Button? selected = null;
        void Row(string name, FrameworkElement content, bool initial = false)
        {
            var label = Text(name, color: Theme.Ink);
            var dot = new Border { Width = 7, Height = 7, Margin = new(0, 0, 8, 0), Background = Theme.Accent, CornerRadius = new(4) };
            var button = new Button { Height = 30, Padding = new(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new DockPanel { Children = { dot, page == 5 ? Pair(label, Text("自动", 10)) : label } } };
            AutomationProperties.SetName(button, label.Text);
            void Select()
            {
                if (selected != null) selected.Background = Brushes.Transparent;
                selected = button;
                button.Background = Theme.Selected;
                detail.Content = content;
                detail.ScrollToTop();
            }
            list.Children.Add(button);
            button.Click += (_, _) => Select();
            if (initial) Select();
        }

        if (page == 4)
        {
            list.Children.Add(new Border { Padding = new(8, 10, 0, 0), Child = Text("未配置插件") });
            action.Background = Theme.Selected;
            action.Foreground = Theme.Accent;
            var examples = new StackPanel();
            foreach (var source in new[] { "npm:@scope/pi-plugin", "git:https://github.com/user/repo", @"D:\Projects\pi-plugin" })
                examples.Children.Add(new Border { Margin = new(0, 0, 0, 6), Child = Field(source, 31, true) });
            detail.Content = new StackPanel { Children = {
                Pair(Text("添加插件", 14, true, Theme.Ink), Text("pi.dev/packages", 12, false, Theme.Accent)),
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 12, 0, 0), Children = {
                    new Border { Padding = new(10, 5, 10, 5), Background = Theme.Selected, CornerRadius = new(5), Child = Text("全局", 12, true, Theme.Ink) },
                    Text("   " + UiLanguage.T("项目") + "      ~/.pi/agent/{npm,git}") } },
                Group("来源", Field("npm:@scope/package", 36, true)),
                new Button { Content = UiLanguage.T("安装"), IsEnabled = false, Background = Theme.Accent, Foreground = Theme.OnAccent, Height = 32,
                    Width = 54, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) },
                Group("示例", examples) } };
        }
        else
        {
            var empty = Text("还没有 MCP 服务器。全局配置 ~/.pi/agent/mcp.json 和项目配置 .pi/mcp.json 中的服务器会显示在这里。");
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            detail.VerticalContentAlignment = VerticalAlignment.Center;
            detail.Content = empty;
            Row("代码模式", Group("代码模式", Field("自动")));
            foreach (var scope in new[] { "项目", "全局" })
                list.Children.Add(new Border { Padding = new(8, 0, 0, 0), Child = Group(scope, Text("没有服务器", 11)) });
        }
        root.Children.Add(new Border { Width = 240, Background = Theme.Paper, BorderBrush = Theme.Line,
            BorderThickness = new(0, 0, 1, 0), Child = left });
        root.Children.Add(detail);
        return root;
    }
}
