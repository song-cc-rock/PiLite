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
    public abstract Task OpenAsync(string cwd, string? sessionId);
    public abstract Task SendAsync(string text, string model, string? effort, string[] images, bool steer, bool followUp = false);
    public abstract Task StopAsync();
    public abstract Task CompactAsync(string model, string? instructions = null);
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

    async Task ReadAsync()
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                using var doc = JsonDocument.Parse(line);
                var message = doc.RootElement;
                if (Field(message, "type") != "response") { _ = DispatchAsync(message.Clone()); continue; }
                if (!pending.TryRemove(Field(message, "id") ?? "", out var request)) continue;
                if (message.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                    request.TrySetException(new InvalidOperationException(Field(error, "message") ?? error.ToString()));
                else
                {
                    var result = message.TryGetProperty("data", out var data) ? data.Clone() : default;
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

    protected async Task WriteAsync(object payload)
    {
        await writer.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(payload));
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
