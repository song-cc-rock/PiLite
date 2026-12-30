using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace PiLite;

internal partial class About : UserControl
{
    readonly Action<string> notify;
    readonly Action<string> openFolder;

    public About(Action<string> notify, Action<string> openFolder)
    {
        InitializeComponent();
        this.notify = notify;
        this.openFolder = openFolder;
        var assembly = typeof(App).Assembly;
        var revision = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+').ElementAtOrDefault(1);
        Build.Text = assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "PiLite";
        if (revision is { Length: >= 8 } && revision.All(Uri.IsHexDigit))
        {
            Build.Text += $" · #{revision[..8]}";
            Build.ToolTip = revision;
        }
        AppVersion.Text = $"v{AppUpdate.Current.Number}";
        Platform.Text = $"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture}";
        Runtime.Text = RuntimeInformation.FrameworkDescription;
        ConfigPath.Text = Preferences.DirectoryPath;
        Repository.Content = AppUpdate.Repository;
    }

    // 方便粘贴到公开 Issue，避免包含用户名、目录和配置内容。
    public string VersionInfo => $"PiLite {AppVersion.Text} ({Build.Text})\n{Platform.Text}\n{Runtime.Text}";

    void OpenConfig(object sender, RoutedEventArgs e) => openFolder(Preferences.DirectoryPath);

    void OpenProjectLink(object sender, RoutedEventArgs e)
    {
        var url = AppUpdate.Repository + ((Button)sender).Tag;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { notify(UiLanguage.T("无法打开链接")); }
    }
}
