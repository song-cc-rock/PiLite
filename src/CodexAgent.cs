using System.Text.Json;

namespace PiLite;

internal sealed class CodexAgent : Agent
{
    string threadId = "";
    volatile TaskCompletionSource<string>? turn;
    readonly Dictionary<string, string> pendingFiles = [];

    async Task InitializeAsync(string cwd)
    {
        Start(cwd, "app-server", "--listen", "stdio://");
        await RequestAsync("initialize", new { clientInfo = new { name = "pilite", title = "PiLite", version = typeof(CodexAgent).Assembly.GetName().Version!.ToString(3) } });
        await WriteAsync(new { method = "initialized" });
    }

    internal async Task<(bool Connected, ModelInfo[] Models)> CatalogAsync()
    {
        // 查询账号和模型无需加载当前项目，也不创建会话。
        await InitializeAsync(Path.GetTempPath());
        var account = await RequestAsync("account/read", new { refreshToken = false });
        return (account.GetProperty("account").ValueKind == JsonValueKind.Object, await ListModelsAsync());
    }

    async Task<ModelInfo[]> ListModelsAsync()
    {
        var models = new List<ModelInfo>();
        string? cursor = null;
        do
        {
            var page = await RequestAsync("model/list", new { cursor });
            foreach (var model in page.GetProperty("data").EnumerateArray())
            {
                var id = Field(model, "id") ?? model.GetProperty("model").GetString()!;
                models.Add(new ModelInfo(id, Field(model, "displayName") ?? id,
                    int.TryParse(Field(model, "contextWindow"), out var size) && size > 0 ? size : null));
            }
            cursor = Field(page, "nextCursor");
        } while (cursor != null);
        return models.ToArray();
    }

    public override async Task OpenAsync(string cwd, string? sessionId)
    {
        await InitializeAsync(cwd);
        // 让 Codex 沿用本机登录、模型供应商和沙箱设置。
        var config = ContextWindow is > 0 ? new { model_context_window = ContextWindow } : null;
        var opened = sessionId == null
            ? await RequestAsync("thread/start", new { cwd, config })
            : await RequestAsync("thread/resume", new { threadId = sessionId, cwd, excludeTurns = true, config });
        threadId = opened.GetProperty("thread").GetProperty("id").GetString()!;
        Emit("session", threadId);

        if (sessionId != null)
        {
            string? cursor = null;
            do
            {
                var page = await RequestAsync("thread/turns/list", new { threadId, cursor, sortDirection = "asc", itemsView = "full" });
                foreach (var saved in page.GetProperty("data").EnumerateArray())
                    foreach (var item in saved.GetProperty("items").EnumerateArray())
                        ShowItem(item, true);
                cursor = Field(page, "nextCursor");
            } while (cursor != null);
        }

        var models = await ListModelsAsync();
        Emit("models", string.Join('\n', models.Select(model => model.Id)));
        Emit("model", opened.GetProperty("model").GetString()!, Field(opened, "reasoningEffort"));
    }

    public override async Task SendAsync(string text, string? model, string? effort, string[] images, bool steer, bool followUp = false)
    {
        var input = new List<object>();
        if (text.Length > 0) input.Add(new { type = "text", text, text_elements = Array.Empty<object>() });
        foreach (var path in images) input.Add(new { type = "localImage", path });
        if (steer)
        {
            var active = turn ?? throw new InvalidOperationException("当前没有可以引导的任务。");
            var expectedTurnId = await active.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await RequestAsync("turn/steer", new { threadId, input, expectedTurnId });
            return;
        }
        await StartTurnAsync("turn/start", new { threadId, input, model, effort });
    }

    public override Task CompactAsync() => StartTurnAsync("thread/compact/start", new { threadId });

    // 压缩只返回空对象，两个入口均通过 turn/started 获取可中断的轮次。
    async Task StartTurnAsync(string method, object parameters)
    {
        var active = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        turn = active;
        try
        {
            var response = await RequestAsync(method, parameters);
            if (response.TryGetProperty("turn", out var started))
                active.TrySetResult(started.GetProperty("id").GetString()!);
        }
        catch
        {
            active.TrySetCanceled();
            if (turn == active) turn = null;
            throw;
        }
    }

    public override async Task StopAsync()
    {
        if (turn is not { } active) return;
        var turnId = await active.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (active == turn) await RequestAsync("turn/interrupt", new { threadId, turnId });
    }

