using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using static PiLite.UiLanguage;

namespace PiLite;

internal sealed class MarkdownLink : Span
{
    readonly LinkTarget target;
    string Label => new TextRange(ContentStart, ContentEnd).Text;

    public MarkdownLink(LinkTarget target, Run? text = null)
    {
        this.target = target;
        if (text != null) Inlines.Add(text);
        Foreground = Theme.Accent;
        Cursor = Cursors.Hand;
        Focusable = true;
    }

    // 普通文本只识别有目录或行号的文件，避免把类名和域名误当作路径。
    static readonly Regex Reference = new(
        @"(?i:https?)://[^\s<>""，。；！？、（）【】“”‘’]+|" +
        @"(?<![\w:/\\.])(?:(?:[A-Za-z]:)?(?:[\w.\-]*[/\\])+[\w.\-]+\.[a-zA-Z0-9]{1,12}(?:(?:#L|:)\d+(?::\d+)?)?|" +
        @"[\w.\-]+\.[a-zA-Z0-9]{1,12}(?:#L|:)\d+(?::\d+)?)(?![\w/\\])", RegexOptions.CultureInvariant);

    internal static void AddText(InlineCollection items, string text)
    {
        if (text.IndexOfAny(['/', '\\', ':', '#']) < 0) { items.Add(text); return; }
        int start = 0;
        foreach (Match match in Reference.Matches(text))
        {
            string value = match.Value.TrimEnd('.', ',', '!', '?', ':', ';', '\'', ']');
            if (value.EndsWith(')'))
            {
                int excess = value.AsSpan().Count(')') - value.AsSpan().Count('(');
                while (excess-- > 0 && value.EndsWith(')')) value = value[..^1];
            }
            if (LinkTarget.Parse(value) is not { } destination) continue;
            if (match.Index > start) items.Add(text[start..match.Index]);
            items.Add(new MarkdownLink(destination, new Run(value)));
            start = match.Index + value.Length;
        }
        if (start < text.Length) items.Add(text[start..]);
    }

    static MarkdownLink? Find(FlowDocumentScrollViewer view, object? source)
    {
        // 表格使用嵌套文档，避免父子查看器重复打开同一个链接。
        MarkdownLink? found = null;
        for (var node = source as FrameworkContentElement; node != null; node = node.Parent as FrameworkContentElement)
        {
            if (node is MarkdownLink link) found = link;
            if (node is FlowDocument doc) return doc == view.Document ? found : null;
        }
        return null;
    }

    // 保留 FlowDocument 的原生选区和拖拽；只有在同一链接内短按才导航。
    internal static void Attach(FlowDocumentScrollViewer view)
    {
        MarkdownLink? pressed = null, hovered = null;
        Point down = default;
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        Popup? popup = null;
        bool crossingGap = false;
        void Close()
        {
            delay.Stop();
            if (popup != null) popup.IsOpen = false;
            popup = null;
            crossingGap = false;
            if (hovered != null) hovered.TextDecorations = null;
            hovered = null;
        }
        delay.Tick += (_, _) =>
        {
            if (hovered == null || !view.IsVisible || Window.GetWindow(view) is not MainWindow { IsActive: true } owner)
            { Close(); return; }
            // 指针从链接移至卡片时会短暂穿过阴影，不要在这段间隙关闭按钮。
            if (!hovered.IsMouseOver && popup?.Child?.IsMouseOver != true)
            {
                if (popup == null || crossingGap) Close();
                else crossingGap = true;
                return;
            }
            crossingGap = false;
            if (popup != null) return;
            var link = hovered;
            var path = owner.LinkPath(view, link.target);
            var card = new LinkCard(link.target, link.Label, path);
            card.Open.Click += (_, _) => { Close(); owner.OpenLink(link.target, path); };
            Point at = Mouse.GetPosition(view);
            popup = new Popup { Child = card, AllowsTransparency = true, PlacementTarget = view,
                Placement = PlacementMode.Top, PlacementRectangle = new Rect(at.X - 40, at.Y - 12, 1, 24),
                PopupAnimation = PopupAnimation.Fade, IsOpen = true };
        };
        view.Unloaded += (_, _) => Close();
        view.PreviewMouseWheel += (_, _) => Close();
        view.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                var delta = e.GetPosition(view) - down;
                if (Math.Abs(delta.X) > SystemParameters.MinimumHorizontalDragDistance || Math.Abs(delta.Y) > SystemParameters.MinimumVerticalDragDistance)
                    pressed = null;
                return;
            }
            var link = Find(view, e.OriginalSource);
            if (link == hovered || link == null && popup != null) return;
            Close();
            if (link == null) return;
            hovered = link;
            link.TextDecorations = System.Windows.TextDecorations.Underline;
            delay.Start();
        };
        view.PreviewMouseLeftButtonDown += (_, e) =>
        {
            Close();
            pressed = e.ClickCount == 1 ? Find(view, e.OriginalSource) : null;
            down = e.GetPosition(view);
        };
        view.PreviewMouseLeftButtonUp += (_, e) =>
        {
            var link = pressed;
            pressed = null;
            if (link == null || Find(view, view.InputHitTest(e.GetPosition(view))) != link ||
                view.Selection is { IsEmpty: false } || Window.GetWindow(view) is not MainWindow owner) return;
            var path = owner.LinkPath(view, link.target);
            view.Dispatcher.InvokeAsync(() => { if (view.IsVisible) owner.OpenLink(link.target, path); });
        };
        view.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key != Key.Enter || Find(view, e.OriginalSource) is not { } link || Window.GetWindow(view) is not MainWindow owner) return;
            e.Handled = true;
            Close();
            owner.OpenLink(link.target, owner.LinkPath(view, link.target));
        };
        view.PreviewMouseRightButtonUp += (_, e) =>
        {
            Close();
            if (Find(view, e.OriginalSource) is not { } link || Window.GetWindow(view) is not MainWindow owner) return;
            e.Handled = true;
            link.Menu(owner, owner.LinkPath(view, link.target));
        };
    }

    void Menu(MainWindow owner, string? path)
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        void Add(string label, string icon, Action action)
        {
            var item = new MenuItem { Header = T(label), Icon = new Icon { Kind = icon, Width = 14, Height = 14 } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (target.Web != null)
        {
            Add("在默认浏览器中打开", "external", () => owner.OpenLink(target, null));
            Add("复制链接地址", "copy", () => owner.CopyLink(target.Address));
        }
        else if (path != null)
        {
            Add("在 PiLite 中打开", "file", () => owner.OpenLink(target, path));
            Add("在资源管理器中显示", "reveal", () => owner.OpenLink(target, path, true));
            menu.Items.Add(new Separator());
            Add("复制绝对路径", "copy", () => owner.CopyLink(path));
            if (owner.RelativeLinkPath(path) is { } relative) Add("复制相对路径", "copy", () => owner.CopyLink(relative));
        }
        Add("复制链接文字", "copy", () => owner.CopyLink(Label));
        menu.IsOpen = true;
    }
}
