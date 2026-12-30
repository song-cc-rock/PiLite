using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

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

    public enum UpdateChoice { Later, Restart, CloseApp }

    public static UpdateChoice InstallUpdate(Version version, string? workspace, string chatRoot)
    {
        var dialog = new Dialog("更新已就绪", UiLanguage.T("更新会停止正在运行的任务并关闭终端，请先保存工作区。"), "更新并重启");
        dialog.UpdateFolder.Visibility = Visibility.Visible;
        dialog.FolderLabel.Text = UiLanguage.T(workspace == null ? "对话工作目录" : "当前工作目录");
        dialog.FolderPath.Text = workspace ?? chatRoot;
        dialog.Accept.Visibility = Visibility.Collapsed;
        dialog.UpdateIcon.Visibility = dialog.UpdateVersion.Visibility = dialog.UpdateActions.Visibility = Visibility.Visible;
        dialog.UpdateNow.Content = dialog.Accept.Content;
        dialog.UpdateVersion.Text = $"PiLite v{AppUpdate.Current.Number}  →  v{version}";
        dialog.Cancel.Content = UiLanguage.T("稍后更新");
        dialog.Cancel.ToolTip = UiLanguage.T("下次退出 PiLite 时将自动安装，不会重启。");
        var choice = UpdateChoice.Restart;
        var menu = new ContextMenu { PlacementTarget = dialog.UpdateActions, Placement = PlacementMode.Top, VerticalOffset = -5 };
        void AddOption(string label, UpdateChoice value)
        {
            var item = new MenuItem { Header = UiLanguage.T(label), IsChecked = choice == value };
            item.Click += (_, _) =>
            {
                choice = value;
                dialog.UpdateNow.Content = item.Header;
                foreach (MenuItem option in menu.Items) option.IsChecked = option == item;
            };
            menu.Items.Add(item);
        }
        AddOption("更新并重启", UpdateChoice.Restart);
        AddOption("更新并关闭", UpdateChoice.CloseApp);
        dialog.UpdateOptions.Click += (_, _) =>
        {
            menu.MinWidth = dialog.UpdateActions.ActualWidth;
            menu.IsOpen = true;
        };
        return dialog.Run() == MessageBoxResult.Yes ? choice : UpdateChoice.Later;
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
