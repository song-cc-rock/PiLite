using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PiLite;

internal sealed class LineNumbers : FrameworkElement
{
    public TextBox Editor { get; set; } = null!;

    protected override void OnRender(DrawingContext context)
    {
        if (!Editor.IsVisible || !Editor.IsArrangeValid) return;
        int first = Editor.GetCharacterIndexFromPoint(new(0, Editor.Padding.Top), true);
        if (first < 0) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var type = new Typeface(Editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        // 指定行高后，TextBox 的视觉行索引仍按默认字体行距推算。按实际字符位置对齐，换行续段不重复编号。
        string text = Editor.Text;
        int start = text.AsSpan(0, first).LastIndexOf('\n') + 1;
        int number = text.AsSpan(0, start).Count('\n') + 1;
        context.PushClip(new RectangleGeometry(new Rect(0, Editor.Padding.Top, ActualWidth, Editor.ViewportHeight)));
        while (start <= text.Length)
        {
            var rect = Editor.GetRectFromCharacterIndex(start);
            if (rect.IsEmpty || rect.Top >= ActualHeight) break;
            var label = new FormattedText((number++).ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                type, 12, Theme.Muted, dpi);
            context.DrawText(label, new(ActualWidth - label.Width - 8, rect.Top + (rect.Height - label.Height) / 2));
            start = text.IndexOf('\n', start) + 1;
            if (start == 0) break;
        }
        context.Pop();
    }
}
