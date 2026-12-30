#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using PiLite;

class MarkdownLinksTest
{
    [STAThread]
    static void Main()
    {
        var app = new App();
        app.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        app.InitializeComponent();
        Type Get(string name) => typeof(App).Assembly.GetType("PiLite." + name)!;
        Get("Theme").GetMethod("Apply")!.Invoke(null, ["浅色"]);
        var parse = Get("LinkTarget").GetMethod("Parse")!;
        object? Parse(string target) => parse.Invoke(null, [target]);
        foreach (string unsafeText in new[] { "javascript:alert(1)", "data:text/html,foo", "ftp://example.org", "file://server/a", @"\\server\share", @"\\?\D:\a", @"D:relative", "dir/file:stream", "dir/NUL.txt", "%5c%5chost/file", "https://trusted.com@other.com/" })
            if (Parse(unsafeText) != null) throw new Exception("不应生成链接：" + unsafeText);
        var file = Parse("file:///D:/a%20b/Test.cs:21:3")!;
        if ((string)file.GetType().GetProperty("Address")!.GetValue(file)! != @"D:\a b\Test.cs" ||
            (string)file.GetType().GetProperty("Suffix")!.GetValue(file)! != ":21:3") throw new Exception("本地路径或行列解析失败");

        FlowDocumentScrollViewer Render(string text) => (FlowDocumentScrollViewer)Get("Markdown").GetMethod("Render")!.Invoke(null, [text])!;
        var view = Render("[**PiLite**](https://github.com/song-cc-rock/PiLite) https://example.org/ <http://localhost:3000> [源文件](src/A.cs#L3) `src/B.cs:5` src/C.cs:4:2 ![图](https://example.org/a.png) [禁止](javascript:alert(1))");
        var links = ((Paragraph)view.Document.Blocks.FirstBlock).Inlines.OfType<Span>().Where(s => s.GetType() == Get("MarkdownLink")).ToArray();
        var labels = links.Select(s => new TextRange(s.ContentStart, s.ContentEnd).Text).ToArray();
        if (!labels.SequenceEqual(["PiLite", "https://example.org/", "http://localhost:3000", "源文件", "src/B.cs:5", "src/C.cs:4:2"]))
            throw new Exception("Markdown 链接识别错误：" + string.Join(" | ", labels));
        var chinese = Render("详见：https://example.org/docs，或者 https://example.org/a。");
        var urls = ((Paragraph)chinese.Document.Blocks.FirstBlock).Inlines.OfType<Span>().Where(s => s.GetType() == Get("MarkdownLink"))
            .Select(s => new TextRange(s.ContentStart, s.ContentEnd).Text).ToArray();
        if (!urls.SequenceEqual(["https://example.org/docs", "https://example.org/a"]))
            throw new Exception("中文标点不应被识别为网址：" + string.Join(" | ", urls));
        var host = new Window { Content = view, Width = 720, Height = 360, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        host.Show();
        app.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        view.UpdateLayout();
        var find = Get("MarkdownLink").GetMethod("Find", BindingFlags.Static | BindingFlags.NonPublic)!;
        if (!Enumerable.Range(0, 48).Any(y => find.Invoke(null, [view, view.InputHitTest(new Point(10, y))]) == links[0]))
            throw new Exception("带粗体的 Markdown 链接无法命中：" + string.Join(",", Enumerable.Range(0, 48).Select(y => view.InputHitTest(new Point(10, y))?.GetType().Name).Distinct()));
        host.Close();
        var card = (UserControl)Activator.CreateInstance(Get("LinkCard"), BindingFlags.NonPublic | BindingFlags.Instance, null,
            [Parse("https://github.com/song-cc-rock/PiLite"), "PiLite", null], null)!;
        if (((TextBlock)card.FindName("Host")).Text != "github.com" || ((TextBlock)card.FindName("Title")).Text != "PiLite" ||
            card.FindName("Open") is not Button) throw new Exception("链接预览缺少域名、标题或打开按钮");
        var temp = Directory.CreateTempSubdirectory("pilite-links-");
        try
        {
            string path = Path.Combine(temp.FullName, "demo.txt");
            File.WriteAllText(path, "line1\nline2\nline3");
            var pane = (UserControl)Activator.CreateInstance(Get("FilePane"))!;
            void Open(int line, int column) => pane.GetType().GetMethod("Open")!.Invoke(pane, [temp.FullName, path, false, line, column, false]);
            Open(2, 0);
            Open(3, 2);
            var page = (UserControl)((Panel)pane.FindName("Pages")).Children.Cast<UIElement>().Single();
            var editor = (ICSharpCode.AvalonEdit.TextEditor)page.FindName("Editor");
            if (editor.CaretOffset != 13 || !editor.IsReadOnly) throw new Exception("文件标签应复用并定位到第 3 行第 2 列");
            ((IDisposable)page).Dispose();
        }
        finally
        {
            for (int attempt = 0; ; attempt++)
            {
                try { temp.Delete(true); break; }
                catch (IOException) when (attempt < 40) { Thread.Sleep(50); }
            }
        }
        Console.WriteLine("Markdown 链接识别、安全过滤、悬停卡片和文件定位验证通过");
    }
}
