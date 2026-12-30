using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PiLite;

internal sealed record ModelCatalog(ModelInfo[] Available, ModelInfo[] Builtins, Dictionary<string, string> Auth,
    string[]? Reserved = null, bool Offline = false, bool ImportFailed = false);

internal sealed class PiAgent : Agent
{
    readonly Dictionary<string, string> tools = [];
    string processRoot = "";
    volatile bool approved, running;
    int stopVersion;
    string? currentModel, currentEffort, lastError;

    static string ModelId(JsonElement model) => $"{Field(model, "provider")}/{Field(model, "id")}";

    internal ModelInfo[] Models { get; private set; } = [];
    internal bool AutoCompaction { get; private set; }
    internal string? RefreshProvider { get; init; }

    internal async Task<ModelCatalog> CatalogAsync()
    {
        var query = JsonSerializer.Serialize(new object[] {
            ModelPanel.PresetIds, Options.Providers.Select(p => new[] { p.Id, p.Api }), Options.ImportPi, RefreshProvider ?? ""
        });
        var start = new ProcessStartInfo(Node)
        {
            WorkingDirectory = Runtime, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8, Environment = { ["PILITE_CATALOG"] = Preferences.CatalogPath },
            ArgumentList = { "catalog.mjs", query }
        };
        start.Environment.Remove("PILITE_SYNC_KEY");
        if (RefreshProvider == null) start.Environment["PI_OFFLINE"] = "1";
        else
        {
            ConfigureProxy(start, Options, true);
            if (Options.Providers.Find(p => p.Id == RefreshProvider && p.Api == "api_key") is { ProtectedKey: { } key } provider)
                start.Environment["PILITE_SYNC_KEY"] = provider.Decrypt(key);
        }
        return await ReadResult<ModelCatalog>(start);
    }

    internal static async Task<T> ReadResult<T>(ProcessStartInfo start)
    {
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        catch (TimeoutException) { process.Kill(true); throw new TimeoutException("读取 Pi 数据超时。"); }
        if (process.ExitCode != 0) throw new InvalidOperationException("无法读取 Pi 模型，请检查本机 Pi 配置。");
        return JsonSerializer.Deserialize<T>(await output)!;
    }

    public override async Task OpenAsync(string cwd, string? sessionId, bool replay)
    {
        if (sessionId != null && (!Path.IsPathFullyQualified(sessionId) || !sessionId.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Pi 会话必须是本地会话文件的完整路径。");
        if (sessionId != null && (!File.Exists(sessionId) || new FileInfo(sessionId).Length == 0))
            throw new IOException(UiLanguage.T("会话文件缺失或为空，无法恢复。"));
        var enabled = Options.EnabledTools.Where(name => name is "read" or "bash" or "edit" or "write" or "grep" or "find" or "ls" or "web_search" or "web_fetch")
            .Select(name => name == "bash" && Options.UsePowerShell ? "powershell" : name).Distinct().ToArray();
        var args = new List<string>();
        if (enabled.Length == 0) args.Add("--no-tools");
        else args.AddRange(["--tools", string.Join(',', enabled)]);
        if (Options.CacheMiss) args.Add("--cache-miss");
        if (sessionId != null) args.AddRange(["--session", sessionId]);
        processRoot = cwd;
        Start(cwd, [.. args]);
        Emit("session", await ReadSessionAsync());
        var models = (await RequestAsync("get_available_models")).GetProperty("models");
        Models = ModelInfo.ForDisplay(models.EnumerateArray()
            .Where(m => Options.ImportPi || Options.Providers.Any(p => p.Id == Field(m, "provider")))
            .Select(m => new ModelInfo(ModelId(m), Field(m, "name") ?? Field(m, "id")!, null)
            {
                SupportsImages = !m.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Array ||
                    input.EnumerateArray().Any(i => i.ValueEquals("image"))
            }),
            Options.Providers.Where(p => p.Custom).Select(p => p.Id));
        if (Models.Any(m => m.Id == currentModel) && currentModel != null) Emit("model", currentModel, currentEffort);
        // 切换审批模式等操作只重连 Agent，已有消息无需再传输整份历史。
        if (sessionId == null || !replay) return;

        // get_messages 会省略压缩前的历史，只沿当前分支回溯，避免混入已放弃的分支。
        var history = await RequestAsync("get_entries");
        var leaf = Field(history, "leafId");
        var branch = new Stack<JsonElement>();
        foreach (var entry in history.GetProperty("entries").EnumerateArray().Reverse())
        {
            if (leaf == null) break;
            if (Field(entry, "id") != leaf) continue;
            if (entry.TryGetProperty("message", out var message)) branch.Push(message);
            leaf = Field(entry, "parentId");
        }
        foreach (var message in branch) ShowMessage(message, true, Emit);
        tools.Clear();
    }

    // 启动 Pi 前在后台一次收集当前分支，避免逐条调度到界面线程。
    internal List<(string Kind, string Text, string? Detail)> ReadHistory(Session session)
    {
        var items = new List<(string, string, string?)>();
        Action<string, string, string?> collect = (kind, text, detail) => items.Add((kind, text, detail));
        try
        {
            var rows = SessionFiles.Branch(session, false).Rows;
            while (rows.TryPop(out var line))
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("message", out var message))
                    ShowMessage(message, true, collect);
            }
            return items;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // 旧格式或不完整记录交给 Pi 恢复，不能混用半份历史。
            return [];
        }
        finally { tools.Clear(); }
    }

