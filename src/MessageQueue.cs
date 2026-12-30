using System.Windows;
using System.Windows.Controls;

namespace PiLite;

public partial class MainWindow
{
    sealed record QueuedMessage(string Label, string Prompt, Attachment[] Files)
    {
        public void Release()
        {
            foreach (var file in Files) DeleteScreenshot(file);
        }
    }

    readonly Dictionary<Session, List<QueuedMessage>> queues = [];
    readonly HashSet<PiAgent> dispatching = [], stopping = [];

    void Enqueue(Session session, string text, string prompt, Attachment[] files)
    {
        if (!queues.TryGetValue(session, out var queue)) queues[session] = queue = [];
        var label = string.Join(" · ", files.Select(f => f.Label).Prepend(text).Where(s => s.Length > 0));
        queue.Add(new(label, prompt, files));
        ShowQueue();
    }

    void ClearQueue(Session session)
    {
        if (queues.Remove(session, out var queue))
            foreach (var item in queue) item.Release();
    }

    void ShowQueue()
    {
        QueueRows.Children.Clear();
        QueueCard.Visibility = Visibility.Collapsed;
        if (active is not { IsArchive: false } session || !queues.TryGetValue(session, out var queue)) return;
        QueueCard.Visibility = Visibility.Visible;
        QueueLabel.Text = string.Format(UiLanguage.T(busy ? "排队中 · {0}" : "已暂停 · {0}"), queue.Count);
        ResumeQueue.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        ResumeQueue.IsEnabled = !connecting && !sending;
        foreach (var item in queue)
        {
            var row = new DockPanel();
            var remove = new Button { Content = new Icon { Kind = "close", Width = 12, Height = 12 },
                Width = 24, Height = 24, ToolTip = UiLanguage.T("移除") };
            remove.Click += (_, _) =>
            {
                queue.Remove(item);
                item.Release();
                if (queue.Count == 0) queues.Remove(session);
                ShowQueue();
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = item.Label.ReplaceLineEndings(" "), ToolTip = item.Label,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) });
            QueueRows.Children.Add(row);
        }
    }

    async void ResumeQueued(object sender, RoutedEventArgs e)
    {
        var session = active;
        if (session == null || busy || sending || connecting || !await Connect() || session != active || busy || agent == null) return;
        StartQueued(session, agent);
    }

    // 只从 agent_settled 对应的 done（或用户恢复操作）启动一条新 prompt，不使用 Pi 内部的 followUp 队列。
    bool StartQueued(Session session, PiAgent client)
    {
        if (stopping.Contains(client) || !queues.TryGetValue(session, out var queue) || session.Model == null) return false;
        var item = queue[0];
        queue.RemoveAt(0);
        if (queue.Count == 0) queues.Remove(session);
        dispatching.Add(client);
        if (client == agent)
        {
            busy = follow = true;
            Notify(UiLanguage.T("正在处理…"));
            UpdateControls();
        }
        else if (background.TryGetValue(session, out var chat)) chat.Status = UiLanguage.T("正在处理…");
        _ = SendQueued(session, client, item, session.Model);
        return true;
    }

    async Task SendQueued(Session session, PiAgent client, QueuedMessage item, string model)
    {
        try
        {
            var images = item.Files.Where(a => a.Image).Select(a => a.Path).ToArray();
            if (!client.Models.Any(m => m.Id == model) || !session.OutsideScope && state.Disabled.Contains(model))
                throw new InvalidOperationException(UiLanguage.T("原模型不可用，请重新选择模型。"));
            ValidatePictures(client, model, images);
            await client.SendAsync(item.Prompt, model, session.Effort, images, steer: false, showUser: true);
            item.Release();
        }
        catch (Exception ex)
        {
            if (client != agent && (!background.TryGetValue(session, out var chat) || chat.Client != client))
            {
                item.Release();
                return;
            }
            if (!queues.TryGetValue(session, out var queue)) queues[session] = queue = [];
            queue.Insert(0, item);
            client.Received?.Invoke("error", ex.Message, null);
        }
        finally
        {
            dispatching.Remove(client);
            if (client == agent) Changed();
        }
    }
}
