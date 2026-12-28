using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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
    public bool CtrlEnter { get; set; }
    public List<Provider> Providers { get; set; } = [];
    public HashSet<string> Disabled { get; set; } = [];
    public Dictionary<string, int> Windows { get; set; } = [];
    public bool ShowCodex { get; set; } = true;
    public List<Session> Sessions { get; set; } = [];
    public List<string> Roots { get; set; } = [];

    public static Preferences Load() => File.Exists(Location)
        ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Location)) ?? throw new InvalidDataException("配置为空。")
        : new();

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = Location + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, Location, true);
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
        var body = new StackPanel { Margin = new(20) };
        var window = new Window
        {
            Title = "PiLite", Owner = Application.Current.MainWindow, Width = 490, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            FontFamily = (FontFamily)Application.Current.FindResource("UIFont"), FontSize = 13, Content = body
        };
        body.Children.Add(new ScrollViewer { MaxHeight = 310, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap } });
        if (field != null)
        {
            field.Padding = new(6);
            field.Margin = new(0, 14, 0, 0);
            body.Children.Add(field);
        }
        var cancel = new Button { Content = "取消", IsCancel = true, Width = 70 };
        var ok = new Button { Content = field == null ? "允许" : "确定", Background = Brushes.WhiteSmoke, Width = 76, IsDefault = field != null };
        ok.Click += (_, _) => window.DialogResult = true;
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Height = 30, Margin = new(0, 18, 0, 0), Children = { cancel, ok } });
        window.Loaded += (_, _) => (field ?? cancel).Focus();
        return window.ShowDialog() == true;
    }
}
