using System.Diagnostics;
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
        runningTools[id] = ToolInfo(detail);
        StartToolTimer();
    }

    void StartToolTimer()
    {
        toolTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => ShowToolProgress(), Dispatcher);
        ShowToolProgress();
    }

    void EndTool(string id)
    {
        if (!runningTools.Remove(id)) return;
        if (runningTools.Count == 0) ClearTools();
        ShowToolProgress();
    }

    void ClearTools()
    {
        toolTimer?.Stop();
        toolTimer = null;
        runningTools.Clear();
    }

    void ShowToolProgress()
    {
        if (!busy || Status.Foreground == Theme.Danger || Status.Text == UiLanguage.T("正在停止…")) return;
        if (runningTools.Count == 0) { Notify(UiLanguage.T("等待模型响应…")); return; }
        var tool = runningTools.Values.MinBy(t => (t.Name is not ("bash" or "powershell"), t.Start));
        var elapsed = Stopwatch.GetElapsedTime(tool.Start).ToString(@"hh\:mm\:ss");
        var label = string.Format(UiLanguage.T("正在执行 {0}"), tool.Name) + " · " + elapsed;
        if (runningTools.Count > 1) label += " · " + string.Format(UiLanguage.T("{0} 个工具并行"), runningTools.Count);
        var summary = tool.Input.Length > 96 ? tool.Input[..96] + "…" : tool.Input;
        Notify(summary.Length == 0 ? label : label + "  " + summary);
        if (tool.Input.Length != 0) Status.ToolTip = tool.Input;
    }
}
