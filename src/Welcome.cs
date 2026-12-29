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
        if (active == null) return;
        WelcomeProject.Text = ProjectName(active.Root);
        StartButton.ToolTip = active.Root;
    }

    void ChooseProject(object sender, RoutedEventArgs e)
    {
        if (state.Roots.Count == 0) { Pick(sender, e); return; }
        var menu = new ContextMenu { PlacementTarget = StartButton, Placement = PlacementMode.Bottom,
            VerticalOffset = 4, MinWidth = 258, MaxWidth = 360, MaxHeight = 400 };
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
