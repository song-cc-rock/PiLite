using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PiLite;

public partial class MainWindow
{
    static readonly (string Name, string Description)[] Builtins = [
        ("auto-compact", "切换自动上下文压缩（全局设置）"), ("clone", "将当前分支复制为独立新会话"),
        ("compact", "压缩上下文，可选附加说明"), ("copy", "复制最后一条助手消息"),
        ("name", "设置会话显示名称"), ("reload", "重新加载技能、提示词和工具"),
        ("session", "显示会话消息、Token 和费用统计"), ("side", "从当前会话派生一个侧聊")
    ];

    Task<(string Name, string Description, string Source)[]>? commands;
    CancellationTokenSource? search;
    readonly List<Button> suggestions = [];
    int selectedSuggestion, replaceAt, columns;
    bool files, inserting, completeFile;

    void DismissSuggestions(object? sender = null, RoutedEventArgs? e = null)
    {
        search?.Cancel();
        search = null;
        completeFile = false;
        Suggestions.Visibility = Visibility.Collapsed;
        suggestions.Clear();
        SuggestionRows.Children.Clear();
    }

    void ComposerResized(object sender, SizeChangedEventArgs e)
    {
        if (!Suggestions.IsVisible) return;
        if (e.WidthChanged && !files) Suggest(sender, e);
        else SizeSuggestions();
    }

    void SizeSuggestions() => Suggestions.MaxHeight = Math.Min(ActualHeight * (files ? .48 : .64), files ? 400 : 520);

    void Suggest(object sender, RoutedEventArgs e)
    {
        if (!inserting && Input.IsKeyboardFocused) RefreshSuggestions();
    }

    async void RefreshSuggestions()
    {
        DismissSuggestions();
        var session = active;
        if (session?.IsArchive == true || Input.SelectionLength != 0 ||
            Input.CaretIndex > Input.Text.Length || (!Input.Text.StartsWith('/') && !Input.Text.Contains('@'))) return;
        var before = Input.Text[..Input.CaretIndex];
        files = !before.StartsWith('/') || before.Any(char.IsWhiteSpace) || before.Length != Input.Text.Length;
        using var request = new CancellationTokenSource();
        search = request;
        try
        {
            if (files)
            {
                var match = Regex.Match(before, """(?<![a-zA-Z0-9_.])@(?:"([^"\r\n]*)|([^\s"@]*))\z""");
                if (!match.Success) return;
                replaceAt = match.Index;
                var query = before[(replaceAt + 1)..].TrimStart('"');
                if (ProjectRoot is not { } projectRoot)
                {
                    foreach (var file in Attachments().Where(a => !a.Temporary && a.Quote == null &&
                        a.Path.Contains(query, StringComparison.OrdinalIgnoreCase)))
                        AddFileRow(file.Path.Replace('\\', '/'));
                    var label = UiLanguage.T("选择本地文件…");
                    var browse = Suggestion("", new StackPanel { Orientation = Orientation.Horizontal, Children = {
                        new Icon { Kind = "folder", Margin = new(0, 0, 9, 0) }, new TextBlock { Text = label } } });
                    System.Windows.Automation.AutomationProperties.SetName(browse, label);
                    SuggestionRows.Children.Add(browse);
                    DisplaySuggestions();
                    return;
                }
                if (query.Length > 0) await Task.Delay(70, request.Token);
                var paths = await Task.Run(() => FileSuggestions.Find(projectRoot, query, request.Token), request.Token);
                if (request.IsCancellationRequested) return;
                foreach (var path in paths) AddFileRow(path);
                if (completeFile && paths.Length > 0) { InsertSuggestion(paths[0]); return; }
            }
            else
            {
                replaceAt = 0;
                var query = before[1..];
                if (query.Contains('/') || query.Contains('\\')) return;
                AddCommands("内置", Builtins.Select(c => (c.Name, UiLanguage.T(c.Description))), query);
                DisplaySuggestions();
                if (commands == null)
                {
                    await Task.Delay(90, request.Token);
                    if (session == null) commands ??= Task.Run(Skills.GlobalCommands);
                    else
                    {
                        if (!await Connect() || request.IsCancellationRequested || active != session || agent == null) return;
                        commands ??= agent.CommandsAsync();
                    }
                }
                var extra = await commands;
                if (request.IsCancellationRequested) return;
                foreach (var group in extra.GroupBy(c => c.Source).OrderBy(g => g.Key))
                    AddCommands(group.Key switch { "skill" => "技能", "prompt" => "提示词", _ => "扩展" },
                        group.Select(c => (c.Name, c.Description)), query);
            }
            DisplaySuggestions();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or InvalidDataException
            or UnauthorizedAccessException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            if (!request.IsCancellationRequested) { commands = null; Notify(ex.Message, true); }
        }
        finally { if (search == request) search = null; }
    }

