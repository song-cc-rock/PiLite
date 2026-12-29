using System.Windows;

namespace PiLite;

public partial class MainWindow
{
    async Task<bool> RunCommand()
    {
        var text = Input.Text.Trim();
        if (active == null || !text.StartsWith('/')) return false;
        var parts = text[1..].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !Builtins.Any(c => c.Name == parts[0])) return false;
        var command = parts[0];
        var argument = parts.Length > 1 ? parts[1].Trim() : "";
        if (Pictures.Children.Count != 0 || busy && command is not ("session" or "copy"))
        {
            Notify(UiLanguage.T(busy ? "请等待当前任务结束，或先停止任务。" :
                Attachments().Any(a => a.Quote != null) ? "内置命令不支持会话引用。" : "内置命令不支持附件。"), true);
            return true;
        }
        if (command is "clone" or "side" or "compact" && !state.Sessions.Contains(active))
        {
            Notify(UiLanguage.T("请先在当前对话中发送消息。"), true);
            return true;
        }
        if (command == "side" && active.IsSide)
        {
            Notify(UiLanguage.T("侧聊中不能再创建侧聊。"), true);
            return true;
        }
        if (command == "name" && argument.Length == 0)
        {
            argument = Dialog.Ask(UiLanguage.T("设置会话显示名称"))?.Trim() ?? "";
            if (argument.Length == 0) return true;
        }

        if (!await ConnectForInput(command == "reload") || agent == null || active == null) return true;
        if (command == "compact")
        {
            await CompactContext(argument);
            return true;
        }
        var client = agent;
        var session = active;
        sending = true;
        UpdateControls();
        Input.Clear();
        try
        {
            switch (command)
            {
                case "session":
                    await RefreshUsage(true);
                    break;
                case "copy":
                    var answer = await client.LastAssistantTextAsync();
                    if (string.IsNullOrEmpty(answer)) throw new InvalidOperationException(UiLanguage.T("暂无可复制的回复。"));
                    Clipboard.SetText(answer);
                    Notify(UiLanguage.T("已复制"));
                    break;
                case "auto-compact":
                    await client.SetAutoCompactionAsync(!client.AutoCompaction);
                    state.AutoCompaction = client.AutoCompaction;
                    Notify(UiLanguage.T(client.AutoCompaction ? "自动压缩已开启" : "自动压缩已关闭"));
                    SaveState();
                    break;
                case "reload":
                    Notify(UiLanguage.T("已重新加载技能、提示词和工具。"));
                    break;
                case "name":
                    await client.SetSessionNameAsync(argument);
                    session.Title = argument.ReplaceLineEndings(" ");
                    UpdateHeading();
                    RebuildList();
                    SaveState();
                    break;
                case "clone" or "side":
                    var path = await client.CloneAsync();
                    if (agent != client || active != session) return true;
                    var copy = new Session { Root = session.Root, Id = path, Model = session.Model, Effort = session.Effort,
                        OutsideScope = session.OutsideScope, Independent = session.Independent, Approval = Session.NewApproval,
                        IsSide = command == "side", UpdatedAt = DateTime.UtcNow,
                        Title = UiLanguage.T(command == "side" ? "侧聊" : "副本") + " · " + session.Title };
                    state.Sessions.Insert(0, copy);
                    archiveRoot = null;
                    // 克隆会切换 Pi 进程中的活动分支，重新打开以使用新对话的默认审批权限。
                    Disconnect();
                    Select(copy.Root, copy, copy.IsSide ? argument : "");
                    break;
            }
        }
        catch (Exception ex)
        {
            if (client == agent && command is "clone" or "side") Disconnect();
            if (session == active && Input.Text == "") Input.Text = text;
            Notify(ex.Message, true);
        }
        finally
        {
            sending = false;
            UpdateControls();
        }
        return true;
    }
}
