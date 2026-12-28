#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PiLite;

class AppearanceTest
{
    static IEnumerable<DependencyObject> Children(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    [STAThread]
    static void Main()
    {
        var app = new App();
        app.InitializeComponent();
        var window = new MainWindow();
        var brand = Children(window).OfType<TextBlock>().Single(t => t.Text == "PiLite");
        var logo = Children(window).OfType<Image>().Single(i => i.Width < 20);
        window.Measure(new Size(1100, 720));
        window.Arrange(new Rect(0, 0, 1100, 720));
        if (logo.TranslatePoint(new Point(0, logo.ActualHeight), window).Y > brand.TranslatePoint(new Point(), window).Y)
            throw new Exception("Pi 图标应在名称上方");
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(window).CornerRadius.TopLeft == 0)
            throw new Exception("窗口缺少圆角回退");
        var project = new Border { Style = (Style)window.FindResource("ProjectRow") };
        if (project.CornerRadius.TopLeft != 7) throw new Exception("项目组需要整行圆角");
        var tip = new ToolTip { Content = @"D:\Projects\设置" };
        tip.Measure(new Size(480, 160));
        if (VisualTreeHelper.GetChild(tip, 0) is not Border { Child: TextBlock text } || text.Text != (string)tip.Content)
            throw new Exception("路径提示应保留原文");
        var settings = Children(window).OfType<Button>().Single(b => Equals(b.ToolTip, window.FindResource("设置 (Ctrl+,)")));
        settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var heading = Children(window).OfType<TextBlock>().Single(t => Equals(t.Text, window.FindResource("字体与排版")));
        var themes = Children(window).OfType<RadioButton>().Where(r => r.GroupName == "Appearance").ToList();
        if (themes.Count != 14) throw new Exception("主题数量异常");
        var before = window.Background.ToString();
        foreach (var name in new[] { "深色", "浅色", "雾青" })
        {
            var option = themes.Single(r => Equals(r.Tag, name));
            option.IsChecked = true;
            option.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            if (window.Background.ToString() != option.Background.ToString() || heading.Foreground.ToString() != window.Foreground.ToString())
                throw new Exception(name + "没有同步更新窗口和文字");
        }
        if (heading.Foreground.ToString() != "#FF202E2B" || TextOptions.GetTextRenderingMode(heading) != TextRenderingMode.Grayscale ||
            TextOptions.GetTextHintingMode((Grid)window.Content) != TextHintingMode.Animated ||
            TextOptions.GetTextHintingMode(tip) != TextHintingMode.Animated)
            throw new Exception("雾青标题或字体抗锯齿异常");
        Children(window).OfType<Button>().Single(b => Equals(b.ToolTip, window.FindResource("关闭设置"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (window.Background.ToString() != before) throw new Exception("取消后没有还原主题");
        Console.WriteLine("项目圆角、路径提示、主题切换、文字渲染和取消恢复通过");
    }
}
