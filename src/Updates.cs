using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

    public async Task Download(HttpClient client, Action<string> status, CancellationToken token)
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
                if (percent != last) status($"{UiLanguage.T("正在下载")} {percent}%");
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
    void ShowMore(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreButton, Placement = PlacementMode.Top, MinWidth = 210, VerticalOffset = -5 };
        var repo = new MenuItem { Header = UiLanguage.T("仓库地址"), Icon = new Icon { Kind = "git" },
            InputGestureText = "GitHub", ToolTip = AppUpdate.Repository };
        repo.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(AppUpdate.Repository) { UseShellExecute = true })?.Dispose(); }
            catch (Win32Exception ex) { Dialog.Error("无法打开仓库", ex.Message); }
        };
        var check = new MenuItem { Header = UiLanguage.T("检查更新"), Icon = new Icon { Kind = "download" },
            InputGestureText = $"v{AppUpdate.Current.Number}" };
        check.Click += CheckUpdate;
        menu.Items.Add(repo);
        menu.Items.Add(check);
        menu.IsOpen = true;
    }

    async void CleanInstallPackage(object sender, RoutedEventArgs e)
    {
        // 安装程序启动新版后才退出，只清理当前版本专属的安装包。
        if (!File.Exists(AppUpdate.Current.Package)) return;
        await Task.Delay(1500);
        RemovePackage(AppUpdate.Current.Package);
    }

    static void RemovePackage(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    async void CheckUpdate(object sender, RoutedEventArgs e)
    {
        MoreButton.IsEnabled = false;
        UpdateStatus.Text = UiLanguage.T("正在检查…");
        var handler = new HttpClientHandler { UseProxy = state.SystemProxy };
        if (state.SystemProxy && Uri.TryCreate(state.ProxyUrl, UriKind.Absolute, out var proxy))
            handler.Proxy = new System.Net.WebProxy(proxy);
        using var client = new HttpClient(handler) { MaxResponseContentBufferSize = 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"PiLite/{AppUpdate.Current.Number}");
        string? package = null;
        bool closed = false;
        void ClosedForUpdate(object? sender, EventArgs e) => closed = true;
        try
        {
            var update = AppUpdate.Parse(await client.GetStringAsync(AppUpdate.Latest));
            UpdateStatus.Text = "";
            if (!IsLoaded) return;
            if (update == null)
            {
                Dialog.Error("检查更新", $"PiLite v{AppUpdate.Current.Number}\n{UiLanguage.T("当前已是最新版本。")}");
                return;
            }
            string? dir = AppUpdate.InstallDirectory();
            if (dir == null)
            {
                Dialog.Error("检查更新", $"PiLite v{update.Number}\n{UiLanguage.T("请从已登记的安装目录启动 PiLite 后再更新。")}");
                return;
            }
            package = update.Package;
            UpdateStatus.Text = UiLanguage.T("正在下载");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await update.Download(client, text => UpdateStatus.Text = text, timeout.Token);
            UpdateStatus.Text = UiLanguage.T("正在校验…");
            // 校验实际下载的文件，保持只读锁直到启动安装程序。
            using var file = File.OpenRead(package);
            await update.Verify(file);
            if (!IsLoaded) return;
            UpdateStatus.Text = "";
            if (!Dialog.InstallUpdate(update.Number, dir)) return;
            // 沿用托盘退出逻辑。取消任务、草稿或文件提示时，不启动安装程序。
            Closed += ClosedForUpdate;
            quitting = true;
            try { Close(); }
            finally { quitting = false; Closed -= ClosedForUpdate; }
            if (!closed) return;
            var start = new ProcessStartInfo(package, "/UPDATE") { UseShellExecute = false };
            start.Environment["PILITE_UPDATE_DIR"] = dir;
            Process.Start(start)?.Dispose();
            package = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException
            or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            UpdateStatus.Text = "";
            var message = ex switch
            {
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } => UiLanguage.T("未找到对应的安装包或校验文件。"),
                HttpRequestException { StatusCode: { } code } => string.Format(UiLanguage.T("GitHub 请求失败（{0}）。请稍后重试，或从仓库的 Releases 页面手动下载。"), (int)code),
                HttpRequestException or OperationCanceledException => UiLanguage.T("无法连接 GitHub，请检查网络或代理设置后重试。"),
                _ => ex.Message
            };
            if (closed) MessageBox.Show(message, UiLanguage.T("更新失败"));
            else if (IsLoaded) Dialog.Error("更新失败", message);
        }
        finally
        {
            if (package != null) RemovePackage(package);
            MoreButton.IsEnabled = true;
            UpdateStatus.Text = "";
        }
    }
}
