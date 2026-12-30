using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PiLite;

public partial class MainWindow
{
    readonly Dictionary<string, (string Name, string Input, long Start)> runningTools = [];
    DispatcherTimer? toolTimer;

    static (string Name, string Input, long Start) ToolInfo(string detail)
    {
        var parts = detail.Split('\n', 2);
        return (parts[0], parts[1], Stopwatch.GetTimestamp());
    }

    void StartTool(string id, string detail)
    {
        if (!busy || Status.Text == UiLanguage.T("正在停止…")) return;
        var tool = ToolInfo(detail);
        if (runningTools.TryGetValue(id, out var previous)) tool.Start = previous.Start;
        runningTools[id] = tool;
        StartToolTimer(tool.Name == "Agent");
    }

    void StartToolTimer(bool refreshAgents = true)
    {
        toolTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => ShowToolProgress(), Dispatcher);
        if (refreshAgents) DrawSubagents();
        ShowToolProgress();
    }

    void DrawSubagents()
    {
        var expanded = SubagentRows.Children.OfType<DockPanel>().Where(row => ((Expander)row.Children[1]).IsExpanded)
            .Select(row => (string)row.Tag).ToHashSet();
        SubagentRows.Children.Clear();
        foreach (var (id, tool) in runningTools.Where(p => p.Value.Name == "Agent"))
        {
            var lines = tool.Input.Split('\n', 2);
            var stop = new Button { Content = UiLanguage.T("停止"), Padding = new(8, 3, 8, 3) };
            DockPanel.SetDock(stop, Dock.Right);
            stop.Click += async (_, _) => {
                if (agent == null || !runningTools.ContainsKey(id)) return;
                try { await agent.StopSubagent(id); }
                catch (Exception ex) { Notify(ex.Message, true); }
            };
            var label = new TextBlock { Text = lines[0], TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = lines[0], Foreground = Theme.Ink };
            var view = new Expander { Header = label, IsExpanded = expanded.Contains(id), Foreground = Theme.Muted,
                Content = new TextBlock { Text = tool.Input, TextWrapping = TextWrapping.Wrap, Margin = new(22, 4, 0, 4) } };
            SubagentRows.Children.Add(new DockPanel { Tag = id, Background = Theme.Paper, Margin = new(6, 0, 6, 4),
                Children = { stop, view } });
        }
    }

    void EndTool(string id)
    {
        if (!runningTools.Remove(id, out var tool)) return;
        if (runningTools.Count == 0) ClearTools();
        else if (tool.Name == "Agent") DrawSubagents();
        ShowToolProgress();
    }

    void ClearTools()
    {
        toolTimer?.Stop();
        toolTimer = null;
        runningTools.Clear();
        SubagentRows.Children.Clear();
    }

    void ShowToolProgress()
    {
        if (!busy || Status.Foreground == Theme.Danger || Status.Text == UiLanguage.T("正在停止…")) return;
        if (runningTools.Count == 0) { Notify(UiLanguage.T("等待模型响应…")); return; }
        var tool = runningTools.Values.MinBy(t => (t.Name is not ("bash" or "powershell"), t.Start));
        var elapsed = Stopwatch.GetElapsedTime(tool.Start).ToString(@"hh\:mm\:ss");
        var label = string.Format(UiLanguage.T("正在执行 {0}"), tool.Name) + " · " + elapsed;
        if (runningTools.Count > 1) label += " · " + string.Format(UiLanguage.T("{0} 个工具并行"), runningTools.Count);
        var summary = tool.Name == "Agent" ? "" : tool.Input.Length > 96 ? tool.Input[..96] + "…" : tool.Input;
        Notify(summary.Length == 0 ? label : label + "  " + summary);
        if (tool.Input.Length != 0) Status.ToolTip = tool.Input;
    }
}
