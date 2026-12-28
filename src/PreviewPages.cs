using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PiLite;

internal static class PreviewPages
{
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(35, 89, 212));
    static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(94, 104, 121));
    static readonly Brush Selected = new SolidColorBrush(Color.FromRgb(232, 232, 232));

    static TextBlock Text(string value, double size = 12, bool bold = false, Brush? color = null) => new()
    {
        Text = value, FontSize = size, Foreground = color ?? Gray, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
    };

    static Border Field(string value, int height = 34, bool mono = false)
    {
        var label = Text(value);
        if (mono) label.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        return new Border { Height = height, Background = Brushes.WhiteSmoke, BorderBrush = Brushes.Gainsboro,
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

    static Border Switch(bool on) => new()
    {
        Width = 32, Height = 18, Margin = new(9, 0, 0, 0), CornerRadius = new(9), Background = on ? Blue : Selected,
        Child = new Border { Width = 12, Height = 12, CornerRadius = new(6), Margin = new(3), Background = on ? Brushes.White : Gray,
            HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left }
    };

    public static FrameworkElement Panel(int page)
    {
        var root = new DockPanel();
        var list = new StackPanel { Margin = new(6, 9, 6, 9) };
        var detail = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(20, page == 4 ? 26 : 20, 20, 0) };
        var action = new Button { IsEnabled = false, Height = 30, Padding = new(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = page switch { 3 => "＋  新建子代理", 4 => "＋  添加插件", _ => "＋  添加 MCP" } };
        var bottom = new Border { BorderThickness = new(0, 1, 0, 0), BorderBrush = Brushes.Gainsboro, Padding = new(6, 8, 6, 8), Child = action };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var left = new DockPanel { Children = { bottom, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };

        Button? selected = null;
        void Row(string name, FrameworkElement content, bool initial = false)
        {
            var label = Text(name, color: Brushes.Black);
            var dot = new Border { Width = 7, Height = 7, Margin = new(0, 0, 8, 0), Background = Blue, CornerRadius = new(4) };
            var button = new Button { Height = 30, Padding = new(8, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new DockPanel { Children = { dot, page == 5 ? Pair(label, Text("自动", 10)) : label } } };
            AutomationProperties.SetName(button, name);
            void Select()
            {
                if (selected != null) selected.Background = Brushes.Transparent;
                selected = button;
                button.Background = Selected;
                detail.Content = content;
                detail.ScrollToTop();
            }
            list.Children.Add(button);
            button.Click += (_, _) => Select();
            if (initial) Select();
        }

        if (page == 3)
        {
            var count = Field("10", 28);
            count.Width = 52;
            count.Margin = new(7, 0, 0, 0);
            count.Background = Brushes.White;
            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = {
                Text("启用 PiLite 内置子代理", 12, true, Brushes.Black),
                Text("通过 Agent 工具将任务分配给子代理，并停用冲突的 pi-subagents 扩展。") } };
            var header = new Border { Height = 68, Padding = new(18, 0, 18, 0), Background = Brushes.WhiteSmoke,
                BorderBrush = Brushes.Gainsboro, BorderThickness = new(0, 0, 0, 1),
                Child = Pair(title, Pair(Text("并发子代理数", 11), Pair(count, Switch(false)))) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            list.Children.Add(new Border { Padding = new(8, 3, 0, 4), Child = Text("内置", 10, true) });
            Row("代码探索", Agent("explore", "代码探索", "只读检查代码库。", "查找与问题有关的代码，列出文件路径、关键符号和具体发现。不要修改文件。"), true);
            Row("通用任务", Agent("general-purpose", "通用任务", "执行独立的开发任务。", "按任务范围完成修改并运行必要检查，汇报结果与尚未验证的部分。"));
            Row("任务规划", Agent("plan", "任务规划", "分析需求，制定实施计划。", "检查现有实现，梳理依赖、变更步骤和验收条件。不要修改文件。"));
        }
        else if (page == 4)
        {
            list.Children.Add(new Border { Padding = new(8, 10, 0, 0), Child = Text("未配置插件") });
            action.Background = Selected;
            action.Foreground = Blue;
            var examples = new StackPanel();
            foreach (var source in new[] { "npm:@scope/pi-plugin", "git:https://github.com/user/repo", @"D:\Projects\pi-plugin" })
                examples.Children.Add(new Border { Margin = new(0, 0, 0, 6), Child = Field(source, 31, true) });
            detail.Content = new StackPanel { Children = {
                Pair(Text("添加插件", 14, true, Brushes.Black), Text("pi.dev/packages", 12, false, Blue)),
                new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 12, 0, 0), Children = {
                    new Border { Padding = new(10, 5, 10, 5), Background = Selected, CornerRadius = new(5), Child = Text("全局", 12, true, Brushes.Black) },
                    Text("   项目      ~/.pi/agent/{npm,git}") } },
                Group("来源", Field("npm:@scope/package", 36, true)),
                new Button { Content = "安装", IsEnabled = false, Background = Blue, Foreground = Brushes.White, Height = 32,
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
        root.Children.Add(new Border { Width = 240, Background = Brushes.WhiteSmoke, BorderBrush = Brushes.Gainsboro,
            BorderThickness = new(0, 0, 1, 0), Child = left });
        root.Children.Add(detail);
        return root;
    }

    static StackPanel Agent(string id, string name, string description, string prompt)
    {
        var tools = new WrapPanel();
        foreach (var tool in new[] { "read", "bash", "edit", "write", "grep", "find", "ls" })
            tools.Children.Add(new CheckBox { Content = tool, IsEnabled = false, Margin = new(0, 0, 16, 0),
                IsChecked = id == "general-purpose" || tool is "read" or "grep" or "find" or "ls" });
        var instructions = Field(prompt, 190);
        instructions.Child.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
        instructions.Padding = new(9, 10, 9, 0);
        return new StackPanel { Children = {
            Pair(Text("内置    内置配置", 11), Pair(new Button { Content = "创建副本", IsEnabled = false, Height = 28, Width = 65,
                BorderThickness = new(1), BorderBrush = Brushes.Gainsboro }, Switch(true))),
            new UniformGrid { Columns = 2, Children = { Group("子代理 ID", Text(id, color: Brushes.Black)), Group("显示名称", Field(name)) } },
            Group("描述", Field(description)), Group("系统指令", instructions), Group("工具", tools) } };
    }
}