    void DisplaySuggestions()
    {
        var count = suggestions.Count;
        SuggestionTitle.Text = files && ProjectRoot == null ? UiLanguage.T("引用文件") : string.Format(UiLanguage.T(files ? "文件 · {0} 个匹配项" : "斜杠命令 · {0} 个命令"), count);
        if (Suggestions.IsVisible) return;
        SizeSuggestions();
        Suggestions.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count == 0) return;
        SuggestionScroll.ScrollToTop();
        HighlightSuggestion(0);
    }

    Button Suggestion(string value, object content)
    {
        var button = new Button { Content = content, Tag = value, Focusable = false, Foreground = Theme.Ink,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, BorderThickness = new(1), Margin = files ? new(4, 0, 4, 0) : new(4),
            Padding = files ? new(8, 0, 8, 0) : new(10, 7, 10, 7), MinHeight = files ? 30 : 58,
            Background = files ? Brushes.Transparent : Theme.Paper, BorderBrush = files ? Brushes.Transparent : Theme.Line };
        System.Windows.Automation.AutomationProperties.SetName(button, value);
        button.MouseMove += (_, _) =>
        {
            int index = suggestions.IndexOf(button);
            if (index >= 0 && index != selectedSuggestion) HighlightSuggestion(index);
        };
        button.Click += (_, _) => InsertSuggestion(value);
        suggestions.Add(button);
        return button;
    }

    void AddFileRow(string path)
    {
        var kind = path.EndsWith('/') ? "folder" : PiLite.Icon.FileKind(path);
        var row = new DockPanel();
        row.Children.Add(new Icon { Kind = kind, Margin = new(0, 0, 9, 0) });
        var label = Appearance.Monospace(new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
        var name = path.TrimEnd('/').LastIndexOf('/') + 1;
        if (name > 0) label.Inlines.Add(new System.Windows.Documents.Run(path[..name]) { Foreground = Theme.Muted });
        label.Inlines.Add(path[name..]);
        row.Children.Add(label);
        var button = Suggestion(path, row);
        button.ToolTip = path;
        SuggestionRows.Children.Add(button);
    }

    void AddCommands(string heading, IEnumerable<(string Name, string Description)> items, string query)
    {
        var choices = items.Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (choices.Length == 0) return;
        var title = new DockPanel { Margin = new(10, 13, 10, 3) };
        var count = new TextBlock { Text = choices.Length.ToString(), Foreground = Theme.Muted, FontSize = 10 };
        DockPanel.SetDock(count, Dock.Right);
        title.Children.Add(count);
        title.Children.Add(new TextBlock { Text = UiLanguage.T(heading), Foreground = Theme.Muted, FontSize = 10, FontWeight = FontWeights.SemiBold });
        SuggestionRows.Children.Add(title);
        columns = Math.Clamp((int)(Composer.ActualWidth - 12) / 220, 1, 3);
        var grid = new UniformGrid { Columns = Math.Min(choices.Length, columns), Margin = new(6, 0, 6, 4) };
        foreach (var (name, description) in choices)
        {
            var label = new StackPanel();
            label.Children.Add(Appearance.Monospace(new TextBlock { Text = "/" + name, FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis }));
            label.Children.Add(new TextBlock { Text = description, FontSize = 11, Foreground = Theme.Muted, Margin = new(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 30 });
            var button = Suggestion("/" + name, label);
            button.ToolTip = description;
            grid.Children.Add(button);
        }
        SuggestionRows.Children.Add(grid);
    }

    void HighlightSuggestion(int index)
    {
        if (selectedSuggestion < suggestions.Count)
        {
            var last = suggestions[selectedSuggestion];
            last.Background = files ? Brushes.Transparent : Theme.Paper;
            last.BorderBrush = files ? Brushes.Transparent : Theme.Line;
        }
        selectedSuggestion = Math.Clamp(index, 0, suggestions.Count - 1);
        var next = suggestions[selectedSuggestion];
        next.Background = Theme.Selected;
        if (!files) next.BorderBrush = Theme.Accent;
        next.BringIntoView();
    }

    bool SuggestionKey(Key key)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return false;
        if (key == Key.Escape && (search != null || suggestions.Count > 0)) { DismissSuggestions(); return true; }
        if (files && search != null && key is Key.Tab or Key.Enter) { completeFile = true; return true; }
        if (suggestions.Count == 0) return false;
        if (key is Key.Up or Key.Down || !files && key is Key.Left or Key.Right)
        {
            int step = files || key is Key.Left or Key.Right ? 1 : columns;
            HighlightSuggestion(selectedSuggestion + (key is Key.Up or Key.Left ? -step : step));
            return true;
        }
        if (key is not (Key.Tab or Key.Enter)) return false;
        var value = (string)suggestions[selectedSuggestion].Tag;
        if (!files && key == Key.Enter && Input.Text == value && !state.CtrlEnter) return false;
        InsertSuggestion(value);
        return true;
    }

    void InsertSuggestion(string value)
    {
        if (files && value.Length == 0)
        {
            DismissSuggestions();
            var picker = new Microsoft.Win32.OpenFileDialog { Title = UiLanguage.T("引用文件") };
            inserting = true;
            try
            {
                if (picker.ShowDialog(this) != true) return;
                value = picker.FileName.Replace('\\', '/');
            }
            finally { Input.Focus(); inserting = false; }
        }
        var directory = files && value.EndsWith('/');
        var quote = files && (value.Contains(' ') || Input.Text.AsSpan(replaceAt).StartsWith("@\""));
        var text = !files ? value : quote ? "@\"" + value + (directory ? "" : "\"") : "@" + value;
        var end = Input.CaretIndex;
        if (quote && end < Input.Text.Length && Input.Text[end] == '"') end++;
        if (!directory && (end == Input.Text.Length || !char.IsWhiteSpace(Input.Text[end]))) text += " ";
        DismissSuggestions();
        inserting = true;
        Input.Select(replaceAt, end - replaceAt);
        Input.SelectedText = text;
        Input.CaretIndex = replaceAt + text.Length;
        Input.Focus();
        inserting = false;
        if (directory) Suggest(Input, new());
    }
}
