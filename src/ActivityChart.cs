using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PiLite;

internal sealed partial class Settings
{
    Dictionary<DateOnly, long> activity = [];
    bool loadingActivity;

    async void LoadActivity()
    {
        if (loadingActivity) return;
        loadingActivity = true;
        ActivitySummary.Text = UiLanguage.T("正在读取…");
        try
        {
            var history = await Task.Run(() => TokenActivity.Read(Preferences.SessionsPath));
            activity = history.Daily;
            if (activity.Count == 0) ActivitySummary.Text = UiLanguage.T("暂无用量记录");
            else ShowOverview(history);
            var year = DateTime.Today.Year;
            YearPicker.ItemsSource = activity.Keys.Select(d => d.Year).Append(year).Distinct().OrderDescending().ToArray();
            YearPicker.SelectedItem = year;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ActivitySummary.Text = UiLanguage.T("无法读取本机会话记录。");
        }
        finally { loadingActivity = false; }
    }

    void ShowOverview(TokenActivity history)
    {
        ActivitySummary.Visibility = Visibility.Collapsed;
        OverviewBox.Visibility = Visibility.Visible;
        void Add(string label, string value, string? tip = null)
        {
            var column = new StackPanel();
            column.Children.Add(new TextBlock { Text = value, ToolTip = tip, FontSize = 13, TextAlignment = TextAlignment.Center });
            column.Children.Add(new TextBlock { Text = UiLanguage.T(label), Foreground = Theme.Muted,
                Margin = new(0, 3, 0, 0), TextAlignment = TextAlignment.Center });
            ActivityOverview.Children.Add(new Border { Child = column, BorderBrush = Theme.Line,
                BorderThickness = new(ActivityOverview.Children.Count == 0 ? 0 : 1, 0, 0, 0) });
        }
        void Tokens(string label, long n)
        {
            string value = UiLanguage.Current == "en" ? n.ToString("N0")
                : n >= 100_000_000 ? $"{n / 1e8:0.#}{UiLanguage.T("亿")}"
                : n >= 10_000 ? $"{n / 1e4:0.#}{UiLanguage.T("万")}" : n.ToString("N0");
            Add(label, value, $"{n:N0} Token");
        }
        Tokens("累计 Token 数", history.Daily.Values.Sum());
        Tokens("Token 用量峰值", history.Daily.Values.Max());
        var time = history.LongestTask;
        string Unit(int n, string unit) => $"{n} {UiLanguage.T(unit)}";
        string Pair(int a, string first, int b, string second) => Unit(a, first) + (b == 0 ? "" : " " + Unit(b, second));
        Add("最长任务用时", time switch
        {
            { Days: > 0 } => Pair(time.Days, "天", time.Hours, "小时"),
            { Hours: > 0 } => Pair(time.Hours, "小时", time.Minutes, "分"),
            { Minutes: > 0 } => Pair(time.Minutes, "分", time.Seconds, "秒"),
            { Seconds: > 0 } => Unit(time.Seconds, "秒"),
            { TotalMilliseconds: > 0 } => $"{time.TotalMilliseconds:0} ms",
            _ => "—"
        });
        var (longest, current) = history.Streaks(DateOnly.FromDateTime(DateTime.Today));
        Add("最长连续天数", Unit(longest, "天"));
        Add("当前连续天数", Unit(current, "天"));
    }

