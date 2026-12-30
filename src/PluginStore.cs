using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PiLite;

internal sealed record Plugin(string Name, string Version, string Description, string Author, string Root,
    string[] Extensions, string[] Skills, string[] Prompts, string[] Themes)
{
    public string Id { get; init; } = "";
    public string Source { get; init; } = "";
    public string? Project { get; init; }
    public bool Enabled { get; init; } = true;
    internal bool InScope(string? project) => string.Equals(Project, project, StringComparison.OrdinalIgnoreCase);
    internal bool Npm => Source.StartsWith("npm:");
    internal bool Pinned => Npm && Source.LastIndexOf('@') > 4;
}

internal static class PluginStore
{
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiLite", "plugins");
    internal static readonly string Index = Path.Combine(Home, "plugins.json");
    internal static List<Plugin> Read() => File.Exists(Index) ? JsonSerializer.Deserialize<List<Plugin>>(File.ReadAllBytes(Index))
        ?? throw new InvalidDataException(Index) : [];

    internal sealed record Report(string[] Tools, string[] Commands, string[] Errors);
    internal static Report? LastRun(Plugin p)
    {
        if (!Guid.TryParseExact(p.Id, "N", out _)) return null;
        try { return JsonSerializer.Deserialize<Report>(File.ReadAllBytes(Path.Combine(Home, p.Id, "status.json"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static void Clean(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return;
        // Local packages are references only. Never recursively delete a package-supplied path.
        try { Directory.Delete(Path.Combine(Home, id), true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static void Replace(Plugin? old, Plugin? next)
    {
        Directory.CreateDirectory(Home);
        using var guard = File.Open(Index + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var list = Read();
        if (old != null && list.RemoveAll(p => p.Id == old.Id && p.Enabled == old.Enabled) != 1)
            throw new IOException(UiLanguage.T("配置已更改，请重新打开设置。"));
        if (next != null)
        {
            if (list.Any(p => p.InScope(next.Project) && (p.Name == next.Name || p.Root.Equals(next.Root, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException(UiLanguage.T("此范围已安装同名插件。"));
            list.Add(next);
        }
        File.WriteAllBytes(Index + ".tmp", JsonSerializer.SerializeToUtf8Bytes(list));
        File.Move(Index + ".tmp", Index, true);
        if (old != null && old.Id != next?.Id) Clean(old.Id);
    }

    internal static async Task<Plugin> Install(Preferences options, string source, string? project, Plugin? old,
        string? version, CancellationToken token)
    {
        if (source.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) source = "git:" + source;
        if (source.StartsWith("git:github.com/", StringComparison.OrdinalIgnoreCase)) source = "git:https://" + source[4..];
        var id = Guid.NewGuid().ToString("N");
        var slot = Path.Combine(Home, id);
        Directory.CreateDirectory(slot);
        try
        {
            var start = new ProcessStartInfo(Agent.Node) {
                WorkingDirectory = slot, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8, ArgumentList = { Path.Combine(Agent.Runtime, "plugins.mjs"),
                    version == null ? source : source + "@" + version } };
            Agent.ConfigureProxy(start, options);
            using var process = Process.Start(start)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) {
                if (!process.HasExited) process.Kill(true);
                token.ThrowIfCancellationRequested();
                throw new TimeoutException(UiLanguage.T("安装超时"));
            }
            var error = await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException(error.Length > 1000 ? error[^1000..] : error);
            var data = JsonSerializer.Deserialize<Plugin>(await output) ?? throw new InvalidDataException(source);
            if (version != null && (data.Version != version || source != "npm:" + data.Name) || old != null && old.Name != data.Name)
                throw new InvalidDataException(UiLanguage.T("插件名称或版本不匹配。"));
            var plugin = data with { Id = id, Project = project, Source = source, Enabled = old?.Enabled ?? true };
            token.ThrowIfCancellationRequested();
            Replace(old, plugin);
            return plugin;
        }
        catch { Clean(id); throw; }
    }
}

internal sealed record MarketItem(string Name, string Version, string Description, string Author, string Date, long Downloads);
internal sealed record MarketPage(MarketItem[] Items, bool More, bool Cached = false);
internal sealed class PluginMarket(Preferences settings) : IDisposable
{
    static HttpClient CreateClient(Preferences settings)
    {
        var handler = new HttpClientHandler { UseProxy = settings.SystemProxy, AutomaticDecompression = DecompressionMethods.All };
        if (settings.SystemProxy && Uri.TryCreate(settings.ProxyUrl, UriKind.Absolute, out var proxy)) handler.Proxy = new WebProxy(proxy);
        return new(handler) { BaseAddress = new("https://registry.npmjs.org/"), Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
    }
    readonly HttpClient http = CreateClient(settings);
    public void Dispose() => http.Dispose();
    static string Text(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    const int Size = 24;
    internal async Task<MarketPage> Search(string query, int page, int order, CancellationToken token)
    {
        var url = $"-/v1/search?text={Uri.EscapeDataString("keywords:pi-package " + query)}&size={Size}&from={page * Size}";
        if (order == 1) url += "&popularity=1&quality=0&maintenance=0";
        // Cache the default gallery only, not users' search terms.
        var cache = PluginStore.Index + $".gallery-{order}";
        bool cacheable = page == 0 && query == "";
        try
        {
            using var doc = JsonDocument.Parse(await http.GetByteArrayAsync(url, token));
            var rows = doc.RootElement.GetProperty("objects");
            var items = new List<MarketItem>();
            foreach (var row in rows.EnumerateArray())
            {
                var p = row.GetProperty("package");
                if (!p.TryGetProperty("keywords", out var words) || words.ValueKind != JsonValueKind.Array || !words.EnumerateArray().Any(w => w.ToString() == "pi-package")) continue;
                var publisher = p.TryGetProperty("publisher", out var user) ? Text(user, "username") : "";
                long downloads = row.TryGetProperty("downloads", out var d) && d.TryGetProperty("monthly", out var n) && n.TryGetInt64(out long total) ? total : 0;
                var date = Text(p, "date");
                items.Add(new(Text(p,"name"), Text(p,"version"), Text(p,"description"), publisher, date.Length >= 10 ? date[..10] : date, downloads));
            }
            var result = new MarketPage(items.ToArray(), rows.GetArrayLength() == Size && (page + 1) * Size < doc.RootElement.GetProperty("total").GetInt32());
            if (cacheable) try { Directory.CreateDirectory(Path.GetDirectoryName(cache)!); File.WriteAllBytes(cache, JsonSerializer.SerializeToUtf8Bytes(result)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return result;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !token.IsCancellationRequested && cacheable && File.Exists(cache))
        {
            return JsonSerializer.Deserialize<MarketPage>(File.ReadAllBytes(cache))! with { Cached = true, More = false };
        }
    }
    internal async Task<string> Latest(string name, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await http.GetByteArrayAsync(Uri.EscapeDataString(name) + "/latest", token));
        return Text(doc.RootElement, "version");
    }
    internal async Task<string> Readme(string name, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(await http.GetByteArrayAsync(Uri.EscapeDataString(name), token));
        return Text(doc.RootElement, "readme");
    }
    internal static bool Newer(string latest, string current) => Version.TryParse(latest, out var next) &&
        Version.TryParse(current.Split('-')[0], out var old) && (next > old || next == old && current.Contains('-'));
}
