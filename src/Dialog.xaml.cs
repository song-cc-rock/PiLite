using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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

    public static Dialog CheckUpdate()
    {
        var dialog = new Dialog("正在检查…", "", "重试") { Width = 432 };
        dialog.UpdateIcon.Visibility = dialog.UpdateVersion.Visibility = dialog.Progress.Visibility = Visibility.Visible;
        dialog.Badge.Visibility = dialog.Details.Visibility = dialog.Accept.Visibility = Visibility.Collapsed;
        dialog.UpdateVersion.Text = $"PiLite v{AppUpdate.Current.Number}";
        dialog.Cancel.Content = UiLanguage.T("收起到后台");
        dialog.Cancel.Margin = new(0);
        dialog.Cancel.Click += dialog.Dismiss;
        dialog.Closing += dialog.CollapseUpdate;
        dialog.Show();
        return dialog;
    }

    // 检查和下载期间关闭窗口只收起进度，结束后仍需明确确认安装。
    void CollapseUpdate(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }

    public void UpdateProgress(string text, int? percent = null)
    {
        Heading.Text = text;
        Progress.IsIndeterminate = percent == null;
        Progress.Value = percent ?? 0;
    }

    void FinishUpdate(string heading, string message)
    {
        Closing -= CollapseUpdate;
        Cancel.Click -= Dismiss;
        Hide();
        Heading.Text = UiLanguage.T(heading);
        Title = "PiLite · " + Heading.Text;
        Progress.Visibility = Visibility.Collapsed;
        Badge.Visibility = Visibility.Visible;
        Description.Text = message;
        if (message.Length > 0) Details.Visibility = Visibility.Visible;
        Accept.Visibility = Visibility.Visible;
        Cancel.Margin = new(0, 0, 10, 0);
    }

    public bool UpdateResult(string? error = null, bool retry = false)
    {
        FinishUpdate(error == null ? "已是最新版本" : "更新失败", error ?? "");
        if (error != null)
        {
            Badge.Background = Theme.Danger;
            Mark.Data = Geometry.Parse("M6 2V6.5 M6 9.5V9.6");
        }
        Cancel.Content = UiLanguage.T("关闭");
        if (!retry)
        {
            Accept.Visibility = Visibility.Collapsed;
            Cancel.Style = Accept.Style;
            Cancel.Margin = new(0);
        }
        return Run() == MessageBoxResult.Yes;
    }

    public bool InstallUpdate(string directory)
    {
        FinishUpdate("更新已就绪", UiLanguage.T("将在原目录升级，保留设置和会话。") +
            "\n" + UiLanguage.T("更新将关闭所有终端并重启 PiLite，请先保存工作。"));
        Width = 516;
        Accept.Content = UiLanguage.T("安装并重启");
        Cancel.Content = UiLanguage.T("取消");
        Project.Visibility = Visibility.Visible;
        ProjectName.Visibility = Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetLabeledBy(Location, UpdateVersion);
        Location.Margin = new(-2, 0, 0, 0);
        Location.Text = directory;
        return Run() == MessageBoxResult.Yes;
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