    void DrawActivity(object sender, RoutedEventArgs e)
    {
        if (YearPicker.SelectedItem is not int year) return;
        var first = new DateOnly(year, 1, 1);
        int days = DateTime.IsLeapYear(year) ? 366 : 365;
        int offset = ((int)first.DayOfWeek + 6) % 7; // 每列从周一开始，跨年周只统计所选年份。
        int weeks = (offset + days + 6) / 7;
        const double gap = 3;
        double width = (ActivityPlot.Width + gap) / weeks;
        const double height = 98;
        var totals = Enumerable.Range(0, days).Select(i => activity.GetValueOrDefault(first.AddDays(i))).ToArray();
        long sum = totals.Sum();
        ActivityPlot.Children.Clear();
        void Add(FrameworkElement item, double x, double y, string? tip = null)
        {
            if (tip != null)
            {
                item.ToolTip = tip;
                ToolTipService.SetInitialShowDelay(item, 80);
                AutomationProperties.SetName(item, tip);
            }
            Canvas.SetLeft(item, x);
            Canvas.SetTop(item, y);
            ActivityPlot.Children.Add(item);
        }
        var culture = System.Globalization.CultureInfo.GetCultureInfo(UiLanguage.Current);
        for (int month = 1; month <= 12; month++)
        {
            var start = new DateOnly(year, month, 1);
            double x = Cumulative.IsChecked == true ? (start.DayOfYear - 1) * ActivityPlot.Width / days
                : (start.DayOfYear - 1 + offset) / 7 * width;
            Add(new TextBlock { Text = start.ToString("MMM", culture), FontSize = 11, Foreground = Theme.Muted }, x, height + 6);
        }
        if (Weekly.IsChecked == true)
        {
            var buckets = new long[weeks];
            for (int i = 0; i < days; i++) buckets[(i + offset) / 7] += totals[i];
            double max = Math.Max(1, buckets.Max());
            for (int w = 0; w < weeks; w++)
            {
                int from = w * 7 - offset;
                var bar = new Border { Background = buckets[w] == 0 ? Theme.Selected : Theme.Accent, CornerRadius = new(3),
                    Height = Math.Max(3, (height - 2) * buckets[w] / max), VerticalAlignment = VerticalAlignment.Bottom };
                Add(new Border { Width = width - gap, Height = height, Background = Brushes.Transparent, Child = bar }, w * width, 0,
                    $"{first.AddDays(Math.Max(0, from)):MM-dd} – {first.AddDays(Math.Min(days - 1, from + 6)):MM-dd} · {buckets[w]:N0} Token");
            }
        }
        else if (Cumulative.IsChecked == true)
        {
            double step = ActivityPlot.Width / days;
            var line = new Polyline { Stroke = Theme.Accent, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            line.Points.Add(new(0, height));
            Add(line, 0, 0);
            long running = 0;
            var today = DateOnly.FromDateTime(DateTime.Today);
            for (int i = 0; i < days && first.AddDays(i) <= today; i++)
            {
                running += totals[i];
                line.Points.Add(new((i + 1) * step, height - (height - 2) * running / Math.Max(1, sum)));
                Add(new Border { Width = step, Height = height, Background = Brushes.Transparent }, i * step, 0,
                    $"{first.AddDays(i):yyyy-MM-dd} · {running:N0} Token");
            }
        }
        else
        {
            string[] shades = Theme.Surface.Color.G > Theme.Ink.Color.G
                ? ["#F1F2F4", "#CBE5FF", "#68B6FF", "#0087FA", "#00529E"]
                : ["#303338", "#194877", "#176EB5", "#319BFA", "#9DD3FF"];
            var colors = shades.Select(hex => new SolidColorBrush(Theme.Parse(hex))).ToArray();
            double max = Math.Max(1, totals.Max());
            for (int slot = 0; slot < weeks * 7; slot++)
            {
                int i = slot - offset;
                bool inYear = i >= 0 && i < days;
                int level = !inYear || totals[i] == 0 ? 0 : (int)Math.Ceiling(4 * Math.Sqrt(totals[i] / max));
                Add(new Border { Width = width - gap, Height = 11, CornerRadius = new(3.5),
                        Background = colors[level], IsHitTestVisible = inYear },
                    slot / 7 * width, slot % 7 * 14, inYear ? $"{first.AddDays(i):yyyy-MM-dd} · {totals[i]:N0} Token" : null);
            }
        }
    }
}
