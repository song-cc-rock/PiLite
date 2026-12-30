using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace PiLite;

internal sealed record AppUpdate(Version Number, string Digest = "")
{
    public const string Repository = "https://github.com/song-cc-rock/PiLite";
    public const string Latest = Repository + "/releases/latest/download/SHA256SUMS.txt";
    public static readonly AppUpdate Current = new(new Version(typeof(MainWindow).Assembly.GetName().Version!.ToString(3)));
    string FileName => $"PiLite-{Number}-win-x64-setup.exe";
    string DownloadUrl => $"{Repository}/releases/download/v{Number}/{FileName}";
    public string Package => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiLite", "updates", FileName);

    public static AppUpdate? Parse(string checksum)
    {
        // 发布流程只生成一条校验记录。安装包锁定该版本，避免后续发布切换 latest。
        var match = Regex.Match(checksum, @"\A([0-9a-f]{64})  PiLite-([0-9]+\.[0-9]+\.[0-9]+)-win-x64-setup\.exe(?:\r?\n)?\z");
        if (!match.Success || !Version.TryParse(match.Groups[2].Value, out var version) || version.ToString() != match.Groups[2].Value)
            throw new InvalidDataException(UiLanguage.T("无法识别正式版本。"));
        return version > Current.Number ? new AppUpdate(version, match.Groups[1].Value) : null;
    }

    public static string? InstallDirectory()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\PiLite";
        if (Registry.GetValue(key, "InstallLocation", null) is not string dir || !Path.IsPathFullyQualified(dir) ||
            !string.Equals(Environment.ProcessPath, Path.Combine(dir, "app", "PiLite.exe"), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(dir, "Uninstall-PiLite.exe"))) return null;
        return dir;
    }

    public ProcessStartInfo Installer(string directory, bool restart)
    {
        var start = new ProcessStartInfo(Package, "/UPDATE") { UseShellExecute = false };
        start.Environment["PILITE_UPDATE_DIR"] = directory;
        start.Environment["PILITE_UPDATE_RESTART"] = restart ? "1" : "0";
        return start;
    }

    public static async Task<AppUpdate?> FetchLatest(HttpClient client, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await client.SendAsync(request, timeout.Token);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(timeout.Token));
    }

    public async Task Download(HttpClient client, Stream output, Action<int> status, CancellationToken token)
    {
        long offset = output.Length;
        using var request = new HttpRequestMessage(HttpMethod.Get, DownloadUrl);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            output.SetLength(0);
            await Download(client, output, status, token);
            return;
        }
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        long? total = headers.ContentLength;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = headers.ContentRange;
            if (range?.Unit != "bytes" || range.From != offset || range.Length == null || range.To != range.Length - 1)
                throw new InvalidDataException(UiLanguage.T("下载范围不匹配，请重试。"));
            total = range.Length;
        }
        else output.SetLength(0); // 不支持 Range 的服务器返回完整文件，不能追加到断点后。
        output.Position = output.Length;
        await using var input = await response.Content.ReadAsStreamAsync(token);
        byte[] buffer = new byte[128 * 1024];
        int last = -1;
        while (true)
        {
            if (total > 0)
            {
                int percent = (int)(output.Position * 100 / total.Value);
                if (percent != last) status(percent);
                last = percent;
            }
            token.ThrowIfCancellationRequested();
            int read = await input.ReadAsync(buffer, token);
            if (read == 0) break;
            // 已读到的块写完再暂停，断点始终对应完整落盘的数据。
            await output.WriteAsync(buffer.AsMemory(0, read));
        }
    }

    public async Task Verify(Stream input)
    {
        string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(input));
        if (input.Length == 0 || digest != Digest)
            throw new InvalidDataException(UiLanguage.T("安装包 SHA256 校验失败，已取消更新。"));
    }
}

public partial class MainWindow
{
    bool downloadingUpdate, restartAfterUpdate;
    AppUpdate? availableUpdate, pendingUpdate;
    CancellationTokenSource? pauseDownload;
    FileStream? partialUpdate;
    int? downloadPercent;

    HttpClient UpdateClient()
    {
        var handler = new HttpClientHandler { UseProxy = state.SystemProxy };
        if (state.SystemProxy && Uri.TryCreate(state.ProxyUrl, UriKind.Absolute, out var proxy))
            handler.Proxy = new System.Net.WebProxy(proxy);
        var client = new HttpClient(handler) { MaxResponseContentBufferSize = 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"PiLite/{AppUpdate.Current.Number}");
        return client;
    }

