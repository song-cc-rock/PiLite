using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PiLite;

internal sealed partial class ModelPanel : UserControl
{
    readonly Settings settings;
    readonly Preferences options;
    readonly List<Provider> providers;
    readonly HashSet<string> disabled;
    readonly Dictionary<string, string> windows;
    readonly Dictionary<string, ModelInfo[]> catalog = [];
    Dictionary<string, ModelInfo[]> presets = [];
    Dictionary<string, string> auth = [];
    string[] reserved = PresetIds;
    string selected, preferred;
    string? catalogError;
    Process? login;
    bool cancelling, importing, importFailed;
    Provider? editing, draft;
    ModelInfo[] Current => draft == null ? catalog.GetValueOrDefault(selected) ?? [] : [];
    Provider? Selected => draft ?? providers.Find(p => p.Id == selected);
    bool Enabled(ModelInfo model) => !disabled.Contains(model.Id);
    internal int ModelCount(string id) => presets.GetValueOrDefault(id)?.Length ?? 0;

    public ModelPanel(Preferences source, Settings parent)
    {
        InitializeComponent();
        settings = parent;
        options = source;
        providers = [.. source.Providers];
        importing = source.ImportPi;
        disabled = [.. source.Disabled];
        windows = source.Windows.ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
        selected = preferred = source.DefaultProvider;
        Unloaded += (_, _) => CancelLogin();
        Protocol.ItemsSource = new[] { "openai-completions", "openai-responses", "anthropic-messages", "google-generative-ai" };
        Refresh(this, new());
    }

    async void Refresh(object sender, RoutedEventArgs e)
    {
        Add.IsEnabled = Start.IsEnabled = Details.IsEnabled = Vendors.IsEnabled = false;
        EmptyTitle.Text = Connection.Text = UiLanguage.T("正在读取…");
        bool offline = false;
        try
        {
            using var client = new PiAgent {
                Options = new() { Providers = providers, ImportPi = importing, SystemProxy = options.SystemProxy, ProxyUrl = options.ProxyUrl },
                RefreshProvider = sender != this && Selected?.Custom == false ? selected : null
            };
            var data = await client.CatalogAsync();
            offline = data.Offline;
            importFailed = data.ImportFailed;
            auth = data.Auth;
            reserved = data.Reserved ?? PresetIds;
            presets = Groups(data.Builtins);
            var available = Groups(data.Available);
            if (importing && !importFailed)
            {
                foreach (var id in available.Keys.Where(id => providers.All(p => p.Id != id)))
                {
                    bool oauth = auth.GetValueOrDefault(id) == "oauth" && Subscriptions.ContainsKey(id);
                    string name = oauth ? Subscriptions[id] : Keys.GetValueOrDefault(id) ?? id;
                    providers.Insert(0, new(id, name, id, oauth ? "oauth" : "pi", [], null));
                }
                importing = false;
            }
            catalog.Clear();
            foreach (var p in providers) catalog[p.Id] = p.Custom ? CustomModels(p) : available.GetValueOrDefault(p.Id) ?? [];
            catalogError = null;
        }
        catch (Exception ex) { catalogError = ex.Message; }
        Details.IsEnabled = true;
        SelectProvider(selected);
        if (importFailed || offline)
        {
            Connection.Text = EmptyHint.Text = UiLanguage.T(importFailed ? "未能读取旧版 Pi 配置。" : "同步失败，已使用本地目录");
            Connection.Foreground = Theme.Warning;
        }
    }

    static Dictionary<string, ModelInfo[]> Groups(ModelInfo[] models) => ModelInfo.ForDisplay(models)
        .GroupBy(m => m.Id.Split('/')[0]).ToDictionary(g => g.Key, g => g.ToArray());

    static ModelInfo[] CustomModels(Provider p) => p.Models.Select(id => new ModelInfo(p.Id + "/" + id, id, 128000)).ToArray();

