using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PiLite;

public partial class MainWindow
{
    Agent? agent;
    string[] models = [];
    bool busy, connecting, sending, follow = true;
    TextBox? streaming;
    readonly Dictionary<(string Root, string? Id), (string Text, string[] Images)> drafts = [];
    readonly List<(string Kind, string Text, string? Detail)> historyBuffer = [];

    void Notify(string message, bool error = false)
    {
        Status.Text = message.ReplaceLineEndings(" ");
        Status.ToolTip = message;
        Status.Foreground = error ? Brushes.Firebrick : Brushes.SlateGray;
        Status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void Disconnect()
    {
        agent?.Dispose();
        agent = null;
        models = [];
        busy = connecting = sending = false;
    }

    async Task<bool> Connect()
    {
        if (active == null || connecting) return false;
        if (agent is CodexAgent && !busy && agent.ContextWindow != state.WindowFor(active.Model))
        {
            Disconnect();
            if (!state.Sessions.Contains(active)) active.Id = null;
        }
        if (agent != null) return true;
        connecting = true;
        UpdateControls();
        Notify($"正在连接 {active.Engine}…");
        var current = active;
        bool useDefault = current.Model == null;
        Agent client = current.Engine == "Codex" ? new CodexAgent() : new PiAgent();
        agent = client;
        client.Options = state;
        client.ContextWindow = state.WindowFor(current.Model);
        bool replay = Messages.Children.Count == 0 && historyBuffer.Count == 0;
        client.Received = (kind, text, detail) =>
        {
            if (client != agent) return;
            if (connecting && kind is "user" or "assistant" or "tool")
            {
                if (replay) historyBuffer.Add((kind, text, detail));
                return;
            }
            Receive(kind, text, detail);
        };
        try
        {
            await Task.Run(() => client.OpenAsync(current.Root, current.Id));
            // 等待已排队的初始化事件，防止默认模型覆盖用户随后选中的模型。
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
            if (client != agent) return false;
            if (models.Length == 0)
            {
                Notify("暂无已启用的模型，请在设置中连接供应商或启用模型。", true);
                Disconnect();
                return false;
            }
            if (useDefault && client is PiAgent && current.Engine == state.Engine && !state.Sessions.Contains(current)
                && current.Model?.StartsWith(state.DefaultProvider + "/") != true &&
                models.FirstOrDefault(id => id.StartsWith(state.DefaultProvider + "/")) is {} preferred)
            {
                current.Model = preferred;
                current.Effort = null;
            }
            if (current.Model == null || !models.Contains(current.Model))
            {
                current.Model = models[0];
                current.Effort = null;
            }
            Notify("");
            if (client is CodexAgent && client.ContextWindow != state.WindowFor(current.Model))
            {
                connecting = false;
                return await Connect();
            }
            return true;
        }
        catch (Exception ex)
        {
            if (agent == client) { Disconnect(); Notify(ex.Message, true); }
            return false;
        }
        finally
        {
            connecting = false;
            if (replay && Messages.Children.Count == 0) LoadPrevious();
            UpdateControls();
        }
    }

    void Receive(string kind, string text, string? detail)
    {
        if (active == null) return;
        switch (kind)
        {
            case "session": active.Id = text; break;
            case "models":
                models = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Where(id => !state.Disabled.Contains(active.Engine == "Codex" ? "codex/" + id : id)).ToArray();
                break;
            case "effort":
                if (!connecting) { active.Effort = text; UpdateControls(); }
                break;
            case "model":
                if (connecting && active.Model != null && models.Contains(active.Model)) break;
                active.Model = text;
                active.Effort = detail;
                UpdateControls();
                break;
            case "user": AddUser(text); break;
            case "delta":
                if (streaming == null)
                {
                    AddLabel();
                    streaming = new TextBox { Background = Brushes.Transparent, BorderThickness = new(0),
                        IsReadOnly = true, FontSize = 14, TextWrapping = TextWrapping.Wrap, IsUndoEnabled = false };
                    Messages.Children.Add(streaming);
                }
                streaming.AppendText(text);
                break;
            case "assistant":
                if (streaming != null) { Messages.Children.Remove(streaming); streaming = null; }
                else AddLabel();
                var answer = Markdown.Render(text);
                answer.Margin = new(0, 0, 0, 14);
                Messages.Children.Add(answer);
                break;
            case "tool":
                bool failed = text.Contains("未完成");
                var row = new TextBlock { FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11.5,
                    Foreground = failed ? Brushes.Firebrick : Brushes.DarkGreen, Text = text + "  ", TextTrimming = TextTrimming.CharacterEllipsis };
                row.Inlines.Add(new System.Windows.Documents.Run(detail) { Foreground = Brushes.SlateGray });
                Messages.Children.Add(new Border { CornerRadius = new(7), BorderThickness = new(1),
                    BorderBrush = failed ? Brushes.MistyRose : new SolidColorBrush(Color.FromRgb(188, 237, 202)),
                    Background = failed ? Brushes.Snow : new SolidColorBrush(Color.FromRgb(246, 253, 248)),
                    Padding = new(10, 6, 10, 6), Child = row, ToolTip = detail, Margin = new(0, 2, 0, 6) });
                break;
            case "status": Notify(text); break;
            case "closed":
            case "error":
            case "done":
                if (kind == "closed") Disconnect();
                busy = false;
                streaming = null;
                Notify(text, kind != "done");
                UpdateControls();
                break;
        }
        if (Messages.Children.Count > 0) Welcome.Visibility = Visibility.Collapsed;
    }

    void AddUser(string text)
    {
        Messages.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 690,
            Background = new SolidColorBrush(Color.FromRgb(247, 248, 250)), CornerRadius = new(12),
            Padding = new(13, 10, 13, 10), BorderThickness = new(1), BorderBrush = (Brush)FindResource("Line"),
            Margin = new(24, 5, 0, 21), Child = new TextBox { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14,
                BorderThickness = new(0), Background = Brushes.Transparent, IsReadOnly = true, IsUndoEnabled = false } });
        Welcome.Visibility = Visibility.Collapsed;
    }

    void AddLabel() => Messages.Children.Add(new TextBlock
    {
        Text = active?.Model ?? active?.Engine, Margin = new(0, 8, 0, 5), FontSize = 11, Foreground = Brushes.SlateGray
    });

    // 仅在向上翻页时为更早的消息创建 WPF 文档。
    void LoadPrevious()
    {
        int start = Math.Max(0, historyBuffer.Count - 64);
        int existing = Messages.Children.Count;
        foreach (var item in historyBuffer.Skip(start))
            Receive(item.Kind, item.Text, item.Detail);
        for (int i = existing; existing > 0 && i < Messages.Children.Count; i++)
        {
            var last = Messages.Children[Messages.Children.Count - 1];
            Messages.Children.Remove(last);
            Messages.Children.Insert(0, last);
        }
        historyBuffer.RemoveRange(start, historyBuffer.Count - start);
    }

    void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != History) return;
        if (e.ExtentHeightChange == 0 && e.VerticalChange != 0) follow = History.ScrollableHeight - History.VerticalOffset < 32;
        if (follow && e.ExtentHeightChange != 0) History.ScrollToEnd();
        if (!connecting && !busy && historyBuffer.Count > 0 && e.VerticalOffset < 16 && e.VerticalChange < 0)
        {
            double height = History.ExtentHeight;
            LoadPrevious();
            History.UpdateLayout();
            History.ScrollToVerticalOffset(History.ExtentHeight - height);
        }
    }

    void UpdateControls()
    {
        var engine = active?.Engine ?? state.Engine;
        ModelName.Text = active?.Model ?? engine + "  ·  选择模型";
        Level.Text = active?.Effort ?? "默认";
        Effort.Visibility = active?.Model != null && !active.Model.StartsWith("pilite") ? Visibility.Visible : Visibility.Collapsed;
        Compact.Visibility = active != null && state.Sessions.Contains(active) ? Visibility.Visible : Visibility.Collapsed;
        Model.IsEnabled = Effort.IsEnabled = Compact.IsEnabled = !busy && !connecting && !sending;
        Stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SendText.Text = busy ? "引导" : "发送";
        Input.IsEnabled = Attach.IsEnabled = active != null;
        Placeholder.Text = active == null ? "先打开一个项目" : busy ? "输入补充指令…" : "输入任务，或从文件面板引用文件…";
        Changed();
    }

    void Changed(object? sender = null, TextChangedEventArgs? e = null)
    {
        Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        Send.IsEnabled = active != null && !sending && !connecting && (!string.IsNullOrWhiteSpace(Input.Text) || Pictures.Children.Count > 0);
    }

    string[] Images() => Pictures.Children.OfType<Button>().Select(b => (string)b.Tag).ToArray();

    void AttachImage(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Multiselect = true, Filter = "图片|*.png;*.jpg;*.jpeg;*.gif;*.webp" };
        if (picker.ShowDialog(this) != true) return;
        foreach (var path in picker.FileNames) AddImage(path);
    }

    void AddImage(string path)
    {
        if (Images().Contains(path)) return;
        var tag = new Button { Tag = path, ToolTip = "移除 " + path, Background = Brushes.WhiteSmoke,
            Content = new TextBlock { Text = Path.GetFileName(path) + "   ×" }, Margin = new(1, 0, 4, 5) };
        tag.Click += (_, _) => { Pictures.Children.Remove(tag); Changed(); };
        Pictures.Children.Add(tag);
        Changed();
    }

    void InputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != (state.CtrlEnter ? ModifierKeys.Control : ModifierKeys.None)) return;
        e.Handled = true;
        if (Send.IsEnabled) Submit(sender, e);
    }

    async void Submit(object sender, RoutedEventArgs e)
    {
        if (!Send.IsEnabled || active == null || !await Connect() || agent == null) return;
        string text = Input.Text.Trim();
        var pictures = Images();
        bool steer = busy;
        var client = agent;
        try
        {
            if (pictures.Sum(path => new FileInfo(path).Length) > 20 * 1024 * 1024)
            {
                Notify("每次发送的图片合计不能超过 20 MB。", true);
                return;
            }
            busy = sending = follow = true;
            UpdateControls();
            Notify(steer ? "正在补充指令…" : "正在处理…");
            string display = string.Join("\n", pictures.Select(path => "［图片］" + Path.GetFileName(path)).Append(text)).Trim();
            Input.Clear();
            Pictures.Children.Clear();
            AddUser(display);
            await client.SendAsync(text, active.Model, active.Effort, pictures, steer);
            if (client != agent) return;
            if (!state.Sessions.Remove(active))
            {
                var title = display.ReplaceLineEndings(" ");
                active.Title = title.Length > 48 ? title[..48] + "…" : title;
                Heading.Text = new DirectoryInfo(active.Root).Name + "  /  " + active.Title;
            }
            state.Sessions.Insert(0, active);
            RebuildList();
            SaveState();
        }
        catch (Exception ex)
        {
            if (client != agent) return;
            if (Input.Text == "") Input.Text = text;
            foreach (var path in pictures) AddImage(path);
            if (!steer) busy = false;
            Notify(ex.Message, true);
        }
        finally { sending = false; UpdateControls(); Input.Focus(); }
    }

    async void Interrupt(object sender, RoutedEventArgs e)
    {
        if (!busy || agent == null) return;
        Notify("正在停止…");
        try { await agent.StopAsync(); }
        catch (Exception ex) { Disconnect(); UpdateControls(); Notify(ex.Message, true); }
    }

    async void Compress(object sender, RoutedEventArgs e)
    {
        if (!await Connect() || agent == null) return;
        busy = true;
        Notify("正在压缩上下文…");
        UpdateControls();
        try { await agent.CompactAsync(); }
        catch (Exception ex) { busy = false; UpdateControls(); Notify(ex.Message, true); }
    }

    async void SelectModel(object sender, RoutedEventArgs e)
    {
        if (active == null || !await Connect()) { ShowSettings(Model, e); return; }
        Menu(Model, models, active.Model, value =>
        {
            active.Model = value;
            active.Effort = null;
            UpdateControls();
        });
    }

    void SelectEffort(object sender, RoutedEventArgs e)
    {
        if (active == null) return;
        string[] values = active.Engine == "Pi" ? ["off", "minimal", "low", "medium", "high", "xhigh", "max"] : ["low", "medium", "high", "xhigh"];
        Menu(Effort, values, active.Effort, value => { active.Effort = value; UpdateControls(); });
    }

    static void Menu(Button target, string[] values, string? selected, Action<string> choose)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Top, MaxHeight = 380 };
        foreach (var value in values)
        {
            var item = new MenuItem { Header = new TextBlock { Text = value }, IsChecked = value == selected };
            item.Click += (_, _) => choose(value);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
