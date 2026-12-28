using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PiLite;

internal sealed partial class ModelPanel : UserControl
{
    readonly Preferences options;
    readonly List<Provider> custom;
    readonly HashSet<string> disabled;
    readonly Dictionary<string, string> windows;
    readonly Dictionary<string, ModelInfo[]> catalog = [];
    string selected, preferred;
    string? openAIAuth, catalogError;
    Process? login;
    bool cancelling;
    Provider? editing;
    ModelInfo[] Current => catalog.GetValueOrDefault(selected) ?? [];
    Provider? Custom => custom.Find(p => p.Id == selected);
    bool Subscription => openAIAuth == "oauth" || catalog["openai"].Length == 0;
    bool Enabled(ModelInfo model) => !disabled.Contains(model.Id);

    public ModelPanel(Preferences source)
    {
        InitializeComponent();
        options = source;
        custom = [.. source.Providers];
        disabled = [.. source.Disabled];
        windows = source.Windows.ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
        selected = preferred = source.DefaultProvider;
        Unloaded += (_, _) => CancelLogin();
        Protocol.ItemsSource = new[] { "openai-completions", "openai-responses", "anthropic-messages", "google-generative-ai" };
        Refresh(this, new());
    }

    async void Refresh(object sender, RoutedEventArgs e)
    {
        Reload.IsEnabled = Login.IsEnabled = false;
        Connection.Text = UiLanguage.T("正在读取…");
        ModelInfo[] local = [];
        try
        {
            using var client = new PiAgent();
            local = await client.CatalogAsync();
            openAIAuth = client.OpenAIAuth;
            catalogError = null;
        }
        catch (Exception ex) { catalogError = ex.Message; }
        catalog.Clear();
        catalog["openai"] = [];
        foreach (var group in local.GroupBy(m => m.Id.Split('/')[0])) catalog[group.Key] = group.ToArray();
        foreach (var provider in custom) Register(provider);
        Reload.IsEnabled = true;
        if (Editor.Visibility != Visibility.Visible) SelectProvider(selected);
        else Sidebar();
    }

    void Register(Provider p) => catalog[p.Id] = p.Models.Select(id => new ModelInfo(p.Id + "/" + id, id, 128000)).ToArray();

