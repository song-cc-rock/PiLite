using System.Text.Json;

namespace PiLite;

public partial class MainWindow
{
    async Task ShowArchive(Session session)
    {
        try
        {
            var messages = await Task.Run(() => ReadArchive(session.Id).ToList());
            if (active != session || Messages.Children.Count > 0) return;
            historyBuffer.AddRange(messages);
            LoadPrevious();
            if (messages.Count == 0) Notify(UiLanguage.T("未找到旧版对话内容。"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (active == session) Notify(UiLanguage.T("未找到旧版对话内容。"), true);
        }
    }

    // 仅按旧索引中的会话 ID 读取已展示的事件，不恢复线程或加载指令、凭据和推理原文。
    internal static IEnumerable<(string Kind, string Text, string? Detail)> ReadArchive(string? id)
    {
        if (!Guid.TryParseExact(id, "D", out var guid)) yield break;
        string home = Environment.GetEnvironmentVariable("CODEX_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var file = new[] { "sessions", "archived_sessions" }.Select(folder => Path.Combine(home, folder))
            .Where(Directory.Exists).SelectMany(dir => Directory.EnumerateFiles(dir, $"*-{guid:D}.jsonl", options)).FirstOrDefault();
        if (file == null) yield break;
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line)
        {
            if (!line.Contains("\"event_msg\"")) continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.GetProperty("type").GetString() != "event_msg" || !root.TryGetProperty("payload", out var payload)) continue;
            var kind = payload.GetProperty("type").GetString();
            if (kind is "user_message" or "agent_message" && payload.TryGetProperty("message", out var message))
                yield return (kind == "user_message" ? "user" : "assistant", message.ToString(), null);
            if (kind != "item_completed" || !payload.TryGetProperty("item", out var item)) continue;
            var type = item.GetProperty("type").GetString();
            if (type == "CommandExecution" && item.TryGetProperty("command", out var command))
                yield return ("tool", UiLanguage.T("命令记录"), command.ToString());
            if (type is not ("UserMessage" or "AgentMessage") || !item.TryGetProperty("content", out var content)) continue;
            string text = string.Join('\n', content.EnumerateArray().Select(part =>
                part.TryGetProperty("text", out var value) ? value.GetString() : "［图片］"));
            yield return (type == "UserMessage" ? "user" : "assistant", text, null);
        }
    }
}
