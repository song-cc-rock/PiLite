using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace PiLite;

internal sealed partial class ModelPanel
{
    sealed record UsageValue(string Label, string Value);
    int usageRequest;
    bool querying;

    void ShowUsage(Provider provider, bool configured)
    {
        usageRequest++;
        querying = false;
        bool supported = provider.Api == "api_key" && provider.Id is ("deepseek" or "openrouter" or "minimax-cn" or "kimi-coding")
            || provider.Api == "oauth" && provider.Id == "kimi-coding";
        UsagePanel.Visibility = supported && login == null ? Visibility.Visible : Visibility.Collapsed;
        QueryUsage.IsEnabled = configured;
        UsageTime.Text = "";
        UsageMessage("尚未查询");
    }

    void UsageMessage(string message)
    {
        UsageValues.Children.Clear();
        UsageValues.Children.Add(new TextBlock { Text = UiLanguage.T(message), Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap });
    }

    async void RefreshUsage(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } provider || !QueryUsage.IsEnabled || UsagePanel.Visibility != Visibility.Visible) return;
        int request = ++usageRequest;
        querying = true;
        QueryUsage.IsEnabled = false;
        UsageMessage("正在查询…");
        UsageTime.Text = "";
        try
        {
            var start = new ProcessStartInfo(Agent.Node) {
                WorkingDirectory = Agent.Runtime, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
                ArgumentList = { "usage.mjs", provider.Id, provider.Api }
            };
            Agent.ConfigureProxy(start, options, true);
            start.Environment.Remove("PILITE_USAGE_KEY");
            if (provider.ProtectedKey != null) start.Environment["PILITE_USAGE_KEY"] = provider.Decrypt(provider.ProtectedKey);
            var values = await PiAgent.ReadResult<UsageValue[]>(start);
            if (request != usageRequest || !IsLoaded) return;
            UsageValues.Children.Clear();
            foreach (var item in values)
                UsageValues.Children.Add(new StackPanel {
                    Margin = new(0,0,22,6), Children = {
                        new TextBlock { Text = UiLanguage.T(item.Label), FontSize = 11, Foreground = Theme.Muted },
                        new TextBlock { Text = item.Value, Margin = new(0,3,0,0), FontSize = 14, FontWeight = FontWeights.SemiBold }
                    }
                });
            UsageTime.Text = DateTime.Now.ToString("HH:mm:ss");
        }
        catch (Exception)
        {
            if (request == usageRequest) UsageMessage("查询失败，请检查凭据和网络后重试。");
        }
        finally
        {
            if (request == usageRequest) { querying = false; QueryUsage.IsEnabled = ApiKey.Password.Length == 0; }
        }
    }
}
