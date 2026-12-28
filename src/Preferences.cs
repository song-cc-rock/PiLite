using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace PiLite;

internal sealed class Session
{
    public required string Root { get; init; }
    public required string Engine { get; init; }
    public string? Id { get; set; }
    public string? Model { get; set; }
    public string? Effort { get; set; }
    public string Title { get; set; } = "新任务";
}

internal sealed record ModelInfo(string Id, string Name, int? ContextWindow);

internal sealed record Provider(string Id, string Name, string Endpoint, string Api, string[] Models, byte[]? ProtectedKey)
{
    // 密钥与当前 Windows 用户及目标地址绑定，切换地址时不能沿用旧密钥。
    public static byte[] Encrypt(string url, string key) => ProtectedData.Protect(
        Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(url), DataProtectionScope.CurrentUser);
    public string Decrypt() => Encoding.UTF8.GetString(ProtectedData.Unprotect(
        ProtectedKey!, Encoding.UTF8.GetBytes(Endpoint), DataProtectionScope.CurrentUser));
}

internal sealed class Preferences
{
    static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiLite");
    static readonly string Location = Path.Combine(DirectoryPath, "state.json");
    public string DefaultProvider { get; set; } = "codex";
    internal string Engine => DefaultProvider == "codex" ? "Codex" : "Pi";
    public bool SystemProxy { get; set; } = true;
    public string ThemeName { get; set; } = Theme.System;
    public string ProxyUrl { get; set; } = "";
    public bool CtrlEnter { get; set; }
    public bool ExpandThinking { get; set; }
    public bool SelectionMenu { get; set; }
    public bool SteerAll { get; set; }
    public bool FollowAll { get; set; }
    public bool CacheMiss { get; set; }
    public bool CacheWarm { get; set; }
    public bool CompactionCost { get; set; }
    public bool DroppedReasoning { get; set; }
    public bool FilesTab { get; set; }
    public string[] Tools { get; set; } = ["read", "edit", "write", "bash"];
    public bool UsePowerShell { get; set; }
    public bool Notifications { get; set; }
    public bool NotifyComplete { get; set; } = true;
    public bool NotifyInput { get; set; } = true;
    public string Language { get; set; } = "zh-CN";
    public List<Provider> Providers { get; set; } = [];
    public HashSet<string> Disabled { get; set; } = [];
    public Dictionary<string, int> Windows { get; set; } = [];
    public bool ShowCodex { get; set; } = true;
    public List<Session> Sessions { get; set; } = [];
    public List<string> Roots { get; set; } = [];

    public static Preferences Load() => File.Exists(Location)
        ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Location)) ?? throw new InvalidDataException("配置为空。")
        : new();

    public void Save(string? themeName = null)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = Location + ".tmp";
        string previous = ThemeName;
        ThemeName = themeName ?? previous;
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, Location, true);
        }
        catch
        {
            ThemeName = previous;
            throw;
        }
    }

    public int? WindowFor(string? model) => model != null && Windows.TryGetValue("codex/" + model, out int size) ? size : null;
}

internal static class Dialog
{
    public static bool Confirm(string title) => Show(title, null);
    public static string? Ask(string title, string[]? choices = null)
    {
        Control input = choices is { Length: > 0 }
            ? new ComboBox { ItemsSource = choices, SelectedIndex = 0 } : new TextBox();
        if (!Show(title, input)) return null;
        return input is TextBox box ? box.Text : ((ComboBox)input).Text;
    }

    static bool Show(string title, Control? field)
    {
        var body = new StackPanel();
        var heading = UiLanguage.T(field switch { null => "确认操作", ComboBox => "请选择", _ => "输入内容" });
        var window = new Window
        {
            Foreground = Theme.Ink, Background = Theme.Surface, Title = "PiLite · " + heading, Owner = Application.Current.MainWindow,
            Width = 490, SizeToContent = SizeToContent.Height, UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            FontFamily = (FontFamily)Application.Current.FindResource("UIFont"), FontSize = 13,
            Content = new Border { BorderBrush = Theme.Line, BorderThickness = new(1), Child = body }
        };
        WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 48, ResizeBorderThickness = new(0),
            GlassFrameThickness = new(0), UseAeroCaptionButtons = false });
        TextOptions.SetTextRenderingMode(window, TextRenderingMode.Grayscale);
        TextOptions.SetTextHintingMode(window, TextHintingMode.Fixed);
        var close = new Button { Content = new Icon { Kind = "close" }, Width = 32, Height = 32,
            ToolTip = UiLanguage.T("关闭"), HorizontalAlignment = HorizontalAlignment.Right };
        System.Windows.Automation.AutomationProperties.SetName(close, UiLanguage.T("关闭"));
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        close.Click += (_, _) => window.Close();
        body.Children.Add(new Border { BorderBrush = Theme.Line, BorderThickness = new(0, 0, 0, 1), Padding = new(18, 0, 10, 0),
            Child = new Grid { Height = 47, Children = {
                new TextBlock { Text = heading, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }, close } } });
        body.Children.Add(new ScrollViewer { Margin = new(18, 18, 18, 0), MaxHeight = 310, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, LineHeight = 21 } });
        if (field != null)
        {
            field.Padding = new(9, 6, 9, 6);
            field.Margin = new(18, 12, 18, 0);
            body.Children.Add(field);
        }
        var cancel = new Button { Content = UiLanguage.T("取消"), IsCancel = true, MinWidth = 64, Style = (Style)window.FindResource("QuietAction") };
        var ok = new Button { Content = UiLanguage.T(field == null ? "允许" : "确定"), MinWidth = 76, Margin = new(10, 0, 0, 0),
            Style = (Style)window.FindResource("PrimaryAction"), IsDefault = field != null };
        ok.Click += (_, _) => window.DialogResult = true;
        body.Children.Add(new Border { BorderBrush = Theme.Line, BorderThickness = new(0, 1, 0, 0), Margin = new(0, 18, 0, 0),
            Padding = new(18, 11, 18, 11), Child = new StackPanel { Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right, Height = 32, Children = { cancel, ok } } });
        window.Loaded += (_, _) => (field ?? cancel).Focus();
        return window.ShowDialog() == true;
    }
}
