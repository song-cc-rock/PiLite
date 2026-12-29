using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PiLite;

internal sealed class FileScrollViewer : ScrollViewer
{
    readonly LinearGradientBrush edges = new(Colors.Transparent, Colors.Transparent, 90);
    ScrollContentPresenter? viewport;
    ScrollBar? bar;

    public FileScrollViewer()
    {
        edges.GradientStops.Insert(1, new GradientStop(Colors.Black, 0));
        edges.GradientStops.Insert(2, new GradientStop(Colors.Black, 1));
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        viewport = GetTemplateChild("PART_ScrollContentPresenter") as ScrollContentPresenter;
        bar = GetTemplateChild("PART_VerticalScrollBar") as ScrollBar;
        if (bar != null)
        {
            bar.Opacity = IsMouseOver || SystemParameters.HighContrast ? 1 : 0;
            bar.MouseEnter += (_, _) => ShowBar(false);
            bar.MouseLeave += (_, _) => ShowBar(true);
            bar.LostMouseCapture += (_, _) => ShowBar(true);
        }
        UpdateEdges();
    }

    // 只遮罩视口，不遮挡滚动条。到达边界时完整显示首行或末行。
    void UpdateEdges()
    {
        if (viewport == null) return;
        if (ScrollableHeight <= 0 || ViewportHeight <= 0 || SystemParameters.HighContrast)
        {
            viewport.OpacityMask = null;
            return;
        }
        var size = Math.Min(20, ViewportHeight / 2);
        var top = Math.Min(size, VerticalOffset);
        var bottom = Math.Min(size, ScrollableHeight - VerticalOffset);
        var stops = edges.GradientStops;
        stops[0].Color = top > 0 ? Colors.Transparent : Colors.Black;
        stops[1].Offset = top / ViewportHeight;
        stops[2].Offset = 1 - bottom / ViewportHeight;
        stops[3].Color = bottom > 0 ? Colors.Transparent : Colors.Black;
        if (viewport.OpacityMask != edges) viewport.OpacityMask = edges;
    }

    protected override void OnScrollChanged(ScrollChangedEventArgs e)
    {
        base.OnScrollChanged(e);
        UpdateEdges();
        if (e.VerticalChange != 0) ShowBar(true);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        ShowBar(false);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ShowBar(true);
    }

    void ShowBar(bool hideSoon)
    {
        if (bar == null) return;
        bar.Opacity = 1;
        bar.BeginAnimation(OpacityProperty, hideSoon && !bar.IsMouseOver && !bar.IsMouseCaptureWithin && !SystemParameters.HighContrast
            ? new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120)) { BeginTime = TimeSpan.FromMilliseconds(500) }
            : null);
    }
}