    void Sidebar()
    {
        var all = catalog.Values.SelectMany(x => x).ToArray();
        EnableEverything.IsEnabled = all.Any(m => !Enabled(m)) && login == null;
        Summary.Text = $@"~\AppData\Local\PiLite\state.json · {UiLanguage.T("已启用")} {all.Count(Enabled)}/{all.Length}";
        Vendors.Children.Clear();
        foreach (var provider in providers)
        {
            string id = provider.Id;
            var models = catalog.GetValueOrDefault(id) ?? [];
            string name = provider.Custom ? provider.Name : UiLanguage.T(provider.Name);
            var icon = provider.Custom ? new Icon { Kind = "chip", Width = 16, Height = 16 } : ProviderIcon.Create(id, 16);
            icon.Margin = new(0,0,7,0);
            var badge = new TextBlock { Text = $"{models.Count(Enabled)}/{models.Length}", FontSize = 10,
                Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new(6,0,0,0) };
            DockPanel.SetDock(badge, Dock.Right);
            var button = new Button
            {
                Height = 30, Padding = new(8,0,8,0), ToolTip = name, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = id == selected ? Theme.Selected : Brushes.Transparent,
                Content = new DockPanel { Children = {
                    badge, icon,
                    new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = Theme.Ink, FontWeight = id == selected ? FontWeights.SemiBold : FontWeights.Normal }
                } }
            };
            button.Click += (_, _) => { draft = null; SelectProvider(id); };
            Vendors.Children.Add(button);
        }
        Count.Text = $"{UiLanguage.T("已启用")}  {Current.Count(Enabled)}/{Current.Length}";
        Disable.IsEnabled = Current.Any(Enabled) && all.Count(Enabled) > Current.Count(Enabled);
    }

    void SelectProvider(string id)
    {
        if (draft?.Id != id) draft = null;
        selected = draft != null || providers.Any(p => p.Id == id) ? id : providers.FirstOrDefault()?.Id ?? "";
        Secret.Clear();
        Headers.Children.Clear();
        ApiKey.Clear();
        Editor.Visibility = Visibility.Collapsed;
        Empty.Visibility = selected == "" ? Visibility.Visible : Visibility.Collapsed;
        Details.Visibility = selected == "" ? Visibility.Collapsed : Visibility.Visible;
        Add.IsEnabled = Start.IsEnabled = Vendors.IsEnabled = Delete.IsEnabled = Reload.IsEnabled = login == null;
        Sidebar();
        if (Selected is not { } provider)
        {
            EmptyTitle.Text = UiLanguage.T("添加第一个供应商");
            EmptyHint.Text = catalogError ?? UiLanguage.T("登录订阅账号、填写 API Key，或连接自定义端点。");
            return;
        }
        bool oauth = provider.Api == "oauth";
        bool key = provider.Api == "api_key" || provider.Api == "pi" && Keys.ContainsKey(id);
        bool configured = draft == null && Current.Length != 0;
        TypeLabel.Text = oauth ? UiLanguage.T("订阅") : key ? "API KEY" : provider.Custom ? "PROVIDER" : "Pi";
        if (draft != null) TypeLabel.Text = provider.Name + "  ·  " + TypeLabel.Text;
        Connection.Text = UiLanguage.T(login != null ? "等待浏览器登录…" : catalogError != null ? "未能连接" :
            oauth ? configured ? "●  已连接" : "未登录" : configured ? "●  已配置" : "未配置");
        Connection.Foreground = configured && login == null ? Theme.Success : Theme.Muted;
        Default.Visibility = selected != preferred && configured && login == null ? Visibility.Visible : Visibility.Collapsed;
        Login.Visibility = oauth ? Visibility.Visible : Visibility.Collapsed;
        Login.Content = UiLanguage.T(login != null ? "取消" : configured ? "重新登录" : "登录");
        Login.IsEnabled = catalogError == null;
        Edit.Visibility = provider.Custom ? Visibility.Visible : Visibility.Collapsed;
        Delete.Visibility = draft == null ? Visibility.Visible : Visibility.Collapsed;
        KeyForm.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
        if (key)
        {
            string plan = id switch {
                "zai-coding-cn" => "GLM Coding Plan (CN)", "qwen-token-plan-individual-cn" => "Qwen Token Plan (CN, Individual)",
                "minimax-cn" or "xiaomi-token-plan-cn" => provider.Name + " (CN)", _ => provider.Name
            };
            KeyHint.Text = string.Format(UiLanguage.T("输入 {0} 的 API Key，即可启用 {1} 个模型。"), plan, ModelCount(id));
            KeyPlaceholder.Text = configured ? UiLanguage.T("输入新密钥以替换") : "sk-…";
            KeyChanged(this, new());
        }
        ShowUsage(provider, configured);
        ModelList.Visibility = draft == null && login == null ? Visibility.Visible : Visibility.Collapsed;
        if (Search.Text == "") RenderRows(); else Search.Clear();
        List.ScrollToTop();
    }

    internal void Pick(string id, string method, string name)
    {
        if (method == "custom") { ShowEditor(null); return; }
        var existing = providers.Find(p => p.Id == id);
        if (existing?.Api == method || existing?.Api == "pi" && method == "api_key")
        {
            draft = null;
            SelectProvider(id);
            return;
        }
        if (existing != null && !Dialog.Confirm(UiLanguage.T("接入成功后将替换当前供应商的登录方式，是否继续？"), "确定")) return;
        draft = new(id, name, id, method, [], null);
        SelectProvider(id);
        if (method == "oauth") SignIn(Login, new());
        else ApiKey.Focus();
    }

    void SaveProvider(Provider provider)
    {
        int index = providers.FindIndex(p => p.Id == provider.Id);
        if (index < 0) providers.Add(provider);
        else providers[index] = provider;
        if (index < 0 || preferred == "") preferred = provider.Id;
        draft = null;
        selected = provider.Id;
    }

    void LoginSucceeded(string id)
    {
        if (draft != null) SaveProvider(draft);
        Refresh(Login, new());
    }

    void SecretChanged(object sender, RoutedEventArgs e) =>
        SecretHint.Visibility = Secret.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void KeyChanged(object sender, RoutedEventArgs e)
    {
        SaveKey.IsEnabled = !string.IsNullOrWhiteSpace(ApiKey.Password);
        QueryUsage.IsEnabled = draft == null && ApiKey.Password.Length == 0 && Current.Length != 0 && !querying;
        KeyPlaceholder.Visibility = ApiKey.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void AcceptKey(object sender, RoutedEventArgs e)
    {
        try { StoreKey(); }
        catch (Exception ex) { KeyHint.Text = ex.Message; }
    }

    void StoreKey()
    {
        if (Selected is not { } p || !SaveKey.IsEnabled || ModelCount(p.Id) == 0)
            throw new InvalidDataException(UiLanguage.T("请检查密钥和模型目录。"));
        SaveProvider(p with { Api = "api_key", Endpoint = p.Id, ProtectedKey = Provider.Encrypt(p.Id, ApiKey.Password.Trim()) });
        catalog[p.Id] = presets[p.Id];
        SelectProvider(p.Id);
        Refresh(SaveKey, new());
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

    void Remove(object sender, RoutedEventArgs e)
    {
        if (!Dialog.Confirm(UiLanguage.T("从 PiLite 移除此供应商？不会注销本机账号或删除历史会话。"), "移除")) return;
        providers.RemoveAll(p => p.Id == selected);
        catalog.Remove(selected);
        disabled.RemoveWhere(id => id.StartsWith(selected + "/"));
        foreach (var key in windows.Keys.Where(id => id.StartsWith(selected + "/")).ToArray()) windows.Remove(key);
        if (selected == preferred) preferred = catalog.Keys.FirstOrDefault() ?? "";
        SelectProvider(preferred);
    }

    void AddProvider(object sender, RoutedEventArgs e) => settings.OpenPicker();
    void EditProvider(object sender, RoutedEventArgs e)
    {
        try { ShowEditor(Selected); }
        catch (System.Security.Cryptography.CryptographicException) { Dialog.Error("编辑", UiLanguage.T("无法解密请求头。")); }
    }
    void CancelEdit(object sender, RoutedEventArgs e) => SelectProvider(selected);

    void ShowEditor(Provider? provider)
    {
        draft = null;
        editing = provider;
        Empty.Visibility = Visibility.Collapsed;
        VendorId.IsReadOnly = provider != null;
        VendorId.Text = provider?.Id ?? "new-provider";
        CustomEnabled.IsChecked = provider == null || Current.Any(Enabled);
        Headers.Children.Clear();
        if (provider?.ProtectedHeaders != null)
            foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>(provider.Decrypt(provider.ProtectedHeaders))!)
                HeaderRow(key, value);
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
        Editor.ScrollToTop();
        VendorId.Focus();
        VendorId.SelectAll();
        Sidebar();
    }

    void Accept(object sender, RoutedEventArgs e)
    {
        try { StoreProvider(); }
        catch (Exception ex) { Error.Text = ex.Message; }
    }

    void AddHeaderRow(object sender, RoutedEventArgs e) => HeaderRow("", "");

    void HeaderRow(string name, string value)
    {
        var key = new TextBox { Text = name, Width = 160, ToolTip = UiLanguage.T("名称"), Margin = new(0,0,6,0) };
        var secret = new PasswordBox { Password = value, Padding = new(8,0,8,0), VerticalContentAlignment = VerticalAlignment.Center };
        var remove = new Button { Content = new Icon { Kind = "close" }, Width = 30, ToolTip = UiLanguage.T("删除") };
        DockPanel.SetDock(remove, Dock.Right);
        var row = new DockPanel { Margin = new(0,0,0,7), Children = { key, remove, secret } };
        remove.Click += (_, _) => Headers.Children.Remove(row);
        Headers.Children.Add(row);
        if (name == "") { key.Focus(); key.BringIntoView(); }
    }

    void StoreProvider()
    {
        string id = VendorId.Text.Trim();
        if (!Regex.IsMatch(id, @"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$") || editing == null &&
            (reserved.Contains(id, StringComparer.OrdinalIgnoreCase) || providers.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException(UiLanguage.T("Provider ID 无效或已被占用。"));
        string url = Endpoint.Text.Trim().TrimEnd('/');
        var ids = ModelIds.Text.Split([',','，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
        if (ids.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
            throw new InvalidDataException(UiLanguage.T("请填写 HTTPS 服务地址和模型 ID。本机服务也可使用 HTTP。"));
        if (editing?.ProtectedHeaders != null && editing.Endpoint != url && Headers.Children.Count != 0)
            throw new InvalidDataException(UiLanguage.T("更换服务地址前，请先移除原请求头。"));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DockPanel row in Headers.Children)
        {
            string header = ((TextBox)row.Children[0]).Text.Trim(), value = ((PasswordBox)row.Children[2]).Password;
            if (!Regex.IsMatch(header, "^[A-Za-z0-9_-]+$") || string.IsNullOrWhiteSpace(value) ||
                value.Any(char.IsControl) || !headers.TryAdd(header, value))
                throw new InvalidDataException(UiLanguage.T("请检查请求头名称、重复项和内容。"));
        }
        var key = Secret.Password.Length > 0 ? Provider.Encrypt(url, Secret.Password) : editing?.Endpoint == url ? editing.ProtectedKey : null;
        string name = string.IsNullOrWhiteSpace(VendorName.Text) ? id : VendorName.Text.Trim();
        var provider = new Provider(id, name, url, (string)Protocol.SelectedItem, ids, key,
            headers.Count == 0 ? null : Provider.Encrypt(url, JsonSerializer.Serialize(headers)));
        SaveProvider(provider);
        catalog[id] = CustomModels(provider);
        if (CustomEnabled.IsChecked != true) disabled.UnionWith(Current.Select(m => m.Id));
        else if (!Current.Any(Enabled)) disabled.ExceptWith(Current.Select(m => m.Id));
        SelectProvider(id);
    }

    public void ApplyTo(Preferences state)
    {
        if (login != null || (!Details.IsEnabled && presets.Count == 0) || (importing && !importFailed))
            throw new InvalidOperationException(catalogError ?? UiLanguage.T("正在读取…"));
        if (importing && !Dialog.Confirm(UiLanguage.T("旧版 Pi 配置读取失败。跳过导入并保存当前列表？"), "保存"))
            throw new InvalidOperationException(UiLanguage.T("未能读取旧版 Pi 配置。"));
        if (KeyForm.Visibility == Visibility.Visible && Details.Visibility == Visibility.Visible && (ApiKey.Password.Length > 0 || draft != null)) StoreKey();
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
        if (!catalog.TryGetValue(preferred, out var current) || !current.Any(Enabled))
            preferred = catalog.FirstOrDefault(pair => pair.Value.Any(Enabled)).Key ?? providers.FirstOrDefault()?.Id ?? "";
        if (state.DefaultModel is { } pinned && (!pinned.StartsWith(preferred + "/", StringComparison.Ordinal) ||
            disabled.Contains(pinned) || preferred is "openai" or "openai-codex" && pinned.EndsWith("-healthcare", StringComparison.Ordinal)))
            state.DefaultModel = null;
        state.DefaultProvider = preferred;
        state.Providers = [.. providers];
        state.ImportPi = false;
        state.Disabled = [.. disabled];
        state.Windows = sizes;
    }
}
