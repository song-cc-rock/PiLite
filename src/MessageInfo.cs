using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PiLite;

public partial class MainWindow
{
    sealed record MessageCost(double? Total);
    sealed record MessageUsage(long? Input, long? Output, long? CacheRead, long? CacheWrite, MessageCost? Cost);
    sealed record MessageInfo(string Role, long? Timestamp, double? DurationMs, string? Model, string? Provider,
        int ToolCalls, MessageUsage? Usage, string? Command, string? Output, bool IsError, bool History);

    // 同一轮中的多次模型请求分别计费。工具结果归到发起调用的消息下。
    sealed class Turn
    {
        public long? Started;
        public MessageInfo? Assistant, Tool;
        public StackPanel? Steps, Block;
        public TextBlock? Summary, CostLabel;
        public int Calls;
        public double? Cost;

        // 收起时只统计步骤和费用。首次展开后释放待渲染内容，后续消息直接显示。
        List<Action>? pending = [];

        public void RenderWhenExpanded(Action render)
        {
            if (pending == null) render();
            else pending.Add(render);
        }

        public void Expand()
        {
            foreach (var render in pending!) render();
            pending = null;
        }
    }

    Turn turn = new();

    static string TokenCount(long value) => value switch
    {
        >= 1_000_000 => $"{value / 1e6:F1}M",
        >= 10_000 => $"{value / 1e3:F0}k",
        >= 1000 => $"{value / 1e3:F1}k",
        _ => value.ToString()
    };

    static string MessageDuration(double ms) => ms switch
    {
        >= 60_000 => $"{(long)(ms / 60000)}m {(int)(ms / 1000 % 60)}s",
        >= 1000 => $"{ms / 1000:0.#}s",
        _ => $"{ms:0}ms"
    };

    // 托盘中的窗口也可能跨天。所有已加载的时间标签共用一次午夜刷新。
    static TimeSpan UntilMidnight()
    {
        var now = DateTimeOffset.Now;
        return new DateTimeOffset(now.Date.AddDays(1)) - now + TimeSpan.FromSeconds(1);
    }

    static readonly DispatcherTimer Midnight = new(UntilMidnight(), DispatcherPriority.Background,
        (sender, _) => ((DispatcherTimer)sender!).Interval = UntilMidnight(), Dispatcher.CurrentDispatcher);

    static string TimeLabel(DateTimeOffset local)
    {
        var today = DateTime.Today;
        string format = "HH:mm";
        if (local.Date != today)
        {
            bool sameYear = local.Year == today.Year;
            format = UiLanguage.Current == "en" ? (sameYear ? "MMM d HH:mm" : "MMM d, yyyy HH:mm")
                : (sameYear ? "M月d日 HH:mm" : "yyyy年M月d日 HH:mm");
        }
        return local.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
    }