    protected override async Task OnEventAsync(JsonElement message)
    {
        var method = Field(message, "method");
        message.TryGetProperty("params", out var p);
        if (message.TryGetProperty("id", out var id))
        {
            var result = await AnswerAsync(method, p);
            if (result == null)
                await WriteAsync(new { id, error = new { code = -32601, message = "PiLite 暂不支持此请求" } });
            else await WriteAsync(new { id, result });
            return;
        }
        if (Field(p, "threadId") != threadId) return;
        switch (method)
        {
            case "turn/started":
                turn?.TrySetResult(p.GetProperty("turn").GetProperty("id").GetString()!);
                Emit("status", "正在处理…");
                break;
            case "item/agentMessage/delta":
                Emit("delta", p.GetProperty("delta").GetString()!);
                break;
            case "item/started":
                var item = p.GetProperty("item");
                if (Field(item, "type") == "fileChange")
                    pendingFiles[Field(item, "id")!] = FileNames(item);
                if (Tool(item) is { } title) Emit("status", title + "…");
                break;
            case "item/mcpToolCall/progress":
                Emit("status", Field(p, "message") ?? "调用工具…");
                break;
            case "item/completed":
                ShowItem(p.GetProperty("item"), false);
                break;
            case "thread/settings/updated":
                var settings = p.GetProperty("threadSettings");
                Emit("model", settings.GetProperty("model").GetString()!, Field(settings, "effort"));
                break;
            case "error":
                Emit("status", Field(p.GetProperty("error"), "message") ?? "Codex 返回错误");
                break;
            case "turn/completed":
                turn = null;
                pendingFiles.Clear();
                var finished = p.GetProperty("turn");
                if (Field(finished, "status") == "failed")
                    Emit("error", "Codex 执行失败。 " + Field(finished.GetProperty("error"), "message"));
                else Emit(Field(finished, "status") == "interrupted" ? "stopped" : "done");
                break;
        }
    }

    static string FileNames(JsonElement item) =>
        string.Join("\n", item.GetProperty("changes").EnumerateArray().Select(change => Field(change, "path")));

    static string? Tool(JsonElement item) => Field(item, "type") switch
    {
        "commandExecution" => "执行命令",
        "fileChange" => "修改文件",
        "webSearch" => "搜索网页",
        "imageView" => "查看图片",
        "contextCompaction" => "压缩上下文",
        "mcpToolCall" or "dynamicToolCall" or "collabAgentToolCall" => Field(item, "tool"),
        _ => null
    };

    void ShowItem(JsonElement item, bool history)
    {
        var type = Field(item, "type");
        if (type == "userMessage" && history)
            Emit("user", string.Join("\n", item.GetProperty("content").EnumerateArray()
                .Select(part => Field(part, "text") ?? Field(part, "path") ?? "［附件］")));
        else if (type == "reasoning" && item.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.Array)
        {
            var text = string.Join("\n", summary.EnumerateArray().Select(s => s.GetString()));
            if (!string.IsNullOrWhiteSpace(text)) Emit("thinking", text);
        }
        else if (type is "agentMessage" or "plan")
            Emit("assistant", Field(item, "text") ?? "");
        else if (Tool(item) is { } title)
        {
            if (type == "fileChange") pendingFiles.Remove(Field(item, "id")!);
            var detail = type == "fileChange" ? FileNames(item) :
                Field(item, "command") ?? Field(item, "query") ?? Field(item, "path") ?? Field(item, "server");
            if (Field(item, "status") is "declined" or "failed") title += "（未完成）";
            Emit("tool", title, detail is { Length: > 320 } ? detail[..320] + "…" : detail);
        }
    }

    async Task<object?> AnswerAsync(string? method, JsonElement p)
    {
        var reason = Field(p, "reason");
        switch (method)
        {
            case "item/commandExecution/requestApproval":
            case "item/fileChange/requestApproval":
                string question;
                if (method == "item/commandExecution/requestApproval")
                    question = $"允许本次命令操作？\n{Field(p, "cwd")}\n{Field(p, "command")}\n{Field(p, "networkApprovalContext")}";
                else
                {
                    pendingFiles.TryGetValue(Field(p, "itemId")!, out var files);
                    question = $"允许修改文件？\n{files}";
                    if (Field(p, "grantRoot") is { } root) question += $"\n请求在本会话中允许写入目录 {root}";
                }
                return new { decision = await ApproveAsync($"{question}\n{reason}".Trim()) ? "accept" : "decline" };
            case "item/permissions/requestApproval":
                var permissions = p.GetProperty("permissions");
                var allow = await ApproveAsync($"允许本轮使用以下权限？\n{reason}\n{permissions}");
                return new { permissions = allow ? (object)permissions : new { }, scope = "turn" };
            case "item/tool/requestUserInput":
                var answers = new Dictionary<string, object>();
                foreach (var q in p.GetProperty("questions").EnumerateArray())
                {
                    var options = q.GetProperty("options");
                    var choices = options.ValueKind == JsonValueKind.Array
                        ? options.EnumerateArray().Select(o => Field(o, "label")!).ToArray() : null;
                    var answer = q.GetProperty("isSecret").GetBoolean() ? null :
                        await AskAsync(Field(q, "question")!, choices);
                    answers[Field(q, "id")!] = new { answers = answer == null ? Array.Empty<string>() : new[] { answer } };
                }
                return new { answers };
            case "mcpServer/elicitation/request":
                return new { action = "cancel", content = (object?)null, _meta = (object?)null };
            default:
                return null;
        }
    }
}
