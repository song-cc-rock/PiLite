using System.Windows;
using System.Windows.Controls;

namespace PiLite;

internal partial class Dialog : Window
{
    MessageBoxResult result = MessageBoxResult.Cancel;

    Dialog(string heading, string message, string action)
    {
        InitializeComponent();
        Owner = Application.Current.MainWindow;
        Language = Owner.Language;
        Heading.Text = UiLanguage.T(heading);
        Title = "PiLite · " + Heading.Text;
        Description.Text = message;
        Accept.Content = UiLanguage.T(action);
        ContentRendered += (_, _) => (Field.Content as Control ?? Cancel).Focus();
    }

    MessageBoxResult Run()
    {
        var scrim = ((MainWindow)Owner).Scrim;
        var previous = scrim.Visibility;
        scrim.Visibility = Visibility.Visible;
        try { ShowDialog(); return result; }
        finally { scrim.Visibility = previous; }
    }

    void Dismiss(object sender, RoutedEventArgs e) => Close();
    void Approve(object sender, RoutedEventArgs e) { result = MessageBoxResult.Yes; Close(); }
    void SkipSave(object sender, RoutedEventArgs e) { result = MessageBoxResult.No; Close(); }

    public static bool Trust(string root)
    {
        var dialog = new Dialog("信任并打开此项目？", UiLanguage.T("Agent 可读取项目文件，并按所选引擎的权限运行工具。"), "信任并打开");
        dialog.Shield.Visibility = dialog.Project.Visibility = Visibility.Visible;
        dialog.ProjectName.Text = new DirectoryInfo(root).Name;
        dialog.Location.Text = root;
        dialog.Description.Foreground = Theme.Muted;
        return dialog.Run() == MessageBoxResult.Yes;
    }

    public static bool Confirm(string message, string action = "允许") =>
        new Dialog("确认操作", message, action).Run() == MessageBoxResult.Yes;

    public static bool InstallUpdate(Version version, string directory)
    {
        var dialog = new Dialog("更新已就绪", UiLanguage.T("安装包已通过 SHA-256 校验。将在原目录升级，保留设置和会话。") +
            "\n" + UiLanguage.T("更新将关闭所有终端并重启 PiLite，请先保存工作。"), "安装并重启");
        dialog.Project.Visibility = Visibility.Visible;
        dialog.ProjectName.Text = $"PiLite v{AppUpdate.Current.Number}  →  v{version}";
        dialog.Location.Text = directory;
        return dialog.Run() == MessageBoxResult.Yes;
    }

    public static MessageBoxResult SaveChanges(string file)
    {
        var dialog = new Dialog("保存文件修改？", file, "保存");
        dialog.Discard.Visibility = Visibility.Visible;
        return dialog.Run();
    }

    public static void Error(string heading, string message)
    {
        var dialog = new Dialog(heading, message, "确定");
        dialog.Accept.Visibility = Visibility.Collapsed;
        dialog.Cancel.Content = UiLanguage.T("关闭");
        dialog.Cancel.Margin = new(0);
        dialog.Run();
    }

    public static string? Ask(string message, string[]? choices = null, string? initial = null, int? selectionLength = null)
    {
        Control input = choices is { Length: > 0 }
            ? new ComboBox { ItemsSource = choices, SelectedIndex = 0 } : new TextBox();
        var dialog = new Dialog(input is ComboBox ? "请选择" : "输入内容", message, "确定");
        input.Padding = new(9, 6, 9, 6);
        System.Windows.Automation.AutomationProperties.SetLabeledBy(input, dialog.Description);
        dialog.Field.Content = input;
        dialog.Field.Visibility = Visibility.Visible;
        dialog.Accept.IsDefault = true;
        if (initial != null && input is TextBox field)
        {
            field.Text = initial;
            field.Select(0, selectionLength ?? initial.Length);
        }
        if (dialog.Run() != MessageBoxResult.Yes) return null;
        return input is TextBox box ? box.Text : ((ComboBox)input).Text;
    }
}
