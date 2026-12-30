using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PiLite;

public partial class MainWindow
{
    PiAgent? agent;
    ModelInfo[] catalog = [];
    IEnumerable<string> EnabledModels => catalog.Where(m => !state.Disabled.Contains(m.Id) ||
        (active is { OutsideScope: true } && active.Model == m.Id)).Select(m => m.Id);
    bool busy, connecting, sending, reconnect, follow = true;
    Markdown.Streaming? streaming;
    string pendingApproval = Session.NewApproval;
    string SelectedApproval => active?.Approval ?? pendingApproval;
    readonly Dictionary<(string Root, string? Id), (string Text, Attachment[] Attachments, string Approval)> drafts = [];
    readonly HashSet<Session> readingQuotes = [];
    readonly List<(string Kind, string Text, string? Detail)> historyBuffer = [];

    void Notify(string message, bool error = false)
    {
        Status.Text = message.ReplaceLineEndings(" ");
        Status.ToolTip = message;
        Status.Foreground = error ? Theme.Danger : Theme.Muted;
        Status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void EndStream(bool replace = false)
    {
        if (streaming == null) return;
        if (replace)
        {
            streaming.Stop();
            Messages.Children.Remove(streaming.View);
        }
        else streaming.Flush();
        streaming = null;
    }

    void Disconnect()
    {
        EndStream();
        ClearUsage();
        DismissSuggestions();
        commands = null;
        agent?.Dispose();
        agent = null;
        opening = null;
        turn = new();
        ClearTools();
        busy = connecting = reconnect = false;
    }

    Task<bool>? opening;
    Task<bool> Connect() => opening is { IsCompleted: false } ? opening : opening = OpenSession();

    async Task<bool> OpenSession()
    {
        if (active == null || active.IsArchive) return false;
        if (reconnect && !busy) Disconnect();
        if (agent != null) return true;
        connecting = true;
        UpdateControls();
        var current = active;
        bool useDefault = current.Model == null;
        var client = new PiAgent { Options = state, Approval = current.Approval };
        agent = client;
        bool replay = Messages.Children.Count == 0 && historyBuffer.Count == 0;
        client.Received = (kind, text, detail) =>
        {
            if (client != agent)
            {
                ReceiveBackground(current, client, kind, text, detail);
                return;
            }
            if (connecting && kind is "user" or "assistant" or "tool" or "thinking" or "meta")
            {
                if (replay) historyBuffer.Add((kind, text, detail));
                return;
            }
            Receive(kind, text, detail);
        };
        try
        {
            var sessionId = state.Sessions.Contains(current) ? current.Id : null;
            if (sessionId != null && replay)
            {
                var local = await Task.Run(() => client.ReadHistory(current));
                if (client != agent) return false;
                if (local.Count > 0)
                {
                    replay = false;
                    historyBuffer.AddRange(local);
                    LoadPrevious();
                }
            }
            if (LoadingHistory.Visibility != Visibility.Visible) Notify($"正在连接 {current.Engine}…");
            await Task.Run(() => client.OpenAsync(current.Root, sessionId, replay));
            if (client != agent) return false;
            if (state.AutoCompaction is bool enabled && enabled != client.AutoCompaction)
                await client.SetAutoCompactionAsync(enabled);
            // 等待已排队的初始化事件，防止默认模型覆盖用户随后选中的模型。
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
            if (client != agent) return false;
            if (replay && historyBuffer.Count > 0) LoadPrevious();
            catalog = client.Models;
            var models = EnabledModels.ToArray();
            if (models.Length == 0)
            {
                Notify(UiLanguage.T("暂无已启用的模型，请在设置中连接供应商或启用模型。"), true);
                Disconnect();
                return false;
            }
            if (useDefault && sessionId == null && current.Model?.StartsWith(state.DefaultProvider + "/") != true &&
                models.FirstOrDefault(id => id.StartsWith(state.DefaultProvider + "/")) is {} preferred)
            {
                current.Model = preferred;
                current.Effort = null;
            }
            if (useDefault && sessionId == null && !models.Contains(current.Model))
            {
                current.Model = models[0];
                current.Effort = null;
            }
            Notify(models.Contains(current.Model) ? "" : UiLanguage.T("原模型不可用，请重新选择模型。"));
            if (sessionId != null) _ = RefreshUsage();
            return true;
        }
        catch (Exception ex)
        {
            if (agent == client)
            {
                if (replay) historyBuffer.Clear();
                Disconnect();
                Notify(ex.Message, true);
            }
            return false;
        }
        finally
        {
            if (client == agent) connecting = false;
            if (client == agent || agent == null) UpdateControls();
        }
    }

    void Receive(string kind, string text, string? detail)
    {
        if (active == null) return;
        switch (kind)
        {
            case "started" when !busy:
                busy = true;
                UpdateControls();
                break;
            case "session": active.Id = text; break;
            case "effort":
                if (!connecting) { active.Effort = text; UpdateControls(); }
                break;
            case "model":
                if (connecting && (active.Model != null || state.Sessions.Contains(active))) break;
                active.Model = text;
                active.Effort = detail;
                UpdateControls();
                break;
            case "meta": ReadMessageInfo(text); break;
            case "user":
                AddUser(SessionFiles.CompactQuotes(text), true, detail?.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    .Bubble.Tag = new SentInput(OriginalInput(text));
                break;
            case "delta":
                if (streaming == null)
                {
                    if (Status.Text == UiLanguage.T("等待模型响应…")) Notify("");
                    streaming = new();
                    Messages.Children.Add(streaming.View);
                }
                streaming.Append(text);
                break;
            case "assistant":
                EndStream(replace: true);
                AddAnswer(text);
                break;
            case "tool":
                AddDetail(text, detail);
                break;
            case "toolStart": StartTool(text, detail!); return;
            case "toolEnd": EndTool(text); return;
            case "input": Remind(true); break;
            case "thinking":
                AddDetail(UiLanguage.T("思考摘要"), text, true);
                break;
            case "hint":
                if (detail != null && (text switch {
                    "cacheMiss" => state.CacheMiss, "cacheWarm" => state.CacheWarm,
                    "compactionCost" => state.CompactionCost, "droppedReasoning" => state.DroppedReasoning, _ => false }))
                    Messages.Children.Add(new TextBlock { Text = detail, Foreground = Theme.Muted, FontSize = 12,
                        TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 8) });
                break;
            case "status": Notify(text); break;
            case "stopped":
            case "closed":
            case "error":
            case "done":
                ClearTools();
                if (busy && active != null) _ = Tree.RefreshAsync();
                EndStream();
                turn = new();
                if (kind == "done" && busy && active != null)
                {
                    if (agent != null && StartQueued(active, agent)) break;
                    CompleteChat(active);
                }
                if (kind == "closed") Disconnect();
                else _ = RefreshUsage();
                busy = false;
                Notify(text, kind is "error" or "closed");
                UpdateControls();
                break;
        }
        if (Messages.Children.Count > 0) Welcome.Visibility = Visibility.Collapsed;
    }

    void SelectionActions(object sender, MouseButtonEventArgs e)
    {
        if (!state.SelectionMenu) return;
        var selected = Keyboard.FocusedElement switch
        {
            TextBox box when Messages.IsAncestorOf(box) => box.SelectedText,
            FlowDocumentScrollViewer view when Messages.IsAncestorOf(view) => view.Selection?.Text,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(selected)) return;
        var popup = new ContextMenu { Placement = PlacementMode.MousePoint };
        var copy = new MenuItem { Header = UiLanguage.T("复制") };
        var quote = new MenuItem { Header = UiLanguage.T("引用") };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(selected); }
            catch (System.Runtime.InteropServices.COMException) { Notify("剪贴板正忙，请重试。", true); }
        };
        quote.Click += (_, _) =>
        {
            Input.SelectedText = "> " + selected.Trim().ReplaceLineEndings("\n> ") + "\n\n";
            Input.CaretIndex = Input.SelectionStart + Input.SelectionLength;
            Input.Focus();
        };
        popup.Items.Add(copy);
        if (Input.IsEnabled) popup.Items.Add(quote);
        popup.IsOpen = true;
    }

    (Border Bubble, StackPanel? Footer) AddUser(string text, bool history = false, string[]? pictures = null)
    {
        if (!history) turn = new() { Started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        var body = new StackPanel();
        if (pictures is { Length: > 0 })
        {
            var images = new WrapPanel { MaxWidth = 640, Margin = new(0, 0, 0, text.Length == 0 ? 0 : 5) };
            foreach (var picture in pictures)
            {
                try
                {
                    if (history && picture.Length > ImageLimit * 4 / 3 + 4) throw new FormatException();
                    // 发送成功后临时截图会被删除。只保留编码数据，点击时才解码原图。
                    var bytes = history ? Convert.FromBase64String(picture) : File.ReadAllBytes(picture);
                    if (bytes.Length > ImageLimit) throw new FormatException();
                    using var stream = new MemoryStream(bytes, writable: false);
                    images.Children.Add(PreviewButton(Thumbnail(stream, 160), UiLanguage.T("图片"),
                        () => new MemoryStream(bytes, writable: false)));
                }
                catch (Exception ex) when (AttachmentError(ex))
                {
                    images.Children.Add(new TextBlock { Text = "［" + UiLanguage.T("图片") + "］" });
                }
            }
            body.Children.Add(images);
        }
        if (text.Length > 0)
        {
            var message = new TextBox { Text = text, TextWrapping = TextWrapping.Wrap,
                BorderThickness = new(0), Background = Brushes.Transparent, IsReadOnly = true, IsUndoEnabled = false };
            message.SetResourceReference(Control.FontSizeProperty, "ChatSize");
            body.Children.Add(message);
        }
        bool hasFooter = text.Length > 0 || turn.Started != null;
        var bubble = new Border { HorizontalAlignment = HorizontalAlignment.Right,
            Background = Theme.Paper, CornerRadius = new(12),
            Padding = new(13, 10, 13, 10), BorderThickness = new(1), BorderBrush = Theme.Line,
            Margin = new(24, 5, 0, hasFooter ? 4 : 21), Child = body };
        bubble.SetResourceReference(MaxWidthProperty, "BubbleWidth");
        Messages.Children.Add(bubble);
        StackPanel? footer = null;
        if (hasFooter)
        {
            footer = new StackPanel { Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 0, 0, 12) };
            if (text.Length > 0) footer.Children.Add(CopyButton(text));
            if (turn.Started is long timestamp) footer.Children.Add(MessageTime(timestamp));
            Messages.Children.Add(footer);
        }
        Welcome.Visibility = Visibility.Collapsed;
        return (bubble, footer);
    }

    // 仅在向上翻页时为更早的消息创建 WPF 文档。
    void LoadPrevious()
    {
        LoadingHistory.Visibility = Visibility.Collapsed;
        int start = Math.Max(0, historyBuffer.Count - 64);
        // 按完整轮次分页，避免拆开元数据、工具结果和最后一条回答。
        if (start > 0 && historyBuffer[start].Kind != "user")
        {
            var first = historyBuffer.FindLastIndex(start, item => item.Kind == "user");
            if (first >= 0) start = first;
        }
        if (start > 0 && historyBuffer[start - 1].Kind == "meta") start--;
        var current = turn;
        turn = new();
        int existing = Messages.Children.Count;
        foreach (var item in historyBuffer.Skip(start))
            Receive(item.Kind, item.Text, item.Detail);
        turn = current;
        for (int i = existing; existing > 0 && i < Messages.Children.Count; i++)
        {
            var last = Messages.Children[Messages.Children.Count - 1];
            Messages.Children.Remove(last);
            Messages.Children.Insert(0, last);
        }
        historyBuffer.RemoveRange(start, historyBuffer.Count - start);
    }

    void ShowLatest(object sender, RoutedEventArgs e)
    {
        follow = true;
        History.ScrollToEnd();
    }

    void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != History) return;
        bool nearEnd = History.ScrollableHeight - History.VerticalOffset < 32;
        JumpToLatest.Visibility = nearEnd ? Visibility.Collapsed : Visibility.Visible;
        if (nearEnd || e.ExtentHeightChange == 0 && e.VerticalChange != 0) follow = nearEnd;
        if (follow && e.ExtentHeightChange != 0) History.ScrollToEnd();
        if (!sending && !busy && Messages.Children.Count > 0 && historyBuffer.Count > 0 && e.VerticalOffset < 16 && e.VerticalChange < 0)
        {
            double height = History.ExtentHeight;
            LoadPrevious();
            History.UpdateLayout();
            History.ScrollToVerticalOffset(History.ExtentHeight - height);
        }
    }

    void UpdateControls()
    {
        var archived = active?.IsArchive == true;
        LoadingHistory.Visibility = connecting && Messages.Children.Count == 0 && active?.Id != null && state.Sessions.Contains(active)
            ? Visibility.Visible : Visibility.Collapsed;
        ArchiveBar.Visibility = archived ? Visibility.Visible : Visibility.Collapsed;
        Composer.Visibility = ComposerTools.Visibility = archived ? Visibility.Collapsed : Visibility.Visible;
        var id = SelectedModel;
        RefreshModelName();
        Model.ToolTip = id ?? UiLanguage.T("切换模型");
        Level.Text = active?.Effort ?? UiLanguage.T("默认");
        Effort.Visibility = active?.Model != null && !active.Model.StartsWith("pilite") ? Visibility.Visible : Visibility.Collapsed;
        Compact.Visibility = active != null && state.Sessions.Contains(active) ? Visibility.Visible : Visibility.Collapsed;
        bool compacting = active?.Compacting == true;
        CompactLabel.Text = UiLanguage.T(compacting ? "压缩中…" : "压缩");
        ShowCompaction();
        Model.IsEnabled = Effort.IsEnabled = Compact.IsEnabled = !busy && !connecting && !sending && !archived;
        Approval.IsEnabled = Model.IsEnabled;
        ApprovalLabel.Text = UiLanguage.T(SelectedApproval switch { "full" => "完全访问", "auto" => "帮我批准", _ => "请求批准" });
        bool full = SelectedApproval == "full";
        FullAccessShield.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        Approval.Foreground = full ? Theme.Warning : Theme.Muted;
        Stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Send.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        ShowQueue();
        Input.IsEnabled = Attach.IsEnabled = Pictures.IsEnabled = !archived && !Input.IsReadOnly;
        Placeholder.Text = UiLanguage.T(active == null ? "输入消息，发送时自动创建工作区…" :
            !busy || compacting ? "输入消息…　/ 命令　@ 文件" : state.QueueWhileBusy ? "输入下一轮消息…" : "输入补充指令…");
        Changed();
        RefreshSessionIndicators();
        if (pendingSelection != null && !sending && !connecting)
            Dispatcher.InvokeAsync(() => pendingSelection?.Invoke(), System.Windows.Threading.DispatcherPriority.Background);
    }

    bool CanSubmit => active?.IsArchive != true && active?.Compacting != true && !sending && readingQuotes.Count == 0 &&
        (agent == null || !stopping.Contains(agent) && !dispatching.Contains(agent)) &&
        (!string.IsNullOrWhiteSpace(Input.Text) || Pictures.Children.Count > 0);

    void Changed(object? sender = null, TextChangedEventArgs? e = null)
    {
        Placeholder.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        Send.IsEnabled = !busy && CanSubmit;
        if (e != null)
        {
            inputHistory = null;
            Suggest(Input, e);
        }
    }

    Attachment[] Attachments() => Pictures.Children.OfType<Border>().Select(b => (Attachment)b.Tag).ToArray();

    async void InsertSession(Session session)
    {
        var target = active;
        if (target is not { IsArchive: false } || sending || session.Id == null ||
            Attachments().Any(a => a.Path == session.Id) || !readingQuotes.Add(session)) return;
        Changed();
        try
        {
            var quote = await Task.Run(() => SessionFiles.Quote(session));
            if (active != target || !state.Sessions.Contains(session)) return;
            var references = Attachments().Where(a => a.Quote != null).ToArray();
            if (references.Length >= 8 || references.Sum(a => a.Quote!.Length + 2) + quote.Length > 60000)
            {
                Notify(UiLanguage.T("每条消息最多引用 8 个会话，共 6 万字。"), true);
                return;
            }
            AddAttachment(new(session.Id, quote, session.Title));
            Input.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (active == target) Notify(ex.Message, true);
        }
        finally { readingQuotes.Remove(session); Changed(); }
    }

    sealed record SentInput(string Text);
    sealed record InputHistory(string[] Messages, string Draft, int Caret, int Index);
    InputHistory? inputHistory;

    // 回放的消息可能在正文后附有 PiLite 生成的文件内容或会话引用，不把它们填回输入框。
    static string OriginalInput(string prompt)
    {
        var attachment = System.Text.RegularExpressions.Regex.Match(prompt,
            """(?:\A|\r?\n\r?\n)(?:<file source="PiLite" name="|<session-reference source="PiLite" title="|本地附件：@)""");
        return attachment.Success ? prompt[..attachment.Index] : prompt;
    }

    bool RecallInput(Key key)
    {
        if (key is not (Key.Up or Key.Down) || Keyboard.Modifiers != ModifierKeys.None || Input.IsReadOnly ||
            Input.SelectionLength != 0 || (key == Key.Down && inputHistory == null)) return false;
        // 在多行文本内部保留原生的光标移动，包括自动换行。
        if (Input.LineCount > 1 && Input.GetLineIndexFromCharacterIndex(Input.CaretIndex) !=
            (key == Key.Up ? 0 : Input.LineCount - 1)) return false;

        var history = inputHistory;
        if (history == null)
        {
            // 当前气泡和未渲染的历史页合起来才是完整对话。翻页时沿用快照，避免重复。
            var prompts = historyBuffer.Where(m => m.Kind == "user").Select(m => OriginalInput(m.Text))
                .Concat(Messages.Children.OfType<Border>().Select(b => b.Tag).OfType<SentInput>().Select(m => m.Text))
                .Where(text => !string.IsNullOrWhiteSpace(text)).ToArray();
            if (prompts.Length == 0) return false;
            history = new(prompts, Input.Text, Input.CaretIndex, prompts.Length);
        }
        int index = history.Index + (key == Key.Up ? -1 : 1);
        if (index < 0) return true;
        bool restore = index == history.Messages.Length;
        DismissSuggestions();
        inserting = true;
        try
        {
            Input.Text = restore ? history.Draft : history.Messages[index];
            Input.CaretIndex = restore ? history.Caret : Input.Text.Length;
            inputHistory = restore ? null : history with { Index = index };
        }
        finally { inserting = false; }
        return true;
    }

    void InputKey(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control ||
             e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift) && PasteClipboard())
        {
            e.Handled = true;
            return;
        }
        if (SuggestionKey(e.Key) || RecallInput(e.Key)) { e.Handled = true; return; }
        if (e.Key != Key.Enter || Keyboard.Modifiers != (state.CtrlEnter ? ModifierKeys.Control : ModifierKeys.None)) return;
        e.Handled = true;
        Submit(sender, e);
    }

    // 补全可能已在连接 Pi。等待同一次连接，期间编辑过的草稿留给用户再次确认。
    async Task<bool> ConnectForInput(bool reload = false)
    {
        var session = active;
        var draft = Input.Text;
        var attachments = Attachments();
        sending = true;
        Changed();
        try
        {
            if (reload)
            {
                if (connecting) await Connect();
                Disconnect();
            }
            return await Connect() && active == session && Input.Text == draft && Attachments().SequenceEqual(attachments);
        }
        finally { sending = false; UpdateControls(); }
    }

    static void ValidatePictures(PiAgent? client, string? model, string[] pictures)
    {
        if (pictures.Length == 0) return;
        if (client?.Models.Any(m => m.Id == model && !m.SupportsImages) == true)
            throw new InvalidOperationException(UiLanguage.T("当前模型不支持图片，请切换模型。"));
        if (pictures.Sum(path => new FileInfo(path).Length) > ImageLimit)
            throw new InvalidOperationException(UiLanguage.T("每次发送的图片合计不能超过 20 MB。"));
    }

    async void Submit(object sender, RoutedEventArgs e)
    {
        if (!CanSubmit) return;
        if (active == null)
        {
            if (!state.HasProviders) { ShowSettings(Model, e); return; }
            if (!StartWorkspace()) return;
        }
        DismissSuggestions();
        if (await RunCommand()) return;
        if (!state.HasProviders) { ShowSettings(Model, e); return; }
        if (active == null) return;
        var session = active;
        string draft = Input.Text, text = draft.Trim();
        var attachments = Attachments();
        var pictures = attachments.Where(a => a.Image).Select(a => a.Path).ToArray();
        var quotes = attachments.Where(a => !a.Image).Select(a => a.Prompt);
        var prompt = string.Join("\n\n", quotes.Prepend(text)).Trim();
        bool steer = busy;
        var welcome = Welcome.Visibility;
        var previous = turn;
        (Border Bubble, StackPanel? Footer)? pending = null;
        bool chooseModel = false;
        try
        {
            var ready = connecting || reconnect && !steer ? null : agent;
            ValidatePictures(ready, session.Model, pictures);
            if (steer && state.QueueWhileBusy)
            {
                Enqueue(session, text, prompt, attachments);
                Input.Clear();
                Pictures.Children.Clear();
                return;
            }
            // 同一帧移交草稿和气泡。确认接收前保留原文和临时截图，失败时只撤回本条。
            Input.IsReadOnly = sending = follow = true;
            var connection = Connect();
            string display = SessionFiles.CompactQuotes(prompt);
            pending = AddUser(display, pictures: pictures);
            pending.Value.Bubble.Tag = new SentInput(text);
            Input.Clear();
            Pictures.Children.Clear();
            if (!connection.IsCompleted) UpdateControls();
            if (!await connection || agent == null || active != session) return;
            if (session.Model == null || !EnabledModels.Contains(session.Model)) { chooseModel = true; return; }
            var client = agent;
            if (client != ready) ValidatePictures(client, session.Model, pictures);
            busy = true;
            session.Compaction = null;
            UpdateControls();
            Notify(UiLanguage.T(steer ? "正在补充指令…" : "正在处理…"));
            await client.SendAsync(prompt, session.Model, session.Effort, pictures, steer);
            pending = null;
            foreach (var attachment in attachments) DeleteScreenshot(attachment);
            if (client != agent) return;
            if (!state.Sessions.Remove(active) && active.Title == "新任务")
            {
                active.Title = SessionFiles.MessageTitle(text.Length > 0 ? text : display);
            }
            active.UpdatedAt = DateTime.UtcNow;
            active.Unread = active.CompletedUnread = false;
            active.ArchivedAt = null;
            archiveRoot = null;
            state.Sessions.Insert(0, active);
            UpdateHeading();
            RebuildList();
            SaveState();
        }
        catch (Exception ex)
        {
            if (active != session) return;
            if (!steer) { busy = false; ClearTools(); }
            Notify(ex.Message, true);
        }
        finally
        {
            if (pending is { } item && active == session)
            {
                Messages.Children.Remove(item.Bubble);
                if (item.Footer != null) Messages.Children.Remove(item.Footer);
                turn = previous;
                if (Messages.Children.Count == 0) Welcome.Visibility = welcome;
                Input.Text = draft;
                Input.CaretIndex = draft.Length;
                foreach (var attachment in attachments) AddAttachment(attachment);
            }
            Input.IsReadOnly = sending = false;
            UpdateControls();
            if (chooseModel) SelectModel(Model, e);
            else Input.Focus();
        }
    }

    async void Interrupt(object sender, RoutedEventArgs e)
    {
        if (!busy || agent == null || active == null) return;
        var client = agent;
        var session = active;
        if (!stopping.Add(client)) return;
        Changed();
        ClearTools();
        Notify(UiLanguage.T("正在停止…"));
        try { await client.StopAsync(); }
        catch (Exception ex)
        {
            if (client != agent) { ReceiveBackground(session, client, "error", ex.Message, null); return; }
            Disconnect();
            UpdateControls();
            Notify(ex.Message, true);
        }
        finally
        {
            stopping.Remove(client);
            if (client == agent) Changed();
        }
    }

    void ShowCompaction()
    {
        var notice = active?.Compaction;
        CompactBanner.Visibility = notice == null ? Visibility.Collapsed : Visibility.Visible;
        if (notice == null) return;
        CompactMessage.Text = notice.Text.ReplaceLineEndings(" ");
        CompactMessage.ToolTip = notice.Text;
        CompactMessage.Foreground = notice.Error ? Theme.Danger : notice.Success ? Theme.Success : Theme.Muted;
        CompactBanner.Background = notice.Error ? Theme.DangerBg : notice.Success ? Theme.SuccessBg : Theme.Paper;
    }

    void DismissCompaction(object sender, RoutedEventArgs e)
    {
        if (active != null) active.Compaction = null;
        ShowCompaction();
    }

    async void Compress(object sender, RoutedEventArgs e)
    {
        var session = active;
        DismissCompaction(sender, e);
        if (await Connect() && active == session) await CompactContext();
    }

    async Task CompactContext(string? command = null)
    {
        if (agent == null || active == null || busy) return;
        if (active.Model == null || !EnabledModels.Contains(active.Model)) { SelectModel(Model, new()); return; }
        if (command != null) Input.Clear();
        var client = agent;
        var session = active;
        session.Compaction = null;
        busy = session.Compacting = true;
        Notify(UiLanguage.T("正在压缩上下文…"));
        UpdateControls();
        try
        {
            var result = await client.CompactAsync(session.Model, string.IsNullOrEmpty(command) ? null : command);
            session.Compaction = CompactionNotice.Completed(result);
        }
        catch (Exception ex)
        {
            session.Compaction = CompactionNotice.Failed(ex is OperationCanceledException ? "Compaction cancelled" : ex.Message);
        }
        session.Compacting = false;
        // 压缩不是一轮模型回复，不触发回复提醒，也不刷新文件树。
        if (client == agent && active == session)
        {
            busy = false;
            Notify("");
            UpdateControls();
            _ = RefreshUsage();
        }
        else if (background.TryGetValue(session, out var chat) && chat.Client == client)
        {
            background.Remove(session);
            client.Dispose();
            RefreshSessionIndicators();
        }
    }

    void SelectEffort(object sender, RoutedEventArgs e)
    {
        if (active == null) return;
        string[] values = ["off", "minimal", "low", "medium", "high", "xhigh", "max"];
        Menu(Effort, values, active.Effort, value => { active.Effort = value; UpdateControls(); });
    }

    void SelectApproval(object sender, RoutedEventArgs e)
    {
        var session = active;
        if (session?.IsArchive == true) return;
        var menu = new ContextMenu { PlacementTarget = Approval, Placement = PlacementMode.Top, Width = 310 };
        void Add(string mode, string title, string detail)
        {
            var labels = new StackPanel();
            var name = new TextBlock { Text = UiLanguage.T(title), FontWeight = FontWeights.Medium, FontSize = 13 };
            if (mode == "full") name.Foreground = Theme.Warning;
            labels.Children.Add(name);
            labels.Children.Add(new TextBlock { Text = UiLanguage.T(detail), TextWrapping = TextWrapping.Wrap,
                MaxWidth = 252, Margin = new(0,2,0,0), Foreground = Theme.Muted, FontSize = 11 });
            var item = new MenuItem { Header = labels, IsChecked = SelectedApproval == mode };
            System.Windows.Automation.AutomationProperties.SetName(item, UiLanguage.T(title));
            item.Click += (_, _) =>
            {
                if (active != session || busy || sending || connecting || SelectedApproval == mode) return;
                if (mode == "full" && !Dialog.Confirm(UiLanguage.T("此对话中的工具将不再请求批准，命令可访问项目外文件和网络。重新打开此对话时仍然生效。仅在信任此任务时开启。"), "完全访问")) return;
                if (session == null) pendingApproval = mode;
                else
                {
                    session.Approval = mode;
                    Disconnect();
                    if (state.Sessions.Contains(session)) SaveState();
                }
                UpdateControls();
            };
            menu.Items.Add(item);
        }
        Add("ask", "请求批准", "每次调用工具前询问");
        Add("auto", "帮我批准", "自动批准项目内常规读取和常用 Git 查询，其余询问");
        Add("full", "完全访问", "所有工具免审批，包括执行命令和写入文件");
        menu.IsOpen = true;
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
