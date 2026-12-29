using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PiLite;

public partial class MainWindow
{
    string? pendingModel;
    string? SelectedModel => active == null ? pendingModel ?? state.DefaultModel : active.Model;
    bool showAll;
    ModelInfo[] matches = [];
    Task<ModelInfo[]>? catalogRequest;

    void ResetModelCatalog()
    {
        catalog = [];
        catalogRequest = null;
    }

    void RefreshModelName()
    {
        if (SelectedModel is not { } id) { ModelName.Text = "Pi  ·  " + UiLanguage.T("选择模型"); return; }
        var name = catalog.FirstOrDefault(m => m.Id == id)?.Name;
        ModelName.Text = string.IsNullOrWhiteSpace(name) ? id[(id.IndexOf('/') + 1)..] : name;
        if (catalog.Length == 0 && catalogRequest == null && agent == null &&
            !state.Providers.Any(p => p.Custom && id.StartsWith(p.Id + "/", StringComparison.Ordinal)))
            _ = LoadModelCatalog();
    }

    // 按钮和选择器共用一次本机只读查询，设置变更或会话目录已返回时丢弃旧结果。
    async Task<string?> LoadModelCatalog()
    {
        var request = catalogRequest ??= Task.Run(async () =>
        {
            using var client = new PiAgent { Options = state };
            return ModelInfo.ForDisplay((await client.CatalogAsync()).Available);
        });
        ModelInfo[] local = [];
        string? error = null;
        try { local = await request; }
        catch (Exception ex) { error = ex.Message; }
        if (request == catalogRequest && catalog.Length == 0)
        {
            catalog = [.. local, .. state.Providers.Where(p => p.Custom).SelectMany(p => p.Models.Select(id => new ModelInfo(p.Id + "/" + id, id, null)))];
            RefreshModelName();
        }
        return error;
    }

    async void SelectModel(object sender, RoutedEventArgs e)
    {
        if (!Model.IsEnabled || ModelPopup.IsOpen) return;
        if (reconnect) Disconnect();
        ModelSearch.Clear();
        showAll = SelectedModel != null && state.Disabled.Contains(SelectedModel);
        ModelPopup.IsOpen = true;
        ModelSearch.Focus();
        if (catalog.Length == 0)
        {
            ModelRows.ItemsSource = null;
            matches = [];
            ModelScope.Visibility = ManageModels.Visibility = Visibility.Collapsed;
            ModelNotice.Visibility = Visibility.Visible;
            if (!state.HasProviders)
            {
                ModelNotice.Text = UiLanguage.T("登录订阅账号、填写 API Key，或连接自定义端点。");
                ManageModels.Visibility = Visibility.Visible;
                return;
            }
            ModelNotice.Text = UiLanguage.T("正在读取…");
            var session = active;
            if (catalogRequest?.IsCompleted == true) catalogRequest = null;
            var error = await LoadModelCatalog();
            if (!ModelPopup.IsOpen || session != active || agent != null) return;
            if (catalog.Length == 0)
            {
                ModelNotice.Text = error ?? UiLanguage.T("尚无可用模型。");
                ManageModels.Visibility = Visibility.Visible;
                return;
            }
        }
        ModelScope.Visibility = catalog.Any(m => state.Disabled.Contains(m.Id)) ? Visibility.Visible : Visibility.Collapsed;
        if (catalog.All(m => state.Disabled.Contains(m.Id))) showAll = true;
        ManageModels.Visibility = Visibility.Collapsed;
        FilterModels();
    }

    void FilterModels(object? sender = null, TextChangedEventArgs? e = null)
    {
        ModelHint.Visibility = ModelSearch.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        if (!ModelPopup.IsOpen || catalog.Length == 0) return;
        ScopedModels.Background = showAll ? null : Theme.Selected;
        AllModels.Background = showAll ? Theme.Selected : null;
        string Vendor(ModelInfo m)
        {
            var key = m.Id.Split('/', 2)[0];
            return state.Providers.Find(p => p.Id == key)?.Name ?? key;
        }
        var query = ModelSearch.Text.Trim();
        matches = catalog.Where(m => (showAll || !state.Disabled.Contains(m.Id)) &&
            $"{m.Name} {m.Id} {Vendor(m)}".Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        var multiple = matches.Select(m => m.Id.Split('/', 2)[0]).Distinct().Skip(1).Any();
        ModelRows.ItemsSource = matches.Select(m => new
        {
            Model = m, Vendor = multiple ? Vendor(m) : "",
            Check = m.Id == SelectedModel ? "✓" : "",
            Weight = m.Id == SelectedModel ? FontWeights.SemiBold : FontWeights.Normal,
            CanPin = state.Disabled.Contains(m.Id) ? Visibility.Hidden : Visibility.Visible,
            Star = state.DefaultModel == m.Id ? "★" : "☆"
        }).ToArray();
        ModelNotice.Text = UiLanguage.T("未找到匹配的模型。");
        ModelNotice.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Length > 0) HighlightModel(Math.Max(0, Array.FindIndex(matches, m => m.Id == SelectedModel)));
    }

    void HighlightModel(int index)
    {
        ModelRows.SelectedIndex = index;
        ModelRows.ScrollIntoView(ModelRows.SelectedItem);
    }

    void ChangeScope(object sender, RoutedEventArgs e)
    {
        showAll = sender == AllModels;
        FilterModels();
        ModelSearch.Focus();
    }

    void ModelKeys(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Tab when ModelScope.IsVisible: ChangeScope(showAll ? ScopedModels : AllModels, e); break;
            case Key.Down or Key.Up when matches.Length > 0:
                HighlightModel((ModelRows.SelectedIndex + matches.Length + (e.Key == Key.Down ? 1 : -1)) % matches.Length);
                break;
            case Key.Enter when ModelRows.SelectedIndex >= 0: ChooseModel(matches[ModelRows.SelectedIndex], false); break;
            case Key.Escape: ModelPopup.IsOpen = false; Model.Focus(); break;
            default: return;
        }
        e.Handled = true;
    }

    void OpenModelSettings(object sender, RoutedEventArgs e)
    {
        ModelPopup.IsOpen = false;
        ShowSettings(Model, e);
    }

    void PickModel(object sender, RoutedEventArgs e) => ChooseModel((ModelInfo)((Button)sender).Tag, false);
    void PinModel(object sender, RoutedEventArgs e) => ChooseModel((ModelInfo)((Button)sender).Tag, true);

    void ChooseModel(ModelInfo model, bool pin)
    {
        ModelPopup.IsOpen = false;
        if (!Model.IsEnabled) return;
        if (pin)
        {
            state.DefaultModel = model.Id;
            state.DefaultProvider = model.Id.Split('/', 2)[0];
        }
        if (active == null) pendingModel = model.Id;
        else
        {
            if (active.Model != model.Id) active.Effort = null;
            active.Model = model.Id;
            active.OutsideScope = state.Disabled.Contains(model.Id);
        }
        Notify("");
        if (pin || active != null && state.Sessions.Contains(active)) SaveState();
        UpdateControls();
        if (active != null) Input.Focus();
    }
}