    static TextBlock MessageTime(long timestamp)
    {
        var local = DateTimeOffset.FromUnixTimeMilliseconds(timestamp).ToLocalTime();
        var label = new TextBlock { Text = TimeLabel(local), ToolTip = local.ToString("G"),
            FontSize = 10.5, Foreground = Theme.Muted, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 0, 0) };
        void Refresh(object? sender, EventArgs e) => label.Text = TimeLabel(local);
        label.Loaded += (_, _) => { label.Text = TimeLabel(local); Midnight.Tick += Refresh; };
        label.Unloaded += (_, _) => Midnight.Tick -= Refresh;
        return label;
    }

    void ReadMessageInfo(string json)
    {
        var info = JsonSerializer.Deserialize<MessageInfo>(json, JsonSerializerOptions.Web)!;
        switch (info.Role)
        {
            case "user":
                turn = new() { Started = info.Timestamp };
                break;
            case "assistant":
                turn.Assistant = info;
                turn.Block = null;
                if (info.ToolCalls > 0) Intermediate();
                break;
            case "toolResult":
                turn.Tool = info;
                break;
        }
    }

    Button Disclosure(DockPanel row, FrameworkElement content, bool tool, bool expanded, Action? load)
    {
        var arrow = new Icon { Kind = tool ? "chevDown" : "chevRight", Margin = tool ? new(6, 0, 0, 0) : new(0, 0, 6, 0) };
        DockPanel.SetDock(arrow, tool ? Dock.Right : Dock.Left);
        row.Children.Insert(0, arrow);
        var button = new Button { Content = row, Padding = tool ? new(10, 6, 10, 6) : new(0, 4, 4, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void SetExpanded(bool expand)
        {
            if (expand && load != null)
            {
                load();
                load = null;
            }
            if (tool) arrow.RenderTransform = expand ? new RotateTransform(180, 7, 7) : null;
            else arrow.Kind = expand ? "chevDown" : "chevRight";
            content.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        }
        SetExpanded(expanded);
        button.Click += (_, _) =>
        {
            bool expand = content.Visibility == Visibility.Collapsed;
            if (expand && button.IsVisible) follow = false;
            SetExpanded(expand);
        };
        return button;
    }

    StackPanel Intermediate()
    {
        if (turn.Block != null) return turn.Block;
        if (turn.Steps == null)
        {
            turn.Steps = new StackPanel();
            turn.Summary = new TextBlock { FontSize = 11.5, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap };
            turn.CostLabel = new TextBlock { FontSize = 11.5, Foreground = Theme.Muted };
            turn.CostLabel.SetResourceReference(VisibilityProperty, nameof(state.ShowCost));
            DockPanel.SetDock(turn.CostLabel, Dock.Right);
            var toggle = Disclosure(new DockPanel { Children = { turn.CostLabel, turn.Summary } },
                turn.Steps, false, state.ExpandSteps, turn.Expand);
            AutomationProperties.SetLabeledBy(toggle, turn.Summary);
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Background = Brushes.Transparent;
            Messages.Children.Add(toggle);
            Messages.Children.Add(turn.Steps);
        }
        var step = new StackPanel();
        turn.Steps.Children.Add(step);
        turn.Block = new StackPanel();
        step.Children.Add(turn.Block);
        var info = turn.Assistant;
        turn.Calls += info?.ToolCalls ?? 0;
        if (info?.ToolCalls > 0)
        {
            if (info.Usage?.Cost?.Total is double cost) turn.Cost = (turn.Cost ?? 0) + cost;
            turn.RenderWhenExpanded(() => step.Children.Add(Footer(info, null)));
        }
        UpdateSummary();
        return turn.Block;
    }

    void UpdateSummary()
    {
        if (turn.Summary == null) return;
        var parts = new List<string> { string.Format(UiLanguage.T("{0} 条消息"), turn.Steps!.Children.Count) };
        if (turn.Calls > 0) parts.Add(string.Format(UiLanguage.T("{0} 次工具调用"), turn.Calls));
        if (turn.Started is long start && turn.Assistant is { Timestamp: long at } reply &&
            (reply.DurationMs != null || !reply.History))
        {
            double elapsed = (reply.DurationMs is double ms ? at + ms : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) - start;
            if (elapsed >= 0) parts.Add(string.Format(UiLanguage.T("耗时 {0}"), MessageDuration(elapsed)));
        }
        if (turn.Cost is > 0) turn.CostLabel!.Text = $" · ${turn.Cost:F4}";
        turn.Summary.Text = string.Join(" · ", parts);
    }

    void AddAnswer(string text)
    {
        if (turn.Assistant?.ToolCalls > 0)
        {
            var panel = Intermediate();
            turn.RenderWhenExpanded(() => panel.Children.Add(Markdown.Render(text)));
            return;
        }
        UpdateSummary();
        Messages.Children.Add(Markdown.Render(text));
        Messages.Children.Add(Footer(turn.Assistant, text));
        turn = new();
    }

    void AddDetail(string title, string? detail, bool thinking = false)
    {
        var info = thinking ? turn.Assistant : turn.Tool;
        if (!thinking) turn.Tool = null;
        var panel = Intermediate();
        if (!thinking && turn.Assistant is not { ToolCalls: > 0 }) { turn.Calls++; UpdateSummary(); }
        var expanded = state.ExpandThinking;
        turn.RenderWhenExpanded(() => panel.Children.Add(Detail(title, detail, thinking, info, expanded)));
    }

    Border Detail(string title, string? detail, bool thinking, MessageInfo? info, bool expanded)
    {
        var failed = info?.IsError ?? title.EndsWith("（未完成）");
        if (failed) title = title.Replace("（未完成）", UiLanguage.T("（未完成）"));
        var row = Appearance.Monospace(new DockPanel());
        if (info?.DurationMs is double duration)
        {
            var time = new TextBlock { Text = MessageDuration(duration), FontSize = 11, Foreground = Theme.Muted, Margin = new(8, 0, 0, 0) };
            if (thinking) time.ToolTip = UiLanguage.T("模型响应耗时");
            DockPanel.SetDock(time, Dock.Right);
            row.Children.Add(time);
        }
        if (thinking) row.Children.Add(new Icon { Kind = "lightbulb", Margin = new(0, 0, 6, 0), ToolTip = title });
        else row.Children.Add(new TextBlock { Text = title + "  ", FontSize = 11.5,
            FontWeight = FontWeights.SemiBold, Foreground = failed ? Theme.Danger : Theme.Success });
        row.Children.Add(new TextBlock { Text = detail?.ReplaceLineEndings(" "), Foreground = Theme.Muted,
            FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis });
        var body = Appearance.Monospace(new StackPanel());
        var button = Disclosure(row, body, true, expanded, () =>
        {
            var output = !thinking && info?.Output == "" ? UiLanguage.T("无输出") : info?.Output;
            foreach (var part in new[] { info?.Command ?? detail, output })
                if (!string.IsNullOrEmpty(part)) body.Children.Add(new TextBox { Text = part, IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Padding = new(6, 4, 6, 4), IsUndoEnabled = false,
                    MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(6, 0, 6, 6) });
        });
        AutomationProperties.SetName(button, title + " " + detail);
        return new Border { CornerRadius = (CornerRadius)Application.Current.FindResource("HoverRadius"),
            BorderThickness = new(1), Margin = new(0, 2, 0, 6),
            BorderBrush = failed ? Theme.Danger : Theme.Line, Background = thinking ? Theme.Surface : failed ? Theme.DangerBg : Theme.SuccessBg,
            Child = new StackPanel { Children = { button, body } } };
    }

    static DockPanel Footer(MessageInfo? info, string? text)
    {
        var footer = new DockPanel { Margin = text == null ? new(0) : new(0, 4, 0, 12) };
        if (text != null && info?.Timestamp is long timestamp)
        {
            var time = MessageTime(timestamp);
            DockPanel.SetDock(time, Dock.Right);
            footer.Children.Add(time);
        }
        var row = new WrapPanel();
        footer.Children.Add(row);
        void Add(string label, string tip, string setting, string? icon = null)
        {
            var value = UsageMetric(label, tip, icon, compact: true);
            value.Margin = text == null ? new(0, 7, 7, 15) : new(0, 3, 7, 3);
            value.SetResourceReference(VisibilityProperty, setting);
            row.Children.Add(value);
        }
        void Tokens(string tip, long? count, string setting, string? icon = null, string prefix = "")
        {
            if (count != null) Add(prefix + TokenCount(count.Value), UiLanguage.T(tip) + " " + count, setting, icon);
        }
        if (info?.Usage is { } usage)
        {
            Tokens("输入", usage.Input, nameof(Preferences.ShowInput), "arrowUp");
            Tokens("输出", usage.Output, nameof(Preferences.ShowOutput), "arrowDown");
            if (usage.CacheRead > 0) Tokens("缓存读取", usage.CacheRead, nameof(Preferences.ShowCache), prefix: "R");
            if (usage.CacheWrite > 0) Tokens("缓存写入", usage.CacheWrite, nameof(Preferences.ShowCache), prefix: "W");
            if (usage.Cost?.Total is > 0) Add($"${usage.Cost.Total:F4}", UiLanguage.T("估算费用"), nameof(Preferences.ShowCost));
        }
        if (text != null) row.Children.Add(CopyButton(text));
        return footer;
    }

    static Button CopyButton(string text)
    {
        var label = new TextBlock { Text = UiLanguage.T("复制"), FontSize = 11 };
        var copy = new Button { Background = Brushes.Transparent, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = {
            new Icon { Kind = "copy", Width = 12, Height = 12, Margin = new(0, 0, 4, 0) }, label } } };
        AutomationProperties.SetName(copy, label.Text);
        copy.Click += async (_, _) =>
        {
            try { Clipboard.SetText(text); label.Text = UiLanguage.T("已复制"); }
            catch (System.Runtime.InteropServices.COMException) { label.Text = UiLanguage.T("剪贴板正忙，请重试。"); }
            await Task.Delay(1500);
            label.Text = UiLanguage.T("复制");
        };
        return copy;
    }
}