    async void StartUpdateChecks(object sender, RoutedEventArgs e)
    {
        Loaded -= StartUpdateChecks;
        using var stop = new CancellationTokenSource();
        void Stop(object? sender, EventArgs e)
        {
            stop.Cancel();
            pauseDownload?.Cancel();
            if (!downloadingUpdate) DiscardPartial();
        }
        Closed += Stop;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stop.Token);
            RemovePackage(AppUpdate.Current.Package);
            while (pendingUpdate == null)
            {
                var delay = TimeSpan.FromHours(4);
                try
                {
                    if (!downloadingUpdate)
                    {
                        using var client = UpdateClient();
                        var previous = availableUpdate;
                        var update = await AppUpdate.FetchLatest(client, stop.Token);
                        // 检查期间用户可能已点击上次发现的版本，不能覆盖下载状态。
                        if (previous == availableUpdate && !downloadingUpdate && pendingUpdate == null && !stop.IsCancellationRequested)
                            ShowAvailableUpdate(update);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or InvalidOperationException)
                {
                    // 离线时保留上次成功检查的结果，不弹窗。
                    delay = TimeSpan.FromMinutes(30);
                }
                await Task.Delay(delay, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { Closed -= Stop; }
    }

    void ShowAvailableUpdate(AppUpdate? update)
    {
        if (availableUpdate == update) return;
        DiscardPartial();
        ResetUpdateRing();
        availableUpdate = update;
        ReviewUpdate.Visibility = update == null ? Visibility.Collapsed : Visibility.Visible;
        if (update == null) return;
        UpdateMark.Data = Geometry.Parse("M10 5.5V14 M6.5 10.5L10 14L13.5 10.5");
        ReviewUpdate.SetResourceReference(ForegroundProperty, "Muted");
        UpdateHint("下载更新");
    }

    void DiscardPartial()
    {
        downloadPercent = null;
        if (partialUpdate is not { } file) return;
        partialUpdate = null;
        try { file.Dispose(); } catch (IOException) { }
        RemovePackage(file.Name);
    }

    void ResetUpdateRing()
    {
        UpdateRing.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, null);
        UpdateRing.Visibility = Visibility.Collapsed;
        UpdateTrack.Opacity = 1;
    }

    static void RemovePackage(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void UpdateHint(string stage, string? detail = null)
    {
        string text = $"{UiLanguage.T(stage)} · v{availableUpdate?.Number}";
        if (detail != null) text += "\n" + detail;
        ReviewUpdate.ToolTip = text;
        AutomationProperties.SetName(ReviewUpdate, text);
    }

    void UpdateProgress(string stage, int? percent = null)
    {
        string? detail = percent == null ? null : $"{percent}%";
        if (pauseDownload != null) detail = (detail == null ? "" : detail + " · ") + UiLanguage.T("点击暂停");
        UpdateHint(stage, detail);
        UpdateTrack.Opacity = .22;
        UpdateRing.Visibility = Visibility.Visible;
        var rotation = (RotateTransform)UpdateRing.RenderTransform;
        // StrokeDashArray 的单位是线宽，按描边中心线的周长计算。
        double length = Math.PI * (UpdateRing.Width - UpdateRing.StrokeThickness) / UpdateRing.StrokeThickness;
        UpdateRing.StrokeDashArray = new DoubleCollection { length * (percent ?? 25) / 100, length };
        if (percent == null)
            rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-90, 270, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        else if (rotation.HasAnimatedProperties) rotation.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    async void DownloadUpdate(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || availableUpdate == null) return;
        if (downloadingUpdate) { pauseDownload?.Cancel(); return; }
        if (pendingUpdate != null) { PromptUpdate(); return; }
        downloadingUpdate = true;
        using var pause = new CancellationTokenSource();
        string? error = null;
        UpdateMark.Data = Geometry.Parse("M10 5.5V14 M6.5 10.5L10 14L13.5 10.5");
        ReviewUpdate.SetResourceReference(ForegroundProperty, "Muted");
        UpdateProgress("正在检查…");
        string? package = null;
        FileStream? file = null;
        try
        {
            using var client = UpdateClient();
            var dir = AppUpdate.InstallDirectory() ?? throw new InvalidOperationException(UiLanguage.T("请从已登记的安装目录启动 PiLite 后再更新。"));
            // 点击下载或继续时立即刷新正式版；版本或校验值变化时丢弃旧断点。
            var update = await AppUpdate.FetchLatest(client, pause.Token);
            if (!IsLoaded) return;
            ShowAvailableUpdate(update);
            if (update == null) return;
            if (partialUpdate == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(update.Package)!);
                var path = update.Package + ".part";
                File.Delete(path);
                partialUpdate = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true);
            }
            pauseDownload = pause;
            UpdateMark.Data = Geometry.Parse("M8 6.5V13.5 M12 6.5V13.5");
            UpdateProgress("正在下载", downloadPercent);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(pause.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            await update.Download(client, partialUpdate, percent =>
            {
                downloadPercent = percent;
                UpdateProgress("正在下载", percent);
            }, timeout.Token);
            pause.Token.ThrowIfCancellationRequested();
            pauseDownload = null;
            UpdateMark.Data = Geometry.Parse("M10 5.5V14 M6.5 10.5L10 14L13.5 10.5");
            UpdateProgress("正在校验…");
            await partialUpdate.DisposeAsync();
            File.Move(partialUpdate.Name, update.Package, true);
            partialUpdate = null;
            package = update.Package;
            file = File.OpenRead(package);
            await update.Verify(file);
            if (!IsLoaded) return;
            QueueInstall(update, dir, file);
            file = null;
            package = null;
            UpdateMark.Data = Geometry.Parse("M5.8 10L8.8 13L14.3 7");
            ReviewUpdate.SetResourceReference(ForegroundProperty, "Accent");
            UpdateHint("更新已就绪");
        }
        catch (OperationCanceledException) when (pause.IsCancellationRequested)
        {
            // 主动暂停不是下载失败，保留同版本断点和进度环。
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
            or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            if (partialUpdate?.CanWrite == false || (pauseDownload != null && ex is InvalidDataException)) DiscardPartial();
            error = ex switch
            {
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } => UiLanguage.T("未找到对应的安装包或校验文件。"),
                HttpRequestException { StatusCode: { } code } => string.Format(UiLanguage.T("GitHub 请求失败（{0}）。请稍后重试，或从仓库的 Releases 页面手动下载。"), (int)code),
                HttpRequestException or OperationCanceledException => UiLanguage.T("无法连接 GitHub，请检查网络或代理设置后重试。"),
                _ => ex.Message
            };
            UpdateMark.Data = Geometry.Parse("M10 5.5V11 M10 14V14.2");
            ReviewUpdate.SetResourceReference(ForegroundProperty, "Danger");
            if (partialUpdate == null) UpdateHint("更新失败", error + "\n" + UiLanguage.T("重试"));
        }
        finally
        {
            file?.Dispose();
            if (package != null) RemovePackage(package);
            downloadingUpdate = false;
            pauseDownload = null;
            ResetUpdateRing();
            if (!IsLoaded) DiscardPartial();
            else if (partialUpdate != null)
            {
                UpdateMark.Data = Geometry.Parse("M8 6.5L13 10L8 13.5Z");
                if (downloadPercent is int percent) UpdateProgress("下载已暂停", percent);
                var detail = downloadPercent is int done ? $"{done}% · " : "";
                UpdateHint("下载已暂停", detail + UiLanguage.T("点击继续，自动检查最新版本") + (error == null ? "" : "\n" + error));
            }
        }
        if (pendingUpdate == null) return;
        Activated += PromptOnReturn;
        PromptUpdate();
    }

    // 保持已校验文件的只读锁。隐藏到托盘、取消退出都不会触发 Closed。
    void QueueInstall(AppUpdate update, string directory, FileStream verified)
    {
        pendingUpdate = update;
        Closed += (_, _) =>
        {
            try { Process.Start(update.Installer(directory, restartAfterUpdate))?.Dispose(); }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(ex.Message, UiLanguage.T("更新失败"));
            }
            finally { verified.Dispose(); }
        };
    }

    void PromptOnReturn(object? sender, EventArgs e) => Dispatcher.InvokeAsync(PromptUpdate);

    void PromptUpdate()
    {
        if (pendingUpdate == null || !IsActive || quitting || WindowState == WindowState.Minimized) return;
        Activated -= PromptOnReturn;
        var choice = Dialog.InstallUpdate(pendingUpdate.Number, active?.Root, state.ChatRoot);
        if (choice == Dialog.UpdateChoice.Later) return;
        restartAfterUpdate = choice == Dialog.UpdateChoice.Restart;
        quitting = true;
        try { Close(); }
        finally { quitting = restartAfterUpdate = false; }
    }
}
