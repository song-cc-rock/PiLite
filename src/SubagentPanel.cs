using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using static PiLite.UiLanguage;

namespace PiLite;

internal sealed partial class Settings
{
    SubagentSettings? agentDraft;
    internal string[] AgentModels = [];
    internal bool Independent;

    FrameworkElement AgentEditor()
    {
        var draft = agentDraft ??= SubagentSettings.Copy(options.Subagents);
        var key = Independent ? null : root?.ToUpperInvariant();
        var panel = new DockPanel();
        var list = new StackPanel { Margin = new(8, 10, 8, 10) };
        var details = new ScrollViewer { Padding = new(20, 12, 20, 18), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var current = key != null ? draft.For(key) : draft.Global;
        var role = current.Roles[0];
        TextBlock Label(string text) => new() { Text = T(text), Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center };
        Button ActionButton(string text, Action click)
        {
            var b = new Button { Content = T(text), Padding = new(9, 5, 9, 5), Margin = new(3, 0, 3, 0) };
            b.Click += (_, _) => click();
            return b;
        }
        CheckBox Toggle(string title, bool on, Action<bool> change)
        {
            var box = new CheckBox { Style = (Style)FindResource("SettingSwitch"), Content = T(title), IsChecked = on, Margin = new(8, 0, 0, 0) };
            box.Click += (_, _) => change(box.IsChecked == true);
            return box;
        }
        StackPanel Field(string title, FrameworkElement input) => new() { Margin = new(0, 10, 10, 0), Children = {
            new Border { Child = Label(title), Margin = new(0, 0, 0, 5) }, input } };
        TextBox Edit(string value, Action<string> set, bool locked = false, bool multi = false)
        {
            var input = new TextBox { Text = value, Padding = new(8, 6, 8, 6), IsReadOnly = locked,
                Background = locked ? Theme.Paper : Theme.Surface, MaxLength = multi ? 8000 : 240,
                TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, AcceptsReturn = multi,
                Height = multi ? 118 : 32, VerticalScrollBarVisibility = multi ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden };
            input.TextChanged += (_, _) => set(input.Text.Trim());
            return input;
        }
        ComboBox Select(string value, IEnumerable<string> choices, Action<string> change)
        {
            var combo = new ComboBox { Height = 30, Padding = new(6, 3, 6, 3), ItemsSource = new[] { T("默认") }.Concat(choices).Append(value).Where(s => s.Length > 0).Distinct().ToArray(),
                SelectedItem = value == "" ? T("默认") : value };
            combo.SelectionChanged += (_, _) => change(combo.SelectedIndex <= 0 ? "" : (string)combo.SelectedItem);
            return combo;
        }
        void Add(SubagentRole? source)
        {
            int n = 1;
            while (current.Roles.Any(r => r.Id == "agent-" + n)) n++;
            var next = source == null ? new SubagentRole() : SubagentSettings.Copy(source);
            next.Id = "agent-" + n;
            next.Name = source == null ? next.Id : source.Label + " " + n;
            if (source != null) { next.Description = source.Text(source.Description); next.Prompt = source.Text(source.Prompt); }
            current.Roles.Add(next);
            Show(next);
        }
        void DrawList()
        {
            list.Children.Clear();
            foreach (var group in current.Roles.GroupBy(r => r.BuiltIn))
            {
                list.Children.Add(new Border { Child = Label(group.Key ? "内置" : "自定义"), Padding = new(8, 8, 0, 6) });
                foreach (var item in group)
                {
                    var button = new Button { Height = 32, Padding = new(9, 0, 9, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Content = new DockPanel { Children = {
                            new Border { Width = 7, Height = 7, CornerRadius = new(4), Background = item.Enabled ? Theme.Accent : Theme.Line, Margin = new(0, 0, 9, 0) },
                            new TextBlock { Text = item.Label, Foreground = Theme.Ink, TextTrimming = TextTrimming.CharacterEllipsis } } } };
                    if (item == role) button.Background = Theme.Selected;
                    AutomationProperties.SetName(button, item.Label);
                    button.Click += (_, _) => Show(item);
                    list.Children.Add(button);
                }
            }
        }
        void Show(SubagentRole selected)
        {
            role = selected;
            DrawList();
            var locked = current.Roles.IndexOf(role) < 3;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (!locked) actions.Children.Add(ActionButton("删除", () => { current.Roles.Remove(selected); Show(current.Roles[0]); }));
            actions.Children.Add(ActionButton("创建副本", () => Add(selected)));
            actions.Children.Add(Toggle("启用", role.Enabled, on => { selected.Enabled = on; DrawList(); }));
            var tools = new WrapPanel();
            foreach (var tool in new[] { "read", "grep", "find", "ls", "edit", "write", "bash", "web_search", "web_fetch" })
            {
                var box = new CheckBox { Content = tool, IsChecked = role.Tools.Contains(tool), Margin = new(0, 5, 14, 5),
                    IsEnabled = role.Id is not ("plan" or "explore") || tool is "read" or "grep" or "find" or "ls" };
                box.Click += (_, _) => { if (box.IsChecked == true) selected.Tools.Add(tool); else selected.Tools.Remove(tool); };
                tools.Children.Add(box);
            }
            details.Content = new StackPanel { Children = {
                actions,
                new UniformGrid { Columns = 2, Children = {
                    Field("子代理 ID", Edit(role.Id, v => selected.Id = v, locked)),
                    Field("显示名称", Edit(role.Label, v => { selected.Name = v; DrawList(); }, locked)) } },
                Field("描述", Edit(role.Text(role.Description), v => selected.Description = v, locked)),
                Field("系统指令", Edit(role.Text(role.Prompt), v => selected.Prompt = v, locked, true)),
                new UniformGrid { Columns = 2, Children = {
                    Field("模型", Select(role.Model, AgentModels, v => selected.Model = v)),
                    Field("思考强度", Select(role.Effort, ["off", "minimal", "low", "medium", "high", "xhigh"], v => selected.Effort = v)) } },
                Field("工具", tools) } };
            details.ScrollToTop();
        }
        var header = new DockPanel { Margin = new(16, 8, 16, 8) };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        void Refresh()
        {
            header.Children.Clear();
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(controls, Dock.Right);
            header.Children.Add(controls);
            if (key != null)
            {
                bool project = draft.Projects.ContainsKey(key);
                controls.Children.Add(ActionButton(project ? "恢复全局配置" : "为此项目单独配置", () => {
                    if (project) draft.Projects.Remove(key); else draft.Projects[key] = SubagentSettings.Copy(draft.Global);
                    current = draft.For(key);
                    Refresh();
                }));
            }
            controls.Children.Add(Label("并发子代理数"));
            var limit = new ComboBox { ItemsSource = Enumerable.Range(1, 10), SelectedItem = current.Limit, Width = 58, Height = 28, Margin = new(8, 0, 0, 0) };
            limit.SelectionChanged += (_, _) => current.Limit = (int)limit.SelectedItem;
            controls.Children.Add(limit);
            var scope = current == draft.Global ? T("全局") : T("项目");
            var toggle = Toggle("启用 PiLite 内置子代理", current.Enabled, value => current.Enabled = value);
            toggle.Content = scope + " · " + toggle.Content;
            if (current != draft.Global) toggle.ToolTip = root;
            header.Children.Add(toggle);
            Show(current.Roles[0]);
        }
        var add = ActionButton("＋  新建子代理", () => Add(null));
        add.Height = 42;
        DockPanel.SetDock(add, Dock.Bottom);
        panel.Children.Add(new Border { Width = 218, Background = Theme.Paper, BorderThickness = new(0, 1, 1, 0), BorderBrush = Theme.Line,
            Child = new DockPanel { Children = { add, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } } });
        panel.Children.Add(new Border { BorderThickness = new(0, 1, 0, 0), BorderBrush = Theme.Line, Child = details });
        Refresh();
        return panel;
    }
}
