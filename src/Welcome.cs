using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        WelcomeProject.Text = active == null ? UiLanguage.T("独立工作区") : ProjectName(active.Root);
        StartButton.ToolTip = active?.Root ?? state.ChatRoot;
    }

    bool StartWorkspace()
    {
        try
        {
            var folder = Path.Combine(state.ChatRoot, "workspaces", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss-fff"));
            if (Directory.Exists(folder)) throw new IOException(UiLanguage.T("已存在同名文件或文件夹"));
            SessionFiles.CreatePrivateDirectory(folder);
            state.Roots.Insert(0, folder);
            Select(folder);
            if (active?.Root != folder) return false;
            active.Independent = true;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Notify(UiLanguage.T("无法创建工作区，请检查对话工作目录。") + " " + ex.Message, true);
            return false;
        }
    }

    void ChooseProject(object sender, RoutedEventArgs e)
    {
        if (state.Roots.Count == 0) { Pick(sender, e); return; }
        var menu = new ContextMenu { PlacementTarget = StartButton, Placement = PlacementMode.Bottom,
            VerticalOffset = 4, MinWidth = 258, MaxWidth = 360, MaxHeight = 400 };
        var independent = new MenuItem { Header = UiLanguage.T("独立工作区"), ToolTip = state.ChatRoot,
            IsChecked = active == null, IsEnabled = active != null, Icon = active == null ? null : new Icon { Kind = "plus" } };
        independent.Click += (_, _) => Select("");
        menu.Items.Add(independent);
        menu.Items.Add(new Separator());
        foreach (var root in state.Roots.OrderByDescending(state.PinnedRoots.Contains))
        {
            bool selected = root == active?.Root;
            var name = ProjectName(root);
            var item = new MenuItem
            {
                Header = new StackPanel { Children = {
                    new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = root, FontSize = 11, Foreground = Theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis }
                } },
                Icon = selected ? null : new Icon { Kind = "folder" }, ToolTip = root, IsChecked = selected, IsEnabled = !selected
            };
            ToolTipService.SetShowOnDisabled(item, true);
            System.Windows.Automation.AutomationProperties.SetName(item, $"{name}  {root}");
            item.Click += (_, _) => Select(root);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var open = new MenuItem { Icon = new Icon { Kind = "folderPlus" }, Header = UiLanguage.T("打开其他项目…") };
        open.Click += Pick;
        menu.Items.Add(open);
        menu.IsOpen = true;
    }

    void ChooseWorktree(object sender, RoutedEventArgs e) => Tree.SelectTree(sender, e);
}