    async Task<string> ReadSessionAsync()
    {
        var state = await RequestAsync("get_state");
        // Pi 会跳过加载失败的扩展，打开或克隆后都必须确认新运行时的审批已启用。
        if (!approved) throw new InvalidOperationException("Pi 工具审批扩展未加载，已阻止运行。");
        string steering = Options.SteerAll ? "all" : "one-at-a-time", follow = Options.FollowAll ? "all" : "one-at-a-time";
        if (Field(state, "steeringMode") != steering) await RequestAsync("set_steering_mode", new { mode = steering });
        if (Field(state, "followUpMode") != follow) await RequestAsync("set_follow_up_mode", new { mode = follow });
        AutoCompaction = state.GetProperty("autoCompactionEnabled").GetBoolean();
        currentModel = state.TryGetProperty("model", out var model) ? ModelId(model) : null;
        currentEffort = Field(state, "thinkingLevel");
        return state.GetProperty("sessionFile").GetString()!;
    }

    internal async Task<(string Name, string Description, string Source)[]> CommandsAsync() =>
        (await RequestAsync("get_commands")).GetProperty("commands").EnumerateArray()
            .Select(c => (Field(c, "name")!, Field(c, "description") ?? "", Field(c, "source")!)).ToArray();

    internal async Task SetAutoCompactionAsync(bool enabled)
    {
        await RequestAsync("set_auto_compaction", new { enabled });
        AutoCompaction = enabled;
    }

    internal async Task<string> CloneAsync()
    {
        var enabled = AutoCompaction;
        approved = false;
        var result = await RequestAsync("clone");
        if (result.GetProperty("cancelled").GetBoolean()) throw new OperationCanceledException("已取消复制会话。");
        var path = await ReadSessionAsync();
        if (enabled != AutoCompaction) await SetAutoCompactionAsync(enabled);
        return path;
    }

    internal async Task<string?> LastAssistantTextAsync() => Field(await RequestAsync("get_last_assistant_text"), "text");
    internal Task SetSessionNameAsync(string name) => RequestAsync("set_session_name", new { name });
    internal Task<JsonElement> SessionStatsAsync() => RequestAsync("get_session_stats");

    async Task SelectModelAsync(string model)
    {
        if (!approved) throw new InvalidOperationException("Pi 工具审批未启用。");
        if (model != currentModel)
        {
            int slash = model.IndexOf('/');
            if (slash <= 0 || slash == model.Length - 1) throw new ArgumentException("请选择有效的 Pi 模型。");
            await RequestAsync("set_model", new { provider = model[..slash], modelId = model[(slash + 1)..] });
            currentModel = model;
            currentEffort = null;
        }
    }

