using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;

namespace PiLite;

public partial class MainWindow
{
    void LoadWelcome(object sender, RoutedEventArgs e)
    {
        Welcome.Loaded -= LoadWelcome;
        UpdateWelcomeProject();
        Input.Focus();
        WelcomeBranch.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = Tree.Branch });
        WelcomeBranchName.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = Tree.BranchName });
        Tree.RevealRequested = () =>
        {
            sidebar = true;
            ShowSide(true);
            ArrangePanes();
        };

        Versions.Text = $"v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        try
        {
            var manifest = Path.Combine(Agent.Runtime, "node_modules", "@earendil-works", "pi-coding-agent", "package.json");
            using var package = JsonDocument.Parse(File.ReadAllBytes(manifest));
            if (package.RootElement.TryGetProperty("version", out var version) && version.GetString() is { Length: > 0 } pi)
                Versions.Text += $"  ·  pi v{pi}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // 本地调试时可能只编译了客户端，未附带 Pi 运行时。
        }
    }

    void UpdateWelcomeProject()
    {
        var root = active is { Independent: false } ? active.Root : null;
        WelcomeProject.Text = root == null ? UiLanguage.T("选择项目") : ProjectName(root);
        StartButton.SetResourceReference(ForegroundProperty, root == null ? "Muted" : "Ink");
        StartButton.ToolTip = root ?? WelcomeProject.Text;
        System.Windows.Automation.AutomationProperties.SetName(StartButton, WelcomeProject.Text);
    }

    bool StartWorkspace()
    {
        try
        {
            var folder = Path.Combine(state.ChatRoot, "workspaces", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff"));
            if (Directory.Exists(folder)) throw new IOException(UiLanguage.T("已存在同名文件或文件夹"));
            SessionFiles.CreatePrivateDirectory(folder);
            Select(folder, newWorkspace: true);
            return active?.Root == folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Notify(UiLanguage.T("无法创建工作区，请检查对话工作目录。") + " " + ex.Message, true);
            return false;
        }
    }

    void ChooseProject(object sender, RoutedEventArgs e)
    {
        if (ProjectSearch.Text.Length == 0) FilterProjects(sender, e);
        else ProjectSearch.Clear();
        ProjectPopup.IsOpen = true;
    }

    void FocusProjectSearch(object sender, EventArgs e) => ProjectSearch.Focus();

    void ProjectKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { ProjectPopup.IsOpen = false; StartButton.Focus(); }
        else if (ProjectSearch.IsKeyboardFocused && ProjectChoices.Children.Count > 0 && e.Key is Key.Enter or Key.Down)
        {
            var first = (Button)ProjectChoices.Children[0];
            if (e.Key == Key.Down) first.Focus();
            else first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        else return;
        e.Handled = true;
    }

    void FilterProjects(object sender, RoutedEventArgs e)
    {
        string query = ProjectSearch.Text.Trim();
        ProjectHint.Visibility = ProjectSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProjectChoices.Children.Clear();
        ProjectActions.Children.Clear();
        void Choice(Panel panel, string icon, string title, string? path, bool selected, Action choose)
        {
            var line = new DockPanel();
            line.Children.Add(new Icon { Kind = icon, Width = 15, Height = 15, Margin = new(0, 0, 8, 0) });
            if (selected)
            {
                var check = new TextBlock { Text = "✓", Margin = new(6, 0, 0, 0) };
                DockPanel.SetDock(check, Dock.Right);
                line.Children.Add(check);
            }
            var label = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis };
            if (path != null && Path.GetFileName(path) != title)
                label.Inlines.Add(new System.Windows.Documents.Run("  " + Path.GetFileName(path)) { Foreground = Theme.Muted });
            line.Children.Add(label);
            var button = new Button { Content = line, Height = 32, Padding = new(10, 0, 10, 0), ToolTip = path,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Foreground = icon == "plus" ? Theme.Muted : Theme.Ink;
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            if (selected) button.Background = Theme.Selected;
            button.Click += (_, _) => { ProjectPopup.IsOpen = false; if (selected) Input.Focus(); else choose(); };
            panel.Children.Add(button);
        }
        foreach (var root in ProjectRoots())
        {
            var name = ProjectName(root);
            if (name.Contains(query, StringComparison.OrdinalIgnoreCase) || root.Contains(query, StringComparison.OrdinalIgnoreCase))
                Choice(ProjectChoices, "folder", name, root, active?.Root == root, () => Select(root));
        }
        if (ProjectChoices.Children.Count > 0)
            ProjectActions.Children.Add(new Border { Height = 1, Background = Theme.Line, Margin = new(9, 4, 9, 4) });
        Choice(ProjectActions, "plus", UiLanguage.T("打开项目…"), null, false, () => Pick(StartButton, e));
        Choice(ProjectActions, "close", UiLanguage.T("不在项目中工作"), null, active == null || active.Independent, () => Select(""));
    }

    void ChooseWorktree(object sender, RoutedEventArgs e) => Tree.SelectTree(sender, e);
}
