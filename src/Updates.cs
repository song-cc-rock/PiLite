using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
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
    const string Repository = "https://github.com/song-cc-rock/PiLite";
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

    public async Task Download(HttpClient client, Action<int> status, CancellationToken token)
    {
        using var response = await client.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        Directory.CreateDirectory(Path.GetDirectoryName(Package)!);
        File.Delete(Package);
        await using var output = new FileStream(Package, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true);
        byte[] buffer = new byte[128 * 1024];
        int last = -1;
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), token);
            if (response.Content.Headers.ContentLength is long total && total > 0)
            {
                int percent = (int)(output.Position * 100 / total);
                if (percent != last) status(percent);
                last = percent;
            }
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
    bool checkingUpdate, restartAfterUpdate;
    AppUpdate? pendingUpdate;

    async void CleanInstallPackage(object sender, RoutedEventArgs e)
    {
        UpdateHint("检查更新");
        if (!File.Exists(AppUpdate.Current.Package)) return;
        await Task.Delay(1500);
        RemovePackage(AppUpdate.Current.Package);
    }

    static void RemovePackage(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void UpdateHint(string stage, string? detail = null)
    {
        string text = $"{UiLanguage.T(stage)} · v{pendingUpdate?.Number ?? AppUpdate.Current.Number}";
        if (detail != null) text += "\n" + detail;
        ReviewUpdate.ToolTip = text;
        AutomationProperties.SetName(ReviewUpdate, text);
    }

    void UpdateProgress(string stage, int? percent = null)
    {
        UpdateHint(stage, percent == null ? null : $"{percent}%");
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

    async void CheckUpdate(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || checkingUpdate) return;
        if (pendingUpdate != null) { PromptUpdate(); return; }
        checkingUpdate = true;
        UpdateMark.Data = Geometry.Parse("M10 5.5V14 M6.5 10.5L10 14L13.5 10.5");
        ReviewUpdate.SetResourceReference(ForegroundProperty, "Muted");
        UpdateProgress("正在检查…");
        string? package = null;
        FileStream? file = null;
        try
        {
            var handler = new HttpClientHandler { UseProxy = state.SystemProxy };
            if (state.SystemProxy && Uri.TryCreate(state.ProxyUrl, UriKind.Absolute, out var proxy))
                handler.Proxy = new System.Net.WebProxy(proxy);
            using var client = new HttpClient(handler) { MaxResponseContentBufferSize = 1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"PiLite/{AppUpdate.Current.Number}");
            var update = AppUpdate.Parse(await client.GetStringAsync(AppUpdate.Latest));
            if (!IsLoaded) return;
            if (update != null)
            {
                var dir = AppUpdate.InstallDirectory() ?? throw new InvalidOperationException(UiLanguage.T("请从已登记的安装目录启动 PiLite 后再更新。"));
                package = update.Package;
                UpdateProgress("正在下载");
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                await update.Download(client, percent => UpdateProgress("正在下载", percent), timeout.Token);
                UpdateProgress("正在校验…");
                file = File.OpenRead(package);
                await update.Verify(file);
                if (!IsLoaded) return;
                QueueInstall(update, dir, file);
                file = null;
                package = null;
            }
            UpdateMark.Data = Geometry.Parse("M5.8 10L8.8 13L14.3 7");
            ReviewUpdate.SetResourceReference(ForegroundProperty, update == null ? "Success" : "Accent");
            UpdateHint(update == null ? "已是最新版本" : "更新已就绪");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
            or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            var message = ex switch
            {
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } => UiLanguage.T("未找到对应的安装包或校验文件。"),
                HttpRequestException { StatusCode: { } code } => string.Format(UiLanguage.T("GitHub 请求失败（{0}）。请稍后重试，或从仓库的 Releases 页面手动下载。"), (int)code),
                HttpRequestException or OperationCanceledException => UiLanguage.T("无法连接 GitHub，请检查网络或代理设置后重试。"),
                _ => ex.Message
            };
            UpdateMark.Data = Geometry.Parse("M10 5.5V11 M10 14V14.2");
            ReviewUpdate.SetResourceReference(ForegroundProperty, "Danger");
            UpdateHint("更新失败", message + "\n" + UiLanguage.T("重试"));
        }
        finally
        {
            file?.Dispose();
            if (package != null) RemovePackage(package);
            checkingUpdate = false;
            UpdateRing.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, null);
            UpdateRing.Visibility = Visibility.Collapsed;
            UpdateTrack.Opacity = 1;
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
        var choice = Dialog.InstallUpdate(pendingUpdate.Number);
        if (choice == Dialog.UpdateChoice.Later) return;
        restartAfterUpdate = choice == Dialog.UpdateChoice.Restart;
        quitting = true;
        try { Close(); }
        finally { quitting = restartAfterUpdate = false; }
    }
}
