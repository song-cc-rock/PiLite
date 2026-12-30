using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Md = Markdig.Extensions.Tables;

namespace PiLite;

internal static class Markdown
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml().UsePipeTables().Build();

    public sealed class Streaming
    {
        public FlowDocumentScrollViewer View { get; } = Render("");
        readonly StringBuilder text = new();
        DispatcherTimer? pending;
        MarkdownDocument? previous;

        public void Append(string delta)
        {
            text.Append(delta);
            // 首段立即显示，后续片段合并刷新，避免每个字都触发文档排版。
            if (previous == null) Flush();
            else pending ??= new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background,
                (_, _) => Flush(), View.Dispatcher);
        }

        public void Stop()
        {
            pending?.Stop();
            pending = null;
        }

        public void Flush()
        {
            if (pending == null && previous != null) return;
            Stop();
            var current = Markdig.Markdown.Parse(text.ToString(), Pipeline);
            var blocks = View.Document.Blocks;
            // 末块可能从段落变为表格，保留前面位置和类型未变的完整块。
            int keep = 0;
            if (previous != null && previous.Count == blocks.Count)
                while (keep < previous.Count - 1 && keep < current.Count - 1 &&
                    previous[keep].Span.Equals(current[keep].Span) && previous[keep].GetType() == current[keep].GetType())
                    keep++;
            while (blocks.Count > keep) blocks.Remove(blocks.LastBlock);
            AddBlocks(current.Skip(keep), blocks);
            previous = current;
        }
    }

    public static FlowDocumentScrollViewer Render(string text)
    {
        var view = Viewer(14);
        view.SetResourceReference(FlowDocumentScrollViewer.ZoomProperty, "ChatZoom");
        AddBlocks(Markdig.Markdown.Parse(text, Pipeline), view.Document.Blocks);
        // 内层文档只横滚，纵向滚轮交给整个聊天记录。
        view.PreviewMouseWheel += (_, e) =>
        {
            if (VisualTreeHelper.GetParent(view) is not UIElement parent) return;
            e.Handled = true;
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                { RoutedEvent = Mouse.MouseWheelEvent });
        };
        return view;
    }

    static FlowDocumentScrollViewer Viewer(double size)
    {
        var view = new FlowDocumentScrollViewer
        {
            IsToolBarVisible = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Document = new FlowDocument
            {
                Foreground = Theme.Ink, PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left,
                FontSize = size, LineHeight = size * 1.7, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            }
        };
        // FlowDocument 自带 Georgia，显式跟随外层界面字体。
        view.Document.SetResourceReference(FlowDocument.FontFamilyProperty, "UIFont");
        view.Document.SetResourceReference(FlowDocument.FontWeightProperty, "UIWeight");
        MarkdownLink.Attach(view);
        return view;
    }

    static void AddBlocks(IEnumerable<Markdig.Syntax.Block> source, BlockCollection blocks, double size = 14)
    {
        foreach (var item in source)
        {
            System.Windows.Documents.Block block;
            switch (item)
            {
                case CodeBlock code:
                    block = new BlockUIContainer(Code(code.Lines.ToString()));
                    break;
                case Md.Table table:
                    block = new BlockUIContainer(GridTable(table));
                    break;
                case ListBlock list:
                    var entries = new System.Windows.Documents.List
                    {
                        MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Padding = new Thickness(24, 0, 0, 0)
                    };
                    if (int.TryParse(list.OrderedStart, out int start) && start > 0) entries.StartIndex = start;
                    foreach (ListItemBlock child in list)
                    {
                        var entry = new ListItem { Margin = new Thickness(0, 0, 0, 4) };
                        AddBlocks(child, entry.Blocks, size);
                        entries.ListItems.Add(entry);
                    }
                    block = entries;
                    break;
                case QuoteBlock quote:
                    var section = new Section { BorderBrush = Theme.Line, BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(12, 0, 0, 0) };
                    AddBlocks(quote, section.Blocks, size);
                    block = section;
                    break;
                case ThematicBreakBlock:
                    block = new BlockUIContainer(new Border { Height = 1, Background = Theme.Line });
                    break;
                case LeafBlock { Inline: { } inline }:
                    var paragraph = new Paragraph();
                    if (item is HeadingBlock heading)
                    {
                        paragraph.FontWeight = FontWeights.Bold;
                        paragraph.FontSize = heading.Level switch { 1 => 21, 2 => 18, 3 => 16, _ => 14 };
                        paragraph.LineHeight = paragraph.FontSize * 1.5;
                    }
                    AddInlines(inline, paragraph.Inlines, item is HeadingBlock ? paragraph.FontSize : size);
                    block = paragraph;
                    break;
                default:
                    continue;
            }
            block.Margin = new Thickness(0, blocks.Count == 0 ? 0 : 8, 0, 0);
            blocks.Add(block);
        }
    }

    static void AddInlines(ContainerInline source, InlineCollection target, double size, bool allowLinks = true)
    {
        foreach (var item in source)
        {
            switch (item)
            {
                case LiteralInline literal:
                    if (allowLinks) MarkdownLink.AddText(target, literal.Content.ToString());
                    else target.Add(literal.Content.ToString());
                    break;
                case HtmlEntityInline entity: target.Add(entity.Transcoded.ToString()); break;
                case LineBreakInline line: target.Add(line.IsHard ? new LineBreak() : new Run(" ")); break;
                case AutolinkInline link:
                    if (allowLinks && !link.IsEmail && LinkTarget.Parse(link.Url) is { Web: not null } web)
                        target.Add(new MarkdownLink(web, new Run(link.Url)));
                    else target.Add(link.Url);
                    break;
                case CodeInline code:
                    var run = new Run(code.Content) { FontSize = size * .92, Background = Theme.Paper };
                    run.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
                    run.SetResourceReference(TextElement.FontWeightProperty, "MonoWeight");
                    if (allowLinks && LinkTarget.InlineCode(code.Content) is { } destination)
                        target.Add(new MarkdownLink(destination, run));
                    else target.Add(run);
                    break;
                case ContainerInline children:
                    // 图片只显示替代文字，链接标题内不再自动识别其它目标。
                    Span span = children switch
                    {
                        EmphasisInline { DelimiterCount: 2 } => new Bold(),
                        EmphasisInline => new Italic(),
                        LinkInline { IsImage: false } anchor when allowLinks && LinkTarget.Parse(anchor.Url) is { } linkTarget
                            => new MarkdownLink(linkTarget),
                        _ => new Span()
                    };
                    AddInlines(children, span.Inlines, size, allowLinks && children is not LinkInline);
                    target.Add(span);
                    break;
            }
        }
    }

    static Border GridTable(Md.Table source)
    {
        var view = Viewer(13);
        view.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        var widths = new List<double>();
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0) };
        var rows = new TableRowGroup();
        table.RowGroups.Add(rows);
        foreach (Md.TableRow row in source)
        {
            var tr = new TableRow();
            if (row.IsHeader)
            {
                tr.Background = Theme.Paper;
                tr.FontWeight = FontWeight.FromOpenTypeWeight(650);
            }
            foreach (Md.TableCell cell in row)
            {
                var td = new TableCell
                {
                    Padding = new Thickness(10, 6, 10, 6), BorderBrush = Theme.Line,
                    BorderThickness = new Thickness(0, rows.Rows.Count == 0 ? 0 : 1, 0, 0)
                };
                AddBlocks(cell, td.Blocks, 13);
                // 用字宽估计列占比，限制超长文件名对整张表的影响。
                double width = 64;
                foreach (char c in new TextRange(td.ContentStart, td.ContentEnd).Text)
                    width += c < 128 ? 6 : 12;
                int column = tr.Cells.Count;
                if (column == widths.Count) widths.Add(0);
                widths[column] = Math.Max(widths[column], Math.Min(width, 360));
                tr.Cells.Add(td);
            }
            rows.Rows.Add(tr);
        }
        double total = widths.Sum();
        foreach (double width in widths)
            table.Columns.Add(new TableColumn { Width = new GridLength(100 * width / total, GridUnitType.Star) });
        view.Document.MinPageWidth = total * .85;
        view.Document.Blocks.Add(table);
        return Frame(view);
    }

    static Border Code(string text)
    {
        var editor = new TextBox
        {
            Text = text, FontSize = 13, IsReadOnly = true,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8)
        };
        Appearance.Monospace(editor);
        var copy = new Button { Content = "复制", FontSize = 11, Margin = new Thickness(6),
            Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Top };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.COMException) { editor.Focus(); editor.SelectAll(); }
        };
        var panel = new DockPanel { Background = Theme.Paper };
        DockPanel.SetDock(copy, Dock.Right);
        panel.Children.Add(copy);
        panel.Children.Add(editor);
        return Frame(panel);
    }

    static Border Frame(UIElement child) => new()
    {
        Child = child, BorderBrush = Theme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7)
    };
}
