using System.Windows;
using System.Windows.Controls;

namespace PiLite;

internal sealed partial class Settings : UserControl
{
    readonly Preferences options;
    readonly string? root;
    public Action<bool>? Close;

    public Settings(Preferences options, string? root, bool models)
    {
        this.options = options;
        this.root = root;
        InitializeComponent();
        Proxy.IsChecked = options.SystemProxy;
        Shortcut.SelectedIndex = options.CtrlEnter ? 1 : 0;
        if (models) Models.IsChecked = true;
        SelectTab(models ? Models : General, new());
    }

    void SelectTab(object sender, RoutedEventArgs e)
    {
        var tab = (RadioButton)sender;
        bool preview = int.TryParse(tab.Tag?.ToString(), out int page);
        Form.Visibility = tab == General ? Visibility.Visible : Visibility.Collapsed;
        ModelPanel.Visibility = tab == Models ? Visibility.Visible : Visibility.Collapsed;
        SkillPanel.Visibility = tab == SkillsTab ? Visibility.Visible : Visibility.Collapsed;
        PreviewPanel.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        Apply.Visibility = tab == SkillsTab || preview ? Visibility.Collapsed : Visibility.Visible;
        if (preview)
        {
            Hint.Text = "界面预览 · 此版本不会执行操作或更改配置。";
            PreviewPanel.Content = PreviewPages.Panel(page);
        }
        else if (tab == Models)
        {
            Hint.Text = "已打开的会话，重选该模型后生效。";
            ModelPanel.Content ??= new ModelPanel(options);
        }
        else if (tab == SkillsTab)
        {
            Hint.Text = "技能开关自动保存，重新打开 Pi 会话后生效。";
            SkillPanel.Content ??= Skills.Panel(root);
        }
        else Hint.Text = "外观与字体仅供预览。发送快捷键和网络设置可保存。";
    }

    void Cancel(object sender, RoutedEventArgs e) => Close?.Invoke(false);

    void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ModelPanel.Content is ModelPanel panel) panel.ApplyTo(options);
            options.CtrlEnter = Shortcut.SelectedIndex == 1;
            options.SystemProxy = Proxy.IsChecked == true;
            options.Save();
            Close?.Invoke(true);
        }
        catch (Exception ex) { Hint.Text = ex.Message; }
    }
}
