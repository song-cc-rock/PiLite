using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PiLite;

public partial class MainWindow
{
    int usageVersion;

    static StackPanel UsageMetric(string label, string tip, string? icon, bool compact, Brush? color = null)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = tip };
        AutomationProperties.SetName(item, tip);
        color ??= Theme.Muted;
        if (icon != null)
        {
            int size = compact ? 9 : 12;
            item.Children.Add(new Icon { Kind = icon, Width = size, Height = size, Stroke = color,
                Margin = new(0, 0, compact ? 1 : 4, 0) });
        }
        item.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = color,
            FontFamily = (FontFamily)Application.Current.FindResource("UIFont"), VerticalAlignment = VerticalAlignment.Center });
        return item;
    }

    void ApplyUsageDisplay()
    {
        // 已展开的步骤和历史回答一起更新，保留滚动位置和当前对话。
        Messages.Resources[nameof(state.ShowInput)] = state.ShowInput ? Visibility.Visible : Visibility.Collapsed;
        Messages.Resources[nameof(state.ShowOutput)] = state.ShowOutput ? Visibility.Visible : Visibility.Collapsed;
        Messages.Resources[nameof(state.ShowCache)] = state.ShowCache ? Visibility.Visible : Visibility.Collapsed;
        Messages.Resources[nameof(state.ShowCost)] = state.ShowCost ? Visibility.Visible : Visibility.Collapsed;
        ClearUsage();
        if (agent != null && !connecting) _ = RefreshUsage();
    }

    void ClearUsage()
    {
        usageVersion++;
        if (Usage.ContextMenu is { } menu) menu.IsOpen = false;
        Usage.ContextMenu = null;
        Usage.ToolTip = null;
        UsageItems.Children.Clear();
        Usage.Visibility = Visibility.Collapsed;
    }

    void ShowUsage(object sender, RoutedEventArgs e)
    {
        if (Usage.ContextMenu is { } menu) menu.IsOpen = true;
    }

    async Task RefreshUsage(bool show = false)
    {
        if (!show && !(state.ShowInput || state.ShowOutput || state.ShowCache || state.ShowCost || state.ShowContext)) return;
        if (agent is not PiAgent client || active is not { IsArchive: false }) { ClearUsage(); return; }
        int version = ++usageVersion;
        try
        {
            var stats = await client.SessionStatsAsync();
            if (version != usageVersion || agent != client) return;
            var tokens = stats.GetProperty("tokens");
            long input = tokens.GetProperty("input").GetInt64(), output = tokens.GetProperty("output").GetInt64();
            long read = tokens.GetProperty("cacheRead").GetInt64(), total = tokens.GetProperty("total").GetInt64();
            long messages = stats.GetProperty("totalMessages").GetInt64();
            if (!show && messages == 0 && total == 0) { ClearUsage(); return; }
            double cost = stats.GetProperty("cost").GetDouble();
            long write = tokens.GetProperty("cacheWrite").GetInt64();
            var summary = new List<string>();
            UsageItems.Children.Clear();
            void Add(string name, string value, string? icon = null, Brush? color = null)
            {
                string tip = UiLanguage.T(name) + " " + value;
                var item = UsageMetric(value, tip, icon, false, color);
                if (summary.Count > 0) item.Margin = new(10, 0, 0, 0);
                UsageItems.Children.Add(item);
                summary.Add(tip);
            }
            if (state.ShowInput) Add("输入", TokenCount(input), "arrowUp");
            if (state.ShowOutput) Add("输出", TokenCount(output), "arrowDown");
            if (state.ShowCache && read > 0) Add("缓存读取", TokenCount(read), "refresh");
            if (state.ShowCache && write > 0) Add("缓存写入", $"W{TokenCount(write)}");
            if (state.ShowCost && cost > 0) Add("估算费用", cost < 0.01 ? "<$0.01" : $"${cost:F2}", color: Theme.Ink);

            var details = new StackPanel { MinWidth = 216 };
            void Row(string name, string value)
            {
                var number = new TextBlock { Text = value, Margin = new(16, 0, 0, 0), Foreground = Theme.Ink };
                DockPanel.SetDock(number, Dock.Right);
                details.Children.Add(new DockPanel { Margin = new(0, 3, 0, 3), Children = {
                    number, new TextBlock { Text = UiLanguage.T(name), Foreground = Theme.Muted }
                } });
            }
            details.Children.Add(new TextBlock { Text = UiLanguage.T("会话统计"), FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 6) });
            Row("输入", $"{input:N0}");
            Row("输出", $"{output:N0}");
            Row("缓存读取", $"{read:N0}");
            Row("缓存写入", $"{write:N0}");
            Row("总词元数", $"{total:N0}");
            Row("估算费用", $"${cost:0.00##}");
            if (stats.TryGetProperty("contextUsage", out var context) && context.ValueKind == JsonValueKind.Object &&
                context.TryGetProperty("tokens", out var used) && used.ValueKind == JsonValueKind.Number)
            {
                long limit = context.GetProperty("contextWindow").GetInt64();
                Row("上下文", $"{used.GetInt64():N0} / {limit:N0}");
                if (state.ShowContext && context.TryGetProperty("percent", out var percent) && percent.ValueKind == JsonValueKind.Number)
                {
                    double ratio = percent.GetDouble();
                    Add("上下文", $"{ratio:0}% / {TokenCount(limit)}", "context",
                        ratio > 90 ? Theme.Danger : ratio > 70 ? Theme.Warning : Theme.Muted);
                }
            }
            details.Children.Add(new Border { Height = 1, Background = Theme.Line, Margin = new(0, 6, 0, 6) });
            Row("用户消息", stats.GetProperty("userMessages").ToString());
            Row("助手消息", stats.GetProperty("assistantMessages").ToString());
            Row("工具结果", stats.GetProperty("toolResults").ToString());
            string counts = string.Format(UiLanguage.T("{0} 条消息"), messages) + " · " +
                string.Format(UiLanguage.T("{0} 次工具调用"), stats.GetProperty("toolCalls").GetInt64());
            details.Children.Add(new TextBlock { Text = counts, Margin = new(0, 6, 0, 0) });
            Usage.ToolTip = UiLanguage.T("会话统计") + "\n" + string.Join("  ", summary) + "\n" + counts;
            Usage.Visibility = summary.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var menu = Usage.ContextMenu ??= new ContextMenu { Placement = PlacementMode.Bottom };
            menu.PlacementTarget = summary.Count > 0 ? Usage : Heading;
            menu.Items.Clear();
            menu.Items.Add(new MenuItem { Header = details, IsEnabled = false });
            if (show) { Usage.UpdateLayout(); menu.IsOpen = true; }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            if (version != usageVersion || agent != client) return;
            ClearUsage();
            if (show) Notify(UiLanguage.T("无法读取会话统计。"), true);
        }
    }
}