    void Sidebar()
    {
        var all = catalog.Values.SelectMany(x => x).ToArray();
        Summary.Text = $@"~\AppData\Local\PiLite\state.json · {UiLanguage.T("已启用")} {all.Count(Enabled)}/{all.Length}";
        Vendors.Children.Clear();
        foreach (var (id, models) in catalog)
        {
            string name = id == "openai" ? (Subscription ? "OpenAI (ChatGPT subscription)" : "OpenAI (API)")
                : custom.Find(p => p.Id == id)?.Name ?? id;
            var badge = new TextBlock { Text = $"{models.Count(Enabled)}/{models.Length}", FontSize = 10,
                Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new(6,0,0,0) };
            DockPanel.SetDock(badge, Dock.Right);
            var button = new Button
            {
                Height = 30, Padding = new(8,0,8,0), ToolTip = name, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = id == selected ? Theme.Selected : Brushes.Transparent,
                Content = new DockPanel { Children = {
                    badge, new Icon { Kind = id == "openai" ? "bot" : "chip", Width = 16, Height = 16, Margin = new(0,0,7,0) },
                    new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = Theme.Ink, FontWeight = id == selected ? FontWeights.SemiBold : FontWeights.Normal }
                } }
            };
            button.Click += (_, _) => SelectProvider(id);
            Vendors.Children.Add(button);
        }
        Count.Text = $"{UiLanguage.T("已启用")}  {Current.Count(Enabled)}/{Current.Length}";
        Disable.IsEnabled = Current.Any(Enabled) && all.Count(Enabled) > Current.Count(Enabled);
    }

    void SelectProvider(string id)
    {
        selected = catalog.ContainsKey(id) ? id : catalog.Keys.FirstOrDefault() ?? "";
        if (selected == "") { AddProvider(this, new()); return; }
        Secret.Clear();
        Editor.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible;
        bool openai = selected == "openai";
        bool signedIn = openAIAuth == "oauth";
        bool configured = Current.Length != 0;
        TypeLabel.Text = openai && Subscription ? UiLanguage.T("订阅") : openai || Custom != null ? "API" : "Pi";
        Connection.Text = UiLanguage.T(!openai ? "●  已配置" : login != null ? "等待浏览器登录…" :
            catalogError != null ? "未能连接" : signedIn ? "●  已连接" : configured ? "●  已配置" : "未登录");
        Connection.Foreground = configured && (!openai || login == null) ? Theme.Success : Theme.Muted;
        Default.Visibility = selected != preferred && configured ? Visibility.Visible : Visibility.Collapsed;
        Login.Visibility = openai ? Visibility.Visible : Visibility.Collapsed;
        Login.Content = UiLanguage.T(login != null ? "取消" : signedIn ? "重新登录" : "登录");
        Login.IsEnabled = catalogError == null && (Reload.IsEnabled || login != null);
        Edit.Visibility = Delete.Visibility = Custom != null ? Visibility.Visible : Visibility.Collapsed;
        Search.Clear();
        List.ScrollToTop();
        Sidebar();
        RenderRows();
    }

    void SearchChanged(object sender, TextChangedEventArgs e) => RenderRows();

    void RenderRows()
    {
        SearchHint.Text = Search.Text.Length == 0 ? string.Format(UiLanguage.T("筛选 {0} 个模型…"), Current.Length) : "";
        Rows.Children.Clear();
        var mono = (FontFamily)FindResource("MonoFont");
        foreach (var model in Current)
        {
            string id = model.Id[(model.Id.IndexOf('/') + 1)..];
            if (!(model.Name + " " + id).Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            var check = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = Enabled(model),
                ToolTip = UiLanguage.T("启用") + " " + id, VerticalAlignment = VerticalAlignment.Center };
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) disabled.Remove(model.Id);
                else if (catalog.Values.SelectMany(x => x).Count(Enabled) > 1) disabled.Add(model.Id);
                else check.IsChecked = true;
                Sidebar();
            };
            var size = new TextBox { Width = 78, Height = 24, FontFamily = mono, FontSize = 11, TextAlignment = TextAlignment.Right,
                ToolTip = UiLanguage.T("上下文窗口") + " · " + id, Margin = new(6,0,8,0), Text = windows.GetValueOrDefault(model.Id, "") };
            var hint = new TextBlock { Text = model.ContextWindow?.ToString() ?? UiLanguage.T("默认"), IsHitTestVisible = false,
                Margin = new(0,0,17,0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = mono, Foreground = Theme.Muted, FontSize = 11,
                Visibility = size.Text == "" ? Visibility.Visible : Visibility.Collapsed };
            size.TextChanged += (_, _) =>
            {
                hint.Visibility = size.Text == "" ? Visibility.Visible : Visibility.Collapsed;
                if (size.Text == "") windows.Remove(model.Id);
                else windows[model.Id] = size.Text;
                size.BorderBrush = size.Text == "" || int.TryParse(size.Text, out var n) && n > 0 ? Theme.Line : Theme.Danger;
            };
            var input = new Grid { Children = { size, hint } };
            DockPanel.SetDock(input, Dock.Right);
            DockPanel.SetDock(check, Dock.Right);
            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = {
                new TextBlock { Text = model.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = id, FontFamily = mono, FontSize = 10.5, Foreground = Theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis }
            } };
            Rows.Children.Add(new Border { Height = 45, BorderBrush = Theme.Line, BorderThickness = new(0,0,0,1),
                Child = new DockPanel { Children = { check, input, title } } });
        }
        if (Rows.Children.Count == 0) Rows.Children.Add(new TextBlock { Margin = new(4,14,4,14), Foreground = Theme.Muted,
            TextWrapping = TextWrapping.Wrap, Text = Current.Length > 0 ? UiLanguage.T("未找到匹配的模型。") :
                catalogError == null ? UiLanguage.T("尚无可用模型。") : catalogError + " " + UiLanguage.T("也可点击左下角添加 Provider。") });
    }

    void EnableAll(object sender, RoutedEventArgs e) { disabled.Clear(); Sidebar(); RenderRows(); }
    void EnableGroup(object sender, RoutedEventArgs e) { disabled.ExceptWith(Current.Select(m => m.Id)); Sidebar(); RenderRows(); }
    void DisableGroup(object sender, RoutedEventArgs e) { disabled.UnionWith(Current.Select(m => m.Id)); Sidebar(); RenderRows(); }
    void MakeDefault(object sender, RoutedEventArgs e) { preferred = selected; SelectProvider(selected); }

    void CancelLogin()
    {
        if (login == null || cancelling) return;
        cancelling = true;
        login.StandardInput.Close();
    }

    async void SignIn(object sender, RoutedEventArgs e)
    {
        if (login != null) { CancelLogin(); return; }
        if (openAIAuth == "api_key" && !Dialog.Confirm(UiLanguage.T("登录 ChatGPT 将替换本机 Pi 保存的 OpenAI API 密钥，是否继续？"), "登录")) return;
        var start = new ProcessStartInfo(Agent.Node)
        {
            WorkingDirectory = Agent.Runtime, UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "login.mjs" }, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, Environment = { ["PI_OAUTH_CALLBACK_HOST"] = "127.0.0.1" }
        };
        bool success = false;
        cancelling = false;
        try
        {
            Agent.ConfigureProxy(start, options, true);
            login = Process.Start(start)!;
            login.BeginErrorReadLine();
            Reload.IsEnabled = false;
            SelectProvider(selected);
            // 只接受内置 Pi 的授权地址，不显示或记录登录链接和令牌。
            var url = await login.StandardOutput.ReadLineAsync();
            if (!cancelling && url != null)
            {
                if (!url.StartsWith("https://auth.openai.com/api/accounts/authorize?", StringComparison.Ordinal) ||
                    !Uri.IsWellFormedUriString(url, UriKind.Absolute)) throw new InvalidDataException();
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            }
            await login.WaitForExitAsync();
            success = login.ExitCode == 0 && url != null;
        }
        catch (Exception) { login?.StandardInput.Close(); }
        finally
        {
            login?.Dispose();
            login = null;
            Reload.IsEnabled = true;
        }
        if (!IsLoaded) return;
        if (success) Refresh(this, new());
        else if (selected == "openai" && Details.Visibility == Visibility.Visible)
        {
            SelectProvider(selected);
            if (!cancelling) { Connection.Text = UiLanguage.T("登录失败"); Connection.Foreground = Theme.Danger; }
        }
    }

    void Remove(object sender, RoutedEventArgs e)
    {
        if (!Dialog.Confirm(UiLanguage.T("从 PiLite 移除此供应商？不会注销本机账号或删除历史会话。"), "移除")) return;
        custom.RemoveAll(p => p.Id == selected);
        catalog.Remove(selected);
        disabled.RemoveWhere(id => id.StartsWith(selected + "/"));
        foreach (var key in windows.Keys.Where(id => id.StartsWith(selected + "/")).ToArray()) windows.Remove(key);
        if (selected == preferred) preferred = catalog.Keys.FirstOrDefault() ?? "";
        SelectProvider(preferred);
    }

    void AddProvider(object sender, RoutedEventArgs e) => ShowEditor(null);
    void EditProvider(object sender, RoutedEventArgs e) => ShowEditor(Custom);
    void CancelEdit(object sender, RoutedEventArgs e) => SelectProvider(selected);

    void ShowEditor(Provider? provider)
    {
        editing = provider;
        Details.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
        EditTitle.Text = UiLanguage.T(provider == null ? "添加 Provider" : "编辑 Provider");
        VendorName.Text = provider?.Name ?? "";
        Protocol.SelectedItem = provider?.Api ?? "openai-completions";
        Endpoint.Text = provider?.Endpoint ?? "";
        ModelIds.Text = provider == null ? "" : string.Join(", ", provider.Models);
        Secret.Clear();
        SecretLabel.Text = UiLanguage.T(provider?.ProtectedKey == null ? "API 密钥（本地服务可留空）" : "API 密钥（同一地址留空保留原密钥）");
        Error.Text = "";
        Sidebar();
    }

    void Accept(object sender, RoutedEventArgs e)
    {
        try { StoreProvider(); }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    void StoreProvider()
    {
        string url = Endpoint.Text.Trim().TrimEnd('/');
        var ids = ModelIds.Text.Split([',','，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        if (ids.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
            throw new InvalidDataException("请填写 HTTPS 服务地址和模型 ID。本机服务也可使用 HTTP。");
        var key = Secret.Password.Length > 0 ? Provider.Encrypt(url, Secret.Password) : editing?.Endpoint == url ? editing.ProtectedKey : null;
        string name = string.IsNullOrWhiteSpace(VendorName.Text) ? uri.Host : VendorName.Text.Trim();
        string id = editing?.Id ?? "pilite-" + Guid.NewGuid().ToString("N")[..8];
        var provider = new Provider(id, name, url, (string)Protocol.SelectedItem, ids, key);
        if (editing == null) { custom.Add(provider); preferred = id; }
        else custom[custom.IndexOf(editing)] = provider;
        Register(provider);
        SelectProvider(id);
    }

    public void ApplyTo(Preferences state)
    {
        if (Editor.Visibility == Visibility.Visible && (Endpoint.Text != "" || VendorName.Text != "" || ModelIds.Text != "" || Secret.Password.Length > 0))
            StoreProvider();
        var sizes = new Dictionary<string,int>();
        foreach (var (id, text) in windows)
        {
            if (!int.TryParse(text, out int size) || size <= 0)
                throw new InvalidDataException("上下文窗口须为正整数或留空。");
            sizes[id] = size;
        }
        if (catalog.Values.Any(group => group.Length > 0) && !catalog.Values.SelectMany(x => x).Any(Enabled))
            throw new InvalidDataException("至少需要启用一个模型。");
        if (catalog.TryGetValue(preferred, out var current) && !current.Any(Enabled))
            preferred = catalog.FirstOrDefault(pair => pair.Value.Any(Enabled)).Key ?? preferred;
        if (state.DefaultModel is { } pinned && (!pinned.StartsWith(preferred + "/", StringComparison.Ordinal) || disabled.Contains(pinned)))
            state.DefaultModel = null;
        state.DefaultProvider = preferred;
        state.Providers = [.. custom];
        state.Disabled = [.. disabled];
        state.Windows = sizes;
    }
}
