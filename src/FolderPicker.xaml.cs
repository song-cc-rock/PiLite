using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PiLite;

internal sealed partial class FolderPicker : UserControl
{
    readonly Action<string?> close;
    DirectoryInfo? current;
    int request;

    public FolderPicker(string path, Action<string?> close)
    {
        this.close = close;
        InitializeComponent();
        Loaded += (_, _) => { Address.Focus(); Navigate(path); };
    }

    async void Navigate(string path)
    {
        int id = ++request;
        SetEditing(false);
        Choose.IsEnabled = NewFolder.IsEnabled = ParentButton.IsEnabled = false;
        Notice.Text = UiLanguage.T("正在读取…");
        Folders.ItemsSource = null;
        Address.Text = path;
        try
        {
            var target = path == "" ? null : new DirectoryInfo(Path.GetFullPath(path, current?.FullName ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            var entries = await Task.Run(() => target == null
                ? Directory.GetLogicalDrives().Select(d => new DirectoryInfo(d)).ToArray()
                : target.GetDirectories().OrderBy(d => d.Name.StartsWith('.')).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
            if (request != id) return;
            current = target;
            if (Address.Text == path) Address.Text = current?.FullName ?? UiLanguage.T("此电脑");
            ParentButton.IsEnabled = current != null;
            Folders.ItemsSource = entries;
            if (entries.Length > 0) Folders.ScrollIntoView(entries[0]);
            Notice.Text = entries.Length == 0 ? UiLanguage.T("此目录为空") : "";
            UpdateActions(this, new RoutedEventArgs());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (request != id) return;
            Notice.Text = "";
            ParentButton.IsEnabled = true;
            ShowError(UiLanguage.T("无法打开该目录，请检查路径和访问权限。"));
        }
    }

    void UpdateActions(object sender, RoutedEventArgs e)
    {
        Choose.IsEnabled = NewFolder.IsEnabled = Folders.ItemsSource != null && current != null && Address.Text == current.FullName;
        if (!Choose.IsEnabled && FolderName.IsVisible) SetEditing(false);
    }

    void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
    }

    void SetEditing(bool editing)
    {
        FolderName.Clear();
        FolderName.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        NewFolder.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        Choose.SetResourceReference(ContentControl.ContentProperty, editing ? "新建目录" : "选择此文件夹");
        Error.Visibility = Visibility.Collapsed;
    }

    void BeginCreate(object sender, RoutedEventArgs e)
    {
        SetEditing(true);
        FolderName.Focus();
    }

    void Confirm(object sender, RoutedEventArgs e)
    {
        if (current == null || !Choose.IsEnabled) return;
        if (!FolderName.IsVisible) { close(current.FullName); return; }
        FolderName.Focus();
        string name = FolderName.Text.Trim();
        if (name.Length == 0 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowError(UiLanguage.T("请输入有效的单个目录名。"));
            return;
        }
        try
        {
            string path = Path.Combine(current.FullName, name);
            if (Directory.Exists(path) || File.Exists(path)) { ShowError(UiLanguage.T("该名称已存在。")); return; }
            Navigate(Directory.CreateDirectory(path).FullName);
            Address.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { ShowError(ex.Message); }
    }

    void Cancel(object sender, RoutedEventArgs e) => close(null);
    void Back(object sender, RoutedEventArgs e)
    {
        if (!FolderName.IsVisible) { close(null); return; }
        SetEditing(false);
        NewFolder.Focus();
    }

    void Up(object sender, RoutedEventArgs e) => Navigate(current?.Parent?.FullName ?? "");
    void Go(object sender, RoutedEventArgs e) => Navigate(current == null && Address.Text == UiLanguage.T("此电脑") ? "" : Address.Text.Trim().Trim('"'));

    void PathKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (sender == FolderName) Confirm(sender, e);
        else Go(sender, e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape) { e.Handled = true; Back(this, e); }
        if (e.SystemKey == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt && ParentButton.IsEnabled)
        { e.Handled = true; Up(this, e); }
    }

    void EnterFolder(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Folders, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: DirectoryInfo child })
        {
            e.Handled = true;
            Navigate(child.FullName);
        }
    }

    void FolderKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Folders.SelectedItem is DirectoryInfo child)
        { e.Handled = true; Navigate(child.FullName); }
    }
}
