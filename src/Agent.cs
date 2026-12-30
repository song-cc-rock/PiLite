using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace PiLite;

internal abstract class Agent : IDisposable
{
    internal static readonly string Runtime = Path.Combine(AppContext.BaseDirectory, "runtime");
    internal static string Node => Path.Combine(Runtime, "node.exe");
    public Action<string, string, string?>? Received;
    public Preferences Options = new();
    public string Approval { get; init; } = "ask";
    public abstract Task OpenAsync(string cwd, string? sessionId, bool replay);
    public abstract Task SendAsync(string text, string model, string? effort, string[] images, bool steer, bool showUser = false);
    public abstract Task StopAsync();
    public abstract Task<JsonElement> CompactAsync(string model, string? instructions = null);
    protected abstract Task OnEventAsync(JsonElement message);

    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> pending = [];
    readonly SemaphoreSlim writer = new(1);
    readonly Process process = new();
    int sequence;
    volatile bool disposed;

    protected static string? Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
        value.ValueKind != JsonValueKind.Null ? value.ToString() : null;

    protected void Start(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo(Node)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["PI_CODING_AGENT_SESSION_DIR"] = Preferences.SessionsPath;
        start.Environment["PILITE_APPROVAL"] = Approval;
        start.Environment["PILITE_PLUGIN_FILE"] = PluginStore.Index;
        var subagents = Options.Subagents.For(cwd);
        start.Environment.Remove("PILITE_SUBAGENTS");
        if (subagents.Enabled) start.Environment["PILITE_SUBAGENTS"] = subagents.Payload(Options.Disabled);
        // 长驻会话让 V8 优先节省内存，不硬性限制大上下文的堆大小。
        start.ArgumentList.Add("--optimize-for-size");
        start.ArgumentList.Add(Path.Combine(Runtime, "session.mjs"));
        start.ArgumentList.Add("--no-extensions");
        foreach (var flag in Skills.Arguments(cwd)) start.ArgumentList.Add(flag);
        start.Environment["PILITE_WINDOWS"] = JsonSerializer.Serialize(Options.Windows);
        start.Environment["PILITE_CATALOG"] = Preferences.CatalogPath;
        start.Environment["PILITE_IMPORT_PI"] = Options.ImportPi ? "1" : "0";
        start.Environment["PILITE_PROVIDER"] = JsonSerializer.Serialize(Options.Providers.Select((p, i) =>
        {
            var key = p.ProtectedKey == null ? "" : $"PILITE_API_KEY_{i}";
            if (p.ProtectedKey != null) start.Environment[key] = p.Decrypt(p.ProtectedKey);
            var headers = p.ProtectedHeaders == null ? null : p.Decrypt(p.ProtectedHeaders);
            return new { id = p.Id, name = p.Name, api = p.Api, baseUrl = p.Endpoint, key, headers, models = p.Models };
        }));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        ConfigureProxy(start, Options, true);
        lock (process)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            process.StartInfo = start;
            process.Start();
            process.BeginErrorReadLine();
            _ = ReadAsync();
        }
    }

    internal static void ConfigureProxy(ProcessStartInfo start, Preferences options, bool pi = false)
    {
        if (!options.SystemProxy) return;
        var target = new Uri("https://chatgpt.com");
        var proxy = options.ProxyUrl.Length == 0 ? HttpClient.DefaultProxy.GetProxy(target) : new Uri(options.ProxyUrl);
        if (proxy == null || proxy == target) return;
        start.Environment["HTTPS_PROXY"] = start.Environment["HTTP_PROXY"] = proxy.AbsoluteUri;
        start.Environment["NO_PROXY"] = "localhost,127.0.0.1,::1," + (start.Environment.TryGetValue("NO_PROXY", out var except) ? except : "");
        if (pi)
        {
            start.Environment["NODE_USE_ENV_PROXY"] = "1";
            if (options.ProxyUrl.Length > 0) start.Environment["PILITE_PROXY"] = proxy.AbsoluteUri;
        }
    }

    // 按 RPC 行分帧，避免把整份历史转成 UTF-16，也避免每次收到分片都重新解析未完成的大字段。
    static async IAsyncEnumerable<JsonElement> ReadMessages(Stream stream)
    {
        byte[] buffer = new byte[16 * 1024];
        using var pendingLine = new MemoryStream();
        int count;
        while ((count = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            int start = 0;
            while (start < count)
            {
                int end = Array.IndexOf(buffer, (byte)'\n', start, count - start);
                if (end < 0)
                {
                    pendingLine.Write(buffer, start, count - start);
                    break;
                }
                if (pendingLine.Length > 0)
                {
                    pendingLine.Write(buffer, start, end - start);
                    var message = JsonElement.Parse(pendingLine.GetBuffer().AsSpan(0, (int)pendingLine.Length));
                    pendingLine.SetLength(0);
                    if (pendingLine.Capacity > 65536) pendingLine.Capacity = 0;
                    yield return message;
                }
                else if (end > start) yield return JsonElement.Parse(buffer.AsSpan(start, end - start));
                start = end + 1;
            }
        }
        if (pendingLine.Length > 0) yield return JsonElement.Parse(pendingLine.GetBuffer().AsSpan(0, (int)pendingLine.Length));
    }

    async Task ReadAsync()
    {
        try
        {
            await foreach (var message in ReadMessages(process.StandardOutput.BaseStream).ConfigureAwait(false))
            {
                if (Field(message, "type") != "response") { _ = DispatchAsync(message); continue; }
                if (!pending.TryRemove(Field(message, "id") ?? "", out var request)) continue;
                if (message.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                    request.TrySetException(new InvalidOperationException(Field(error, "message") ?? error.ToString()));
                else
                {
                    var result = message.TryGetProperty("data", out var data) ? data : default;
                    // 发送跟进消息时上一轮可能刚好结束，按接收顺序通知界面新一轮已开始。
                    if (Field(message, "command") == "prompt" && Field(result, "disposition") == "started")
                        Emit("started");
                    request.TrySetResult(result);
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or JsonException) { }
        finally
        {
            if (!disposed) Emit("closed", "本地 Agent 连接已断开。请重新打开会话检查执行结果。");
            Dispose();
        }
    }

    // 审批可能等待用户输入，不能阻塞后续响应。
    async Task DispatchAsync(JsonElement message)
    {
        try { await OnEventAsync(message); }
        catch (Exception e) { Emit("status", "无法处理 Agent 事件。 " + e.Message); }
    }

    protected async Task<JsonElement> RequestAsync(string method, object? args = null, int timeoutSeconds = 30)
    {
        var id = Interlocked.Increment(ref sequence);
        var request = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id.ToString()] = request;
        try
        {
            var payload = JsonSerializer.SerializeToNode(args) ?? new System.Text.Json.Nodes.JsonObject();
            payload["type"] = method;
            payload["id"] = id.ToString();
            await WriteAsync(payload);
            return await request.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
        }
        catch (TimeoutException) { throw new TimeoutException($"本地 {method} 请求超时。请检查执行状态后再试。"); }
        finally { pending.TryRemove(id.ToString(), out _); }
    }

    static readonly byte[] LineFeed = [(byte)'\n'];

    protected async Task WriteAsync(object payload)
    {
        await writer.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var input = process.StandardInput.BaseStream;
            await JsonSerializer.SerializeAsync(input, payload).ConfigureAwait(false);
            await input.WriteAsync(LineFeed).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
        }
        finally { writer.Release(); }
    }

    protected void Emit(string kind, string text = "", string? detail = null) =>
        Application.Current?.Dispatcher.InvokeAsync(() => Received?.Invoke(kind, text, detail));

    public string PromptSource { get; set; } = "";
    static readonly SemaphoreSlim prompts = new(1, 1);

    // 多个会话同时需要操作时逐个询问，避免模态窗口叠加。
    async Task<T> PromptAsync<T>(Func<T> show)
    {
        await prompts.WaitAsync();
        try
        {
            Emit("input");
            return await Application.Current.Dispatcher.InvokeAsync(show);
        }
        finally { prompts.Release(); }
    }

    protected Task<bool> ApproveAsync(string question) =>
        PromptAsync(() => !disposed && Dialog.Confirm(PromptSource + question));

    protected Task<string?> AskAsync(string title, string[]? choices = null) =>
        PromptAsync(() => disposed ? null : Dialog.Ask(PromptSource + title, choices));

    public void Dispose()
    {
        lock (process)
        {
            if (disposed) return;
            disposed = true;
            foreach (var request in pending.Values) request.TrySetException(new IOException("Agent 已断开。"));
            try { if (!process.HasExited) process.Kill(true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
    }
}
