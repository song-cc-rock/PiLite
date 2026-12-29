using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace PiLite;

internal sealed partial class ModelPanel
{
    internal static readonly Dictionary<string, string> Subscriptions = new()
    {
        ["openai"] = "ChatGPT (Codex)", ["anthropic"] = "Claude Pro / Max",
        ["github-copilot"] = "GitHub Copilot", ["kimi-coding"] = "Kimi Code"
    };
    internal static readonly Dictionary<string, string> Keys = new()
    {
        ["deepseek"] = "DeepSeek", ["minimax-cn"] = "MiniMax", ["kimi-coding"] = "Kimi For Coding",
        ["xiaomi-token-plan-cn"] = "Xiaomi Token Plan", ["zai-coding-cn"] = "GLM",
        ["qwen-token-plan-individual-cn"] = "Qwen", ["opencode"] = "OpenCode",
        ["openrouter"] = "OpenRouter", ["openai"] = "OpenAI", ["anthropic"] = "Anthropic"
    };
    internal static string[] PresetIds => [.. Keys.Keys.Union(Subscriptions.Keys)];
}

internal sealed partial class Settings
{
    internal void OpenPicker()
    {
        Pages.IsEnabled = false;
        Picker.Visibility = Visibility.Visible;
        ProviderSearch.Clear();
        FilterProviders();
        ProviderSearch.Focus();
    }

    internal void DismissPicker(object sender, RoutedEventArgs e)
    {
        Picker.Visibility = Visibility.Collapsed;
        Pages.IsEnabled = true;
        ((ModelPanel)ModelPanel.Content).Add.Focus();
    }

    void ProviderKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var first = ProviderGroups.Children.OfType<UniformGrid>().FirstOrDefault();
        if (first?.Children[0] is Button button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        e.Handled = true;
    }

    void FilterProviders(object? sender = null, TextChangedEventArgs? e = null)
    {
        var panel = (ModelPanel)ModelPanel.Content;
        string query = ProviderSearch.Text.Trim();
        ProviderHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProviderGroups.Children.Clear();
        ProviderScroll.ScrollToTop();

        void Group(string heading, string method, Dictionary<string, string> choices)
        {
            var grid = new UniformGrid { Columns = ActualWidth is > 0 and < 755 ? 2 : 3 };
            foreach (var (id, name) in choices)
            {
                string label = UiLanguage.T(name);
                string info = method switch {
                    "oauth" => "OAuth", "api_key" => string.Format(UiLanguage.T("{0} 个模型"), panel.ModelCount(id)),
                    _ => UiLanguage.T("自定义端点格式")
                };
                var alias = name switch { "GLM" => "智谱 智譜 Zhipu", "Qwen" => "千问 千問", _ => "" };
                if (!(id + " " + alias + " " + label + " " + info + " " + UiLanguage.T(heading)).Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                FrameworkElement icon = id == "" ? new Border { CornerRadius = new(5), BorderBrush = Theme.Line, BorderThickness = new(1),
                    Width = 27, Height = 27, Child = new Icon { Kind = "plus" } } : ProviderIcon.Create(id, 26);
                DockPanel.SetDock(icon, Dock.Right);
                var button = new Button { Style = (Style)ProviderGroups.FindResource("ProviderCard"), ToolTip = label,
                    Content = new DockPanel { Children = { icon, new StackPanel { VerticalAlignment = VerticalAlignment.Center,
                        Margin = new(0,0,5,0), Children = {
                            new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Foreground = Theme.Ink, TextTrimming = TextTrimming.CharacterEllipsis },
                            new TextBlock { Text = info, FontSize = 10.5, Foreground = Theme.Muted, Margin = new(0,3,0,0) }
                        } } } } };
                System.Windows.Automation.AutomationProperties.SetName(button, label + " " + info);
                button.Click += (_, args) => { DismissPicker(button, args); panel.Pick(id, method, name); };
                grid.Children.Add(button);
            }
            if (grid.Children.Count == 0) return;
            ProviderGroups.Children.Add(new TextBlock { Text = UiLanguage.T(heading), FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Muted, Margin = new(4,14,4,4) });
            ProviderGroups.Children.Add(grid);
        }

        Group("自定义", "custom", new() { [""] = "OpenAI / Anthropic compatible" });
        Group("订阅服务", "oauth", PiLite.ModelPanel.Subscriptions);
        Group("API KEY", "api_key", PiLite.ModelPanel.Keys);
        if (ProviderGroups.Children.Count == 0)
            ProviderGroups.Children.Add(new TextBlock { Text = UiLanguage.T("未找到匹配的供应商。"), Foreground = Theme.Muted,
                Margin = new(0,45,0,0), HorizontalAlignment = HorizontalAlignment.Center });
    }
}
