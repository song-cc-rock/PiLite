using System.Text;
using System.Windows;

namespace PiLite;

public partial class MainWindow
{
    // 仅运行中的会话保留视图和进程。结束后仍从 Pi 的会话文件加载历史。
    sealed class BackgroundChat(PiAgent client, MainWindow window)
    {
        public readonly PiAgent Client = client;
        public readonly UIElement[] Messages = [.. window.Messages.Children.Cast<UIElement>()];
        public readonly Turn Turn = window.turn;
        public readonly Markdown.Streaming? Stream = window.streaming;
        public readonly List<(string Kind, string Text, string? Detail)> History = [.. window.historyBuffer];
        public readonly Dictionary<string, (string Name, string Input, long Start)> Tools = new(window.runningTools);
        public string Status = window.Status.Text;
        public bool Reconnect = window.reconnect;
        public readonly List<(string Kind, string Text, string? Detail)> Pending = [];
        public readonly StringBuilder Partial = new();
    }

    readonly Dictionary<Session, BackgroundChat> background = [];
    bool IsRunning(Session session) => session == active && busy || background.ContainsKey(session);

    void LeaveChat()
    {
        if (busy && agent != null && active != null)
        {
            streaming?.Flush();
            agent.PromptSource = $"{active.Root} · {active.Title}\n\n";
            background.Add(active, new(agent, this));
            agent = null;
            streaming = null;
        }
        Disconnect();
    }

    void ResumeChat(Session session)
    {
        if (!background.Remove(session, out var chat)) return;
        agent = chat.Client;
        agent.PromptSource = "";
        catalog = agent.Models;
        reconnect = chat.Reconnect || state.AutoCompaction is bool enabled && enabled != agent.AutoCompaction;
        busy = true;
        turn = chat.Turn;
        streaming = chat.Stream;
        foreach (var view in chat.Messages) Messages.Children.Add(view);
        historyBuffer.AddRange(chat.History);
        Notify(chat.Status);
        foreach (var tool in chat.Tools) runningTools.Add(tool.Key, tool.Value);
        if (runningTools.Count > 0) StartToolTimer();
        foreach (var item in chat.Pending) Receive(item.Kind, item.Text, item.Detail);
        if (chat.Partial.Length > 0) Receive("delta", chat.Partial.ToString(), null);
        _ = RefreshUsage();
    }

    void ReceiveBackground(Session session, PiAgent client, string kind, string text, string? detail)
    {
        if (!background.TryGetValue(session, out var chat) || chat.Client != client) return;
        switch (kind)
        {
            case "input": Remind(true); return;
            case "effort": session.Effort = text; return;
            case "status": chat.Status = text; return;
            case "toolStart": chat.Tools[text] = ToolInfo(detail!); return;
            case "toolEnd":
                if (chat.Tools.Remove(text) && chat.Tools.Count == 0) chat.Status = UiLanguage.T("等待模型响应…");
                return;
            // 完整回答已经包含增量。切回时只需补绘最后一段尚未结束的文本。
            case "delta": chat.Partial.Append(text); return;
            case "done" or "stopped" or "error" or "closed": break;
            default:
                if (kind == "assistant") chat.Partial.Clear();
                chat.Pending.Add((kind, text, detail));
                return;
        }

        if (kind == "done" && StartQueued(session, client)) return;
        background.Remove(session);
        client.Dispose();
        if (kind == "done") CompleteChat(session);
        else if (kind is "error" or "closed")
        {
            session.BackgroundError = text;
            session.Unread = true;
            SaveState();
        }
        RefreshSessionIndicators();
        if (active?.Root == session.Root) _ = Tree.RefreshAsync();
    }

    bool ViewingChat => IsVisible && IsActive && WindowState != WindowState.Minimized && !expanded && Overlay.Child == null;

    void CompleteChat(Session session)
    {
        if (session != active || !ViewingChat)
        {
            session.Unread = false;
            session.CompletedUnread = true;
            session.UpdatedAt = DateTime.UtcNow;
            SaveState();
        }
        Remind(false);
    }

    void ReadCompletion()
    {
        if (active?.CompletedUnread != true || !ViewingChat) return;
        active.CompletedUnread = false;
        RefreshSessionIndicators();
        SaveState();
    }
}
