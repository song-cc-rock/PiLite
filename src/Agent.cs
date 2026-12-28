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
    public int? ContextWindow { get; set; }
    public abstract Task OpenAsync(string cwd, string? sessionId);
    public abstract Task SendAsync(string text, string? model, string? effort, string[] images, bool steer, bool followUp = false);
    public abstract Task StopAsync();
    public abstract Task CompactAsync();
    protected abstract Task OnEventAsync(JsonElement message);

    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> pending = [];
    readonly SemaphoreSlim writer = new(1);
    readonly Process process = new();
    int sequence;
    volatile bool disposed;

    protected static string? Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
        value.ValueKind != JsonValueKind.Null ? value.ToString() : null;

    internal static string CodexPath()
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var dir = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            var exe = Path.Combine(dir, "codex.exe");
            if (File.Exists(exe)) return exe;
            var vendor = Path.Combine(dir, @"node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc");
            foreach (var sub in new[] { "bin", "codex" })
            {
                exe = Path.Combine(vendor, sub, "codex.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        throw new FileNotFoundException("找不到 Codex CLI。请安装后重启 PiLite，或在设置中切换到 Pi。");
    }

    protected void Start(string cwd, params string[] args)
    {
        var start = new ProcessStartInfo(this is PiAgent ? Node : CodexPath())
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        if (this is PiAgent)
        {
            start.ArgumentList.Add(Path.Combine(Runtime, "session.mjs"));
            start.ArgumentList.Add("--no-extensions");
            foreach (var flag in Skills.Arguments(cwd)) start.ArgumentList.Add(flag);
            start.Environment["PILITE_WINDOWS"] = JsonSerializer.Serialize(Options.Windows);
            start.Environment["PILITE_PROVIDER"] = JsonSerializer.Serialize(Options.Providers.Select((p, i) =>
            {
                var key = p.ProtectedKey == null ? "" : $"PILITE_API_KEY_{i}";
                if (key != "") start.Environment[key] = p.Decrypt();
                return new { id = p.Id, name = p.Name, api = p.Api, baseUrl = p.Endpoint, key, models = p.Models };
            }));
        }
        foreach (var arg in args) start.ArgumentList.Add(arg);
        ConfigureProxy(start, Options, this is PiAgent);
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
                var reply = this is PiAgent ? Field(message, "type") == "response" : !message.TryGetProperty("method", out _);
                if (!reply) { _ = DispatchAsync(message.Clone()); continue; }
                if (!pending.TryRemove(Field(message, "id") ?? "", out var request)) continue;
                if (message.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                    request.TrySetException(new InvalidOperationException(Field(error, "message") ?? error.ToString()));
                else request.TrySetResult(message.TryGetProperty(this is PiAgent ? "data" : "result", out var data)
                    ? data.Clone() : default);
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
            if (this is PiAgent)
            {
                var payload = JsonSerializer.SerializeToNode(args) ?? new System.Text.Json.Nodes.JsonObject();
                payload["type"] = method;
                payload["id"] = id.ToString();
                await WriteAsync(payload);
            }
            else await WriteAsync(new { id, method, @params = args });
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

    protected Task<bool> ApproveAsync(string question)
    {
        Emit("input");
        return Application.Current.Dispatcher.InvokeAsync(() => !disposed && Dialog.Confirm(question)).Task;
    }

    protected Task<string?> AskAsync(string title, string[]? choices = null)
    {
        Emit("input");
        return Application.Current.Dispatcher.InvokeAsync(() => disposed ? null : Dialog.Ask(title, choices)).Task;
    }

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