    internal static string? ImageMime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png",
        ".gif" => "image/gif", ".webp" => "image/webp", _ => null
    };

    // 本地排队的消息没有预先绘制气泡，收到 Pi 的 user 事件后再显示。
    volatile bool showNextUser;

    public override async Task SendAsync(string text, string model, string? effort, string[] images, bool steer, bool showUser = false)
    {
        var version = Volatile.Read(ref stopVersion);
        if (!running) await SelectModelAsync(model);
        CheckStopped(version);
        if (!running && !string.IsNullOrEmpty(effort) && effort != currentEffort)
        {
            await RequestAsync("set_thinking_level", new { level = effort });
            CheckStopped(version);
        }

        var attachments = new List<object>();
        foreach (var path in images)
        {
            attachments.Add(new { type = "image", mimeType = ImageMime(path), data = await File.ReadAllBytesAsync(path) });
            CheckStopped(version);
        }
        if (!steer) showNextUser = showUser;
        var result = await RequestAsync("prompt", new
        {
            message = text, images = attachments, streamingBehavior = steer ? "steer" : "followUp"
        }, 300);
        if (Field(result, "disposition") == "handled" && !running) Emit("done");
    }

    void CheckStopped(int version)
    {
        if (version != Volatile.Read(ref stopVersion)) throw new OperationCanceledException("已停止。");
    }

    public override async Task StopAsync()
    {
        // 同时取消仍在准备模型或图片、尚未进入 Pi 队列的请求。
        Interlocked.Increment(ref stopVersion);
        // 单独 abort 会继续执行已排队的消息。
        await RequestAsync("clear_queue");
        await RequestAsync("abort");
    }

    volatile bool compactionAborted;

    public override async Task<JsonElement> CompactAsync(string model, string? instructions = null)
    {
        var version = Volatile.Read(ref stopVersion);
        await SelectModelAsync(model);
        CheckStopped(version);
        compactionAborted = false;
        try { return await RequestAsync("compact", new { customInstructions = instructions }, timeoutSeconds: 600); }
        catch (InvalidOperationException) when (compactionAborted) { throw new OperationCanceledException(); }
    }

    protected override async Task OnEventAsync(JsonElement message)
    {
        switch (Field(message, "type"))
        {
            case "extension_ui_request":
                await AnswerAsync(message);
                break;
            case "agent_start":
                running = true;
                Emit("status", "正在处理…");
                break;
            case "turn_start":
                lastError = null;
                break;
            case "message_update":
                var update = message.GetProperty("assistantMessageEvent");
                if (Field(update, "type") == "text_delta") Emit("delta", Field(update, "delta")!);
                else if (Field(update, "type") == "thinking_start") Emit("status", "正在思考…");
                break;
            case "message_end":
                ShowMessage(message.GetProperty("message"), false, Emit);
                break;
            case "tool_execution_start":
                var id = Field(message, "toolCallId")!;
                tools[id] = ToolInput(message.GetProperty("args"));
                Emit("toolStart", id, Field(message, "toolName") + "\n" + tools[id]);
                break;
            case "tool_execution_update" when Field(message, "toolName") == "Agent":
                var job = Field(message, "toolCallId")!;
                if (tools.TryGetValue(job, out var task) && message.GetProperty("partialResult").TryGetProperty("details", out var progress))
                {
                    var status = UiLanguage.T(Field(progress, "status") ?? "");
                    var trace = string.Join('\n', progress.GetProperty("trace").EnumerateArray().Select(t => t.GetString()));
                    Emit("toolStart", job, $"Agent\n{status} · {Field(progress, "tokens")} tokens · {task.ReplaceLineEndings(" ")}\n{trace}");
                }
                break;
            case "tool_execution_end":
                // 并行工具分别结束，toolResult 要等整批执行完才按调用顺序送达。
                Emit("toolEnd", Field(message, "toolCallId")!);
                break;
            case "queue_update":
                var count = message.GetProperty("steering").GetArrayLength() + message.GetProperty("followUp").GetArrayLength();
                if (count > 0) Emit("status", $"已排队 {count} 条消息");
                break;
            case "compaction_start":
                if (Field(message, "reason") != "manual") Emit("status", UiLanguage.T("正在压缩上下文…"));
                break;
            case "compaction_end":
                // 手动压缩以 RPC 结果为准，不让事件和请求完成通知互相覆盖。
                if (Field(message, "reason") == "manual")
                    compactionAborted = message.TryGetProperty("aborted", out var cancelled) && cancelled.ValueKind == JsonValueKind.True;
                else Emit("status", message.TryGetProperty("result", out var summary) && summary.ValueKind == JsonValueKind.Object
                        ? CompactionNotice.Completed(summary).Text
                        : CompactionNotice.Failed(Field(message, "errorMessage") ?? "Compaction cancelled").Text);
                if (Options.CompactionCost && message.TryGetProperty("result", out var result) &&
                    result.ValueKind == JsonValueKind.Object && result.TryGetProperty("usage", out var usage) &&
                    usage.TryGetProperty("cost", out var cost) && cost.TryGetProperty("total", out var total) && total.GetDouble() > 0)
                    Emit("hint", "compactionCost", $"本次压缩估算费用 ${total.GetDouble():F4}");
                break;
            case "entry_appended" when Options.CacheWarm:
                var entry = message.GetProperty("entry");
                if (Field(entry, "type") == "usage" && Field(entry, "kind") == "cache_warm")
                    Emit("hint", "cacheWarm", "已预热上下文缓存。");
                break;
            case "thinking_level_changed":
                currentEffort = Field(message, "level");
                // 切换模型时该事件可能早于 set_model 的响应，不能把旧模型写回界面。
                Emit("effort", currentEffort ?? "");
                break;
            case "auto_retry_start":
                Emit("status", $"正在重试 {Field(message, "attempt")}/{Field(message, "maxAttempts")}…");
                break;
            // agent_end 后仍可自动重试、压缩或继续处理队列。
            case "agent_settled":
                showNextUser = false;
                running = false;
                tools.Clear();
                if (message.TryGetProperty("aborted", out var aborted) && aborted.GetBoolean()) Emit("stopped");
                else if (lastError != null) Emit("error", "Pi 执行失败。 " + lastError);
                else Emit("done");
                break;
        }
    }

    internal Task StopSubagent(string id) => WriteAsync(new { type = "extension_ui_response", id = "pilite-stop:" + id });

    string ToolInput(JsonElement args) =>
        Field(args, "agent") is string role && Field(args, "task") is string task
            ? (Options.Subagents.For(processRoot).Roles.Find(r => r.Id == role)?.Label ?? role) + " · " + task :
        Field(args, "command") ?? Field(args, "path") ?? Field(args, "pattern") ?? Field(args, "query") ?? Field(args, "url") ?? "";

    void ShowReasoning(JsonElement message, JsonElement content, bool history, Action<string, string, string?> output)
    {
        // Pi 的 thinking 可能混有原始推理。只取供应商明确标记为公开摘要的部分。
        foreach (var block in content.EnumerateArray())
        {
            if (Field(block, "type") != "thinking" || block.TryGetProperty("redacted", out var hidden) && hidden.ValueKind == JsonValueKind.True ||
                Field(block, "thinkingSignature") is not { } signature || !signature.StartsWith('{')) continue;
            try
            {
                using var doc = JsonDocument.Parse(signature);
                if (Field(doc.RootElement, "type") != "reasoning" || !doc.RootElement.TryGetProperty("summary", out var parts) ||
                    parts.ValueKind != JsonValueKind.Array) continue;
                foreach (var part in parts.EnumerateArray())
                    if (Field(part, "type") == "summary_text" && Field(part, "text") is { Length: > 0 } summary)
                        output("thinking", summary, null);
            }
            catch (JsonException) { } // 其他供应商的签名可能不是 JSON。
        }
        if (history || !Options.DroppedReasoning || !message.TryGetProperty("diagnostics", out var diagnostics) ||
            diagnostics.ValueKind != JsonValueKind.Array) return;
        foreach (var diagnostic in diagnostics.EnumerateArray())
        {
            var dropped = Field(diagnostic, "type") switch
            {
                "anthropic_input_transformations" => "thinking_dropped", "openai_input_transformations" => "reasoning", _ => null
            };
            if (dropped == null || !diagnostic.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Object ||
                !details.TryGetProperty("transformations", out var items) || items.ValueKind != JsonValueKind.Array) continue;
            int count = items.EnumerateArray().Count(item => Field(item, "type") == dropped);
            if (count > 0) Emit("hint", "droppedReasoning", $"供应商未将 {count} 段历史推理传入模型。");
        }
    }

    void ShowMessage(JsonElement message, bool history, Action<string, string, string?> output)
    {
        var role = Field(message, "role");
        if (role is not ("assistant" or "user" or "toolResult")) return;
        var content = message.GetProperty("content");
        var text = content.ValueKind == JsonValueKind.String ? content.GetString()! :
            string.Join('\n', content.EnumerateArray().Select(part => Field(part, "type") switch
            {
                "text" => Field(part, "text"), "image" when role != "user" => "［图片］", _ => null
            }).OfType<string>());
        // 只传递界面所需字段，不转发原始消息、签名或工具内部数据。
        JsonElement? Value(string key) => message.TryGetProperty(key, out var value) ? value : null;
        var timestamp = Value("timestamp");
        var durationMs = Value("durationMs");
        if (role == "toolResult")
        {
            static string Limit(string value, int max) => value.Length > max ? value[..max] + "…" : value;
            tools.Remove(Field(message, "toolCallId")!, out var detail);
            var title = Field(message, "toolName") ?? "工具";
            if (title == "Agent" && Value("details") is { ValueKind: JsonValueKind.Object } info &&
                info.TryGetProperty("trace", out var trace) && trace.ValueKind == JsonValueKind.Array && trace.GetArrayLength() > 0)
                text += "\n\n" + string.Join('\n', trace.EnumerateArray().Select(t => t.ToString()));
            bool isError = message.GetProperty("isError").GetBoolean();
            output("meta", JsonSerializer.Serialize(new
            {
                role, history, timestamp, durationMs, isError, command = Limit(detail ?? "", 16384), output = Limit(text, 32768)
            }), null);
            output("tool", isError ? title + "（未完成）" : title, Limit(detail ?? "", 320));
            return;
        }
        output("meta", JsonSerializer.Serialize(new
        {
            role, history, timestamp, durationMs,
            provider = Field(message, "provider"), model = Field(message, "model"),
            usage = Value("usage"), toolCalls = content.ValueKind == JsonValueKind.Array ?
                content.EnumerateArray().Count(block => Field(block, "type") == "toolCall") : 0
        }), null);
        if (role == "user")
        {
            if (!history && !showNextUser) return;
            showNextUser = false;
            var images = content.ValueKind != JsonValueKind.Array ? "" : string.Join('\n', content.EnumerateArray()
                .Where(part => Field(part, "type") == "image").Select(part => Field(part, "data")).OfType<string>());
            if (text.Length > 0 || images.Length > 0) output(role, text, images);
            return;
        }
        if (role == "assistant" && content.ValueKind == JsonValueKind.Array) ShowReasoning(message, content, history, output);
        if (text.Length > 0) output(role, text, null);
        if (role != "assistant") return;
        if (history && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                if (Field(block, "type") == "toolCall")
                    tools[Field(block, "id")!] = ToolInput(block.GetProperty("arguments"));
        if (Field(message, "stopReason") != "error") return;
        var error = Field(message, "errorMessage") ?? "模型未返回结果";
        if (!history) lastError = error;
    }

    async Task AnswerAsync(JsonElement request)
    {
        const string type = "extension_ui_response";
        string id = Field(request, "id")!, title = Field(request, "title") ?? "Pi";
        switch (Field(request, "method"))
        {
            case "setStatus" when Field(request, "statusKey") == "pilite-approval":
                approved = Field(request, "statusText") == "ready";
                break;
            case "setStatus" when Options.CacheMiss && Field(request, "statusKey") == "pilite-cache-miss":
                Emit("hint", "cacheMiss", Field(request, "statusText"));
                break;
            case "confirm":
                var confirmed = await ApproveAsync($"{title}\n{Field(request, "message")}".Trim());
                await WriteAsync(new { type, id, confirmed });
                break;
            case "select" or "input" or "editor":
                var choices = request.TryGetProperty("options", out var options) ?
                    options.EnumerateArray().Select(x => x.GetString()!).ToArray() : null;
                var value = await AskAsync(title, choices);
                await WriteAsync(new { type, id, value, cancelled = value == null });
                break;
            case "notify":
                Emit("status", Field(request, "message") ?? "");
                break;
        }
    }
}
