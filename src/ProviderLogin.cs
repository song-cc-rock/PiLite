using System.Diagnostics;
using System.Text.Json;
using System.Windows;

namespace PiLite;

internal sealed partial class ModelPanel
{
    void CancelLogin()
    {
        if (login == null || cancelling) return;
        cancelling = true;
        Login.IsEnabled = false;
        login.StandardInput.Close();
    }

    void ClearLoginStep()
    {
        LoginCode.Clear();
        LoginNote.Clear();
        LoginNote.Visibility = LoginCode.Visibility = SubmitCode.Visibility = Visibility.Collapsed;
    }

    void SendCode(object sender, RoutedEventArgs e)
    {
        if (login == null || cancelling) return;
        var code = LoginCode.Password.Trim();
        if (code.Length == 0 || code.Contains('\n') || code.Contains('\r')) return;
        ClearLoginStep();
        try { login.StandardInput.WriteLine(code); }
        catch (IOException) { /* 浏览器自动回调可能已先完成。 */ }
    }

    static Uri LoginAddress(string id, string? type, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString()
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "")
            throw new InvalidDataException();
        var path = uri.GetLeftPart(UriPartial.Path);
        bool allowed = (id, type) switch
        {
            ("openai", "auth_url") => path == "https://auth.openai.com/api/accounts/authorize",
            ("anthropic", "auth_url") => path == "https://claude.ai/oauth/authorize",
            ("github-copilot", "device_code") => path == "https://github.com/login/device",
            ("kimi-coding", "device_code") => uri.IdnHost is "auth.kimi.com" or "www.kimi.com" or "kimi.com",
            _ => false
        };
        return allowed ? uri : throw new InvalidDataException();
    }

    async void SignIn(object sender, RoutedEventArgs e)
    {
        if (login != null) { CancelLogin(); return; }
        var id = selected;
        if (auth.GetValueOrDefault(id) == "api_key" &&
            !Dialog.Confirm(UiLanguage.T("登录将替换本机 Pi 保存的该服务商 API 密钥，是否继续？"), "登录")) return;
        var start = new ProcessStartInfo(Agent.Node)
        {
            WorkingDirectory = Agent.Runtime, UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "login.mjs", id }, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, Environment = { ["PI_OAUTH_CALLBACK_HOST"] = "127.0.0.1" }
        };
        bool success = false, opened = false;
        cancelling = false;
        try
        {
            Agent.ConfigureProxy(start, options, true);
            login = Process.Start(start)!;
            login.BeginErrorReadLine();
            Reload.IsEnabled = false;
            SelectProvider(id);
            while (await login.StandardOutput.ReadLineAsync() is { } line)
            {
                if (cancelling) continue;
                using var doc = JsonDocument.Parse(line);
                var step = doc.RootElement;
                var type = step.GetProperty("type").GetString();
                if (type == "manual_code" && opened)
                {
                    LoginNote.Text = UiLanguage.T("若未自动返回，请在下方粘贴回调地址或授权码。");
                    LoginNote.Visibility = LoginCode.Visibility = SubmitCode.Visibility = Visibility.Visible;
                    continue;
                }
                var uri = LoginAddress(id, type, step.GetProperty("url").GetString());
                if (type == "device_code")
                {
                    Connection.Text = UiLanguage.T("请在浏览器中确认设备码");
                    LoginNote.Text = step.GetProperty("code").GetString();
                    LoginNote.Visibility = Visibility.Visible;
                }
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
                opened = true;
            }
            await login.WaitForExitAsync();
            success = opened && login.ExitCode == 0;
        }
        catch (Exception) { login?.StandardInput.Close(); }
        finally
        {
            login?.Dispose();
            login = null;
            ClearLoginStep();
            Reload.IsEnabled = true;
        }
        if (!IsLoaded) return;
        if (success) LoginSucceeded(id);
        else if (selected == id && Details.Visibility == Visibility.Visible)
        {
            SelectProvider(id);
            if (!cancelling) { Connection.Text = UiLanguage.T("登录失败"); Connection.Foreground = Theme.Danger; }
        }
    }
}
