#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.IO;
using System.Windows;
using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Windows.Threading;
using PiLite;

class AppearanceTest
{
    static void CheckHome(MainWindow window, object state, FieldInfo active)
    {
        var input = (TextBox)window.FindName("Input");
        var pictures = (Panel)window.FindName("Pictures");
        var send = (Button)window.FindName("Send");
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        bool Paste(DataObject data) => (bool)typeof(MainWindow).GetMethod("TryPaste", flags)!.Invoke(window, [data])!;
        string[] Paths(bool temporary) => pictures.Children.Cast<Border>().Select(b => b.Tag)
            .Where(tag => (bool)tag.GetType().GetProperty("Temporary")!.GetValue(tag)! == temporary)
            .Select(tag => (string)tag.GetType().GetProperty("Path")!.GetValue(tag)!).ToArray();
        if (active.GetValue(window) != null || !input.IsEnabled || input.IsReadOnly || send.IsEnabled ||
            Paste(new DataObject(DataFormats.UnicodeText, "普通文本")))
            throw new Exception("首页应允许输入，普通文本应由输入框自行粘贴");
        if (((FrameworkElement)window.FindName("FullAccessShield")).Visibility != Visibility.Visible)
            throw new Exception("首页默认完全访问，应显示权限盾牌");

        var refresh = typeof(MainWindow).GetMethod("RefreshSuggestions", flags)!;
        var choices = (List<Button>)typeof(MainWindow).GetField("suggestions", flags)!.GetValue(window)!;
        input.Text = "/sess";
        input.CaretIndex = input.Text.Length;
        refresh.Invoke(window, null);
        if (!choices.Any(b => Equals(b.Tag, "/session"))) throw new Exception("首页应支持斜杠命令补全");
        input.Text = "查看 @";
        input.CaretIndex = input.Text.Length;
        refresh.Invoke(window, null);
        if (choices.Count != 1 || !Equals(choices[0].Tag, "") || active.GetValue(window) != null)
            throw new Exception("首页 @ 应提供本地文件选择，不应创建工作区");
        input.Clear();
        refresh.Invoke(window, null);

        var chat = state.GetType().GetProperty("ChatDirectory")!;
        var previous = chat.GetValue(state);
        var temp = Directory.CreateTempSubdirectory("pilite-home-");
        try
        {
            chat.SetValue(state, temp.FullName);
            var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 1, 2, 3, 255 }, 4);
            if (!Paste(new DataObject(DataFormats.Bitmap, bitmap)) || !send.IsEnabled)
                throw new Exception("仅粘贴位图也应能发送");
            var image = Path.Combine(temp.FullName, "原图.png");
            var note = Path.Combine(temp.FullName, "说明.txt");
            File.Copy(Paths(true).Single(), image);
            File.WriteAllText(note, "附件");
            using var png = new MemoryStream(File.ReadAllBytes(image));
            if (!Paste(new DataObject("PNG", png)) || !Paste(new DataObject(DataFormats.FileDrop, new[] { image, note })))
                throw new Exception("PNG 和混合文件粘贴失败");
            var shots = Paths(true);
            if (shots.Length != 2 || !shots.All(File.Exists) || !Paths(false).SequenceEqual([image, note]))
                throw new Exception("应区分两张临时截图和两个原始文件");

            // 切换工作区会保存设置，只在配置路径也已隔离的测试副本中执行。
            var storage = state.GetType().GetField("DirectoryPath", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
            if (Environment.GetEnvironmentVariable("PILITE_SMOKE") is { Length: > 0 } local && Equals(storage, Path.Combine(local, "PiLite")))
            {
                CheckSessions(window, state, active.FieldType, local, note);
                input.Text = "首页草稿";
                if (!(bool)typeof(MainWindow).GetMethod("StartWorkspace", flags)!.Invoke(window, null)! ||
                    active.GetValue(window) is not { } session || active.FieldType.GetProperty("Independent")!.GetValue(session) is not true)
                    throw new Exception("首页首次发送应创建独立工作区");
                if (!Equals(active.FieldType.GetProperty("Approval", flags)!.GetValue(session), "full"))
                    throw new Exception("新对话应默认使用完全访问");
                var root = (string)active.FieldType.GetProperty("Root")!.GetValue(session)!;
                if (!Directory.Exists(root) || Path.GetDirectoryName(root) != Path.Combine(temp.FullName, "workspaces") || input.Text != "首页草稿" ||
                    !Paths(true).SequenceEqual(shots) || !Paths(false).SequenceEqual([image, note]))
                    throw new Exception("独立工作区应在指定目录创建并保留文字和附件");
                if (((TextBlock)window.FindName("WelcomeProject")).Text != (string)window.FindResource("选择项目"))
                    throw new Exception("独立对话不应显示临时目录名");

                // 挂起连接，检查界面无需等待 Pi，并模拟连接失败。
                var opening = typeof(MainWindow).GetField("opening", flags)!;
                var connect = new TaskCompletionSource<bool>();
                var messages = (Panel)window.FindName("Messages");
                var import = state.GetType().GetProperty("ImportPi")!;
                var original = import.GetValue(state);
                import.SetValue(state, true);
                opening.SetValue(window, connect.Task);
                send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (input.Text != "" || pictures.Children.Count != 0 || messages.Children.Count != 2)
                    throw new Exception("连接完成前应同步清空草稿、附件并显示一条消息");
                connect.SetResult(false);
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                import.SetValue(state, original);
                if (input.Text != "首页草稿" || messages.Children.Count != 0 || !send.IsEnabled ||
                    !Paths(true).SequenceEqual(shots) || !shots.All(File.Exists) || !Paths(false).SequenceEqual([image, note]))
                    throw new Exception("连接失败应撤回消息及时间栏，并恢复完整草稿");

                var sessions = (System.Collections.IList)state.GetType().GetProperty("Sessions")!.GetValue(state)!;
                var roots = (List<string>)state.GetType().GetProperty("Roots")!.GetValue(state)!;
                var older = Activator.CreateInstance(active.FieldType)!;
                active.FieldType.GetProperty("Root")!.SetValue(older, root + "-old");
                active.FieldType.GetProperty("Independent")!.SetValue(older, true);
                active.FieldType.GetProperty("Title")!.SetValue(older, "旧对话");
                active.FieldType.GetProperty("Title")!.SetValue(session, "新对话");
                active.FieldType.GetProperty("UpdatedAt")!.SetValue(session, DateTime.UtcNow);
                roots.Add(root + "-old");
                sessions.Add(older);
                sessions.Add(session);
                typeof(MainWindow).GetMethod("RebuildList", flags)!.Invoke(window, null);
                var list = (Panel)window.FindName("Projects");
                list.UpdateLayout();
                var labels = Children(list).OfType<Button>().Select(b => b.Content).OfType<TextBlock>().Select(t => t.Text);
                if (!labels.SequenceEqual([(string)window.FindResource("会话"), "新对话", "旧对话"]))
                    throw new Exception("独立对话应合并为一组并按最近活动排序");
                typeof(MainWindow).GetMethod("UpdateHeading", flags)!.Invoke(window, null);
                if (((TextBlock)window.FindName("Heading")).Text != "新对话" ||
                    new[] { "Tree", "TreeDivider", "SideTabs" }.Any(name => ((UIElement)window.FindName(name)).Visibility != Visibility.Collapsed))
                    throw new Exception("独立对话只显示标题，不应显示项目文件区");
                input.Text = "查看 @";
                input.CaretIndex = input.Text.Length;
                refresh.Invoke(window, null);
                if (!choices.Any(b => Equals(b.Tag, ""))) throw new Exception("独立对话应保留本地文件选择");
                input.Clear();
                refresh.Invoke(window, null);
                ((Button)window.FindName("StartButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (((Panel)window.FindName("ProjectChoices")).Children.Count != 0)
                    throw new Exception("项目选择器不应列出独立工作目录");
                ((Popup)window.FindName("ProjectPopup")).IsOpen = false;
                sessions.Remove(older);
                sessions.Remove(session);
                roots.Remove(root + "-old");
            }
            foreach (var card in pictures.Children.Cast<Border>().ToArray())
            {
                if (card.Child is Grid tile && (tile.Children[0] is not Button { ToolTip: null, Content: Border { Background: ImageBrush } } ||
                    tile.Children[1] is not Button { HorizontalAlignment: HorizontalAlignment.Right, VerticalAlignment: VerticalAlignment.Top } ||
                    card.BorderThickness != new Thickness(0)))
                    throw new Exception("图片附件应只显示无边框缩略图，右上角提供移除操作");
                var remove = card.Child as Button ?? ((Grid)card.Child).Children.OfType<Button>().Last();
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            if (pictures.Children.Count != 0 || shots.Any(File.Exists) || !File.Exists(image) || !File.Exists(note))
                throw new Exception("移除附件应只清理临时截图");
        }
        finally
        {
            chat.SetValue(state, previous);
            input.Clear();
            if (active.GetValue(window) is { } session)
            {
                var roots = (List<string>)state.GetType().GetProperty("Roots")!.GetValue(state)!;
                roots.Remove((string)active.FieldType.GetProperty("Root")!.GetValue(session)!);
                typeof(MainWindow).GetMethod("NewTask", flags)!.Invoke(window, [window, new RoutedEventArgs()]);
            }
            // 文件树取消 Git 查询后，子进程可能仍短暂占用工作目录。
            for (int i = 0; ; i++)
            {
                try { Directory.Delete(temp.FullName, true); break; }
                catch (IOException) when (i < 40) { Thread.Sleep(50); }
            }
        }
        if (active.GetValue(window) != null || !input.IsEnabled || send.IsEnabled)
            throw new Exception("独立工作区新建对话后应回到空白首页");
    }

    static void CheckSessions(MainWindow window, object state, Type sessionType, string local, string note)
    {
        var folder = Path.Combine(local, "PiLite", "sessions");
        var sessions = (System.Collections.IList)state.GetType().GetProperty("Sessions")!.GetValue(state)!;
        var days = state.GetType().GetProperty("RetentionDays")!;
        if (sessions.Count != 0 || !Equals(state.GetType().GetField("SessionsPath", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null), folder))
            throw new Exception("自动清理测试只能使用隔离的空会话索引");
        Directory.CreateDirectory(folder);
        string root = Path.GetDirectoryName(note)!;
        var old = DateTime.UtcNow.AddDays(-8);
        (string Path, object Row) Add(bool archived = false, bool pinned = false, bool recent = false, bool written = false, bool invalid = false)
        {
            var id = Guid.CreateVersion7().ToString();
            const string timestamp = "2026-12-20T12:01:02.000Z";
            var path = Path.Combine(folder, $"2026-12-20T12-01-02-000Z_{id}.jsonl");
            File.WriteAllText(path, JsonSerializer.Serialize(new { type = "session", version = 3, id, timestamp, cwd = invalid ? folder : root }));
            if (!written) File.SetLastWriteTimeUtc(path, old);
            var row = JsonSerializer.Deserialize(JsonSerializer.Serialize(new { Root = root, Id = path, Pinned = pinned,
                UpdatedAt = recent ? DateTime.UtcNow : old, ArchivedAt = archived ? old : (DateTime?)null }), sessionType)!;
            sessions.Add(row);
            return (path, row);
        }
        void Clean()
        {
            typeof(MainWindow).GetMethod("CleanExpiredChats", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, EventArgs.Empty]);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
        }
        var expired = new[] { Add(), Add(archived: true) };
        var open = Add();
        var running = Add();
        var draft = Add();
        var keep = new[] { Add(pinned: true), Add(recent: true), Add(written: true), Add(invalid: true), open, running, draft };
        Clean();
        if (days.GetValue(state) is not 0 || expired.Concat(keep).Any(x => !File.Exists(x.Path) || !sessions.Contains(x.Row)))
            throw new Exception("默认关闭时不应清理任何会话");
        foreach (int limit in new[] { 90, 30 })
        {
            days.SetValue(state, limit);
            Clean();
            if (expired.Any(x => !File.Exists(x.Path))) throw new Exception("未超过保留天数");
        }
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var active = typeof(MainWindow).GetField("active", flags)!;
        var background = (System.Collections.IDictionary)typeof(MainWindow).GetField("background", flags)!.GetValue(window)!;
        var drafts = (System.Collections.IDictionary)typeof(MainWindow).GetField("drafts", flags)!.GetValue(window)!;
        active.SetValue(window, open.Row);
        background.Add(running.Row, null);
        drafts.Add((root, draft.Path), Activator.CreateInstance(drafts.GetType().GetGenericArguments()[1]));
        try
        {
            days.SetValue(state, 7);
            Clean();
        }
        finally
        {
            active.SetValue(window, null);
            background.Remove(running.Row);
            drafts.Remove((root, draft.Path));
        }
        if (expired.Any(x => File.Exists(x.Path) || sessions.Contains(x.Row)) ||
            keep.Any(x => !File.Exists(x.Path) || !sessions.Contains(x.Row)) || File.ReadAllText(note) != "附件")
            throw new Exception("应仅回收超期普通及已归档会话，保留置顶、新近、无效会话和工作区文件");
        days.SetValue(state, 0);
        sessions.Clear();

        // 复用隔离目录中的会话，未启动 Pi 时也应能读取当前分支。
        File.AppendAllText(open.Path, "\n" + """
            {"type":"message","id":"a","parentId":null,"message":{"role":"user","content":[{"type":"image","data":"YWJj"}]}}
            {"type":"message","id":"b","parentId":"a","message":{"role":"assistant","content":"旁支"}}
            {"type":"message","id":"c","parentId":"a","message":{"role":"assistant","content":"答复"}}
            {"type":"session_info","id":"d","parentId":"c","name":"标题"}
            """);
        using var client = (IDisposable)Activator.CreateInstance(typeof(MainWindow).GetField("agent", flags)!.FieldType)!;
        List<(string Kind, string Text, string? Detail)> Read() =>
            (List<(string, string, string?)>)client.GetType().GetMethod("ReadHistory", flags)!.Invoke(client, [open.Row])!;
        var history = Read().Where(item => item.Kind != "meta");
        if (!history.SequenceEqual([("user", "", "YWJj"), ("assistant", "答复", (string?)null)]))
            throw new Exception("本地回放应保留图片、只显示当前分支");
        File.AppendAllText(open.Path, "\n{");
        if (Read().Count != 0) throw new Exception("不完整记录应交给 Pi 恢复，不能显示半份历史");
    }

    static IEnumerable<DependencyObject> Children(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }

    [STAThread]
    static void Main()
    {
        var app = new App();
        // 测试手动推进消息循环，也要让模型目录等异步操作回到窗口线程。
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        // 先处理启动事件，避免测试刷新消息时再由 StartupUri 打开第二个窗口。
        app.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        app.InitializeComponent();
        if (Environment.GetEnvironmentVariable("PILITE_SMOKE") is { Length: > 0 } isolated &&
            isolated == Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
        {
            var storage = Directory.CreateDirectory(Path.Combine(isolated, "PiLite")).FullName;
            var config = Path.Combine(storage, "state.json");
            if (!File.Exists(config)) File.WriteAllText(config, JsonSerializer.Serialize(new { ChatDirectory = storage, ImportPi = false }));
        }
        var window = new MainWindow();
        var editor = new ICSharpCode.AvalonEdit.TextEditor { IsReadOnly = true, Text = "required: true # 检查\nname: 'PiLite'" };
        typeof(MainWindow).Assembly.GetType("PiLite.CodeHighlighting")!.GetMethod("Apply")!.Invoke(null, [editor, ".yml"]);
        void CheckYaml()
        {
            var view = editor.TextArea.TextView;
            view.Measure(new Size(400, 120));
            view.Arrange(new Rect(0, 0, 400, 120));
            view.EnsureVisualLines();
            var colors = view.VisualLines.SelectMany(line => line.Elements)
                .Select(token => (token.TextRunProperties.ForegroundBrush as SolidColorBrush)?.Color).ToArray();
            foreach (string key in new[] { "Accent", "Warning", "Muted", "Danger" })
                if (!colors.Contains(((SolidColorBrush)window.FindResource(key)).Color))
                    throw new Exception($"YAML 高亮缺少 {key}");
        }
        CheckYaml();
        editor.IsReadOnly = false;
        editor.Text = editor.Text.Replace("true", "false");
        CheckYaml();
        var icons = ((BitmapFrame)window.Icon).Decoder!.Frames;
        foreach (int size in new[] { 48, 64 })
        {
            var icon = icons.Single(f => f.PixelWidth == size);
            var row = new uint[size];
            icon.CopyPixels(new Int32Rect(0, size / 2, size, 1), row, size * 4, 0);
            if (row[0] >> 24 == 0 || row[^1] >> 24 == 0)
                throw new Exception($"任务栏图标在 {size} 像素档左右仍有留白");
        }
        var brand = (TextBlock)window.FindName("SideTitle");
        var logo = Children(window).OfType<Image>().Single(i => i.Width < 20);
        window.Measure(new Size(1100, 720));
        window.Arrange(new Rect(0, 0, 1100, 720));
        if (logo.TranslatePoint(new Point(0, logo.ActualHeight), window).Y > brand.TranslatePoint(new Point(), window).Y)
            throw new Exception("Pi 图标应在名称上方");
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(window).CornerRadius.TopLeft == 0)
            throw new Exception("窗口缺少圆角回退");
        var project = new Border { Style = (Style)window.FindResource("ProjectRow") };
        if (project.CornerRadius != new CornerRadius(4)) throw new Exception("项目组应使用统一的小圆角");
        var tip = new ToolTip { Content = @"D:\Projects\设置" };
        tip.Measure(new Size(480, 160));
        if (VisualTreeHelper.GetChild(tip, 0) is not Border { Child: TextBlock text } || text.Text != (string)tip.Content)
            throw new Exception("路径提示应保留原文");
        var settings = Children(window).OfType<Button>().Single(b => Equals(b.ToolTip, window.FindResource("设置 (Ctrl+,)")));
        settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var page = (FrameworkElement)((Border)window.FindName("Overlay")).Child;
        ((RadioButton)page.FindName("AboutTab")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var about = (FrameworkElement)((ContentControl)page.FindName("AboutHost")).Content;
        var versionInfo = (string)about.GetType().GetProperty("VersionInfo")!.GetValue(about)!;
        if (!versionInfo.Contains(typeof(MainWindow).Assembly.GetName().Version!.ToString(3)) ||
            versionInfo.Contains(((TextBlock)about.FindName("ConfigPath")).Text) ||
            !Equals(((Button)about.FindName("Repository")).Content, "https://github.com/song-cc-rock/PiLite") ||
            ((Button)page.FindName("CopyVersion")).Visibility != Visibility.Visible ||
            ((Button)page.FindName("Apply")).Visibility != Visibility.Collapsed)
            throw new Exception("关于页应展示仓库和版本，复制信息不能包含配置目录");
        var agentsTab = (RadioButton)page.FindName("AgentsTab");
        agentsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var agentPanel = (FrameworkElement)((ContentControl)page.FindName("AgentPanel")).Content;
        agentPanel.Measure(new Size(1060, 500));
        agentPanel.Arrange(new Rect(0, 0, 1060, 500));
        var agentLabels = Children(agentPanel).OfType<TextBlock>().Select(t => t.Text).ToList();
        if (!new[] { "Explore", "General Purpose", "Plan" }.All(agentLabels.Contains) ||
            ((Button)page.FindName("Apply")).Visibility != Visibility.Visible)
            throw new Exception("子代理设置应使用英文内置名称并提供保存按钮");
        var duplicate = Children(agentPanel).OfType<Button>().Single(b => Equals(b.Content, window.FindResource("创建副本")));
        duplicate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        agentPanel.UpdateLayout();
        if (!Children(agentPanel).OfType<TextBox>().Any(t => !t.IsReadOnly && t.Text == "Explore 1"))
            throw new Exception("内置子代理应可复制为独立可编辑配置");
        var draft = page.GetType().GetField("agentDraft", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
        var global = draft.GetType().GetProperty("Global")!.GetValue(draft)!;
        var projects = (System.Collections.IDictionary)draft.GetType().GetProperty("Projects")!.GetValue(draft)!;
        var projectConfig = JsonSerializer.Deserialize(JsonSerializer.Serialize(global), global.GetType())!;
        global.GetType().GetProperty("Enabled")!.SetValue(global, false);
        projectConfig.GetType().GetProperty("Enabled")!.SetValue(projectConfig, true);
        projects[@"D:\PROJECT"] = projectConfig;
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(draft), draft.GetType())!;
        bool ActiveFor(string path) => (bool)global.GetType().GetProperty("Enabled")!.GetValue(
            restored.GetType().GetMethod("For", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(restored, [path]))!;
        if (!ActiveFor(@"D:\Project") || ActiveFor(@"D:\Other")) throw new Exception("子代理项目覆盖不应影响全局配置");
        ((RadioButton)page.FindName("General")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var years = (ComboBox)page.FindName("YearPicker");
        var plot = (Canvas)page.FindName("ActivityPlot");
        years.ItemsSource = new[] { 2026 };
        years.SelectedIndex = 0;
        if (years.IsEnabled || plot.Children.Count == 0)
            throw new Exception("仅有一年时应显示当年图表，不应提供重复的下拉选项");
        years.ItemsSource = new[] { 2026, 2012 };
        if (!years.IsEnabled) throw new Exception("有多个年份时应能切换");
        foreach (int year in years.Items)
        {
            years.SelectedItem = year;
            var cells = plot.Children.OfType<Border>().ToArray();
            int days = DateTime.IsLeapYear(year) ? 366 : 365;
            if (cells.Length != (year == 2026 ? 53 : 54) * 7 || cells.Count(b => b.IsHitTestVisible) != days ||
                cells.Any(b => b.IsHitTestVisible != (b.ToolTip != null)) ||
                Math.Abs(Canvas.GetLeft(cells[^1]) + cells[^1].Width - plot.Width) > 0.01)
                throw new Exception("热力图首尾周应补齐到边缘，只有当年的日期可以交互");
        }
        var heading = Children(window).OfType<TextBlock>().Single(t => Equals(t.Text, window.FindResource("字体与排版")));
        var themes = Children(window).OfType<RadioButton>().Where(r => r.GroupName == "Appearance").ToList();
        if (themes.Count != 14) throw new Exception("主题数量异常");
        var before = window.Background.ToString();
        foreach (var name in new[] { "深色", "浅色", "雾青" })
        {
            var option = themes.Single(r => Equals(r.Tag, name));
            option.IsChecked = true;
            option.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            if (window.Background.ToString() != option.Background.ToString() || heading.Foreground.ToString() != window.Foreground.ToString())
                throw new Exception(name + "没有同步更新窗口和文字");
        }
        if (heading.Foreground.ToString() != "#FF202E2B") throw new Exception("雾青标题颜色异常");
        foreach (var element in new FrameworkElement[] { heading, tip, (FrameworkElement)window.FindName("Messages"),
            (FrameworkElement)window.FindName("Input"), (FrameworkElement)window.FindName("SideTitle") })
        {
            if (TextOptions.GetTextFormattingMode(element) != TextFormattingMode.Display ||
                TextOptions.GetTextRenderingMode(element) != TextRenderingMode.Auto || !element.SnapsToDevicePixels)
                throw new Exception($"{element.Name} 未使用屏幕像素对齐的文字渲染设置");
        }
        if (TextOptions.GetTextHintingMode((Grid)window.Content) != TextHintingMode.Fixed ||
            TextOptions.GetTextHintingMode(tip) != TextHintingMode.Fixed)
            throw new Exception("主窗口和提示框应使用静态文字微调");
        Children(window).OfType<Button>().Single(b => Equals(b.ToolTip, window.FindResource("关闭设置"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (window.Background.ToString() != before) throw new Exception("取消后没有还原主题");
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -20000;
        window.ShowInTaskbar = window.ShowActivated = false;
        window.Show();
        var splitter = (GridSplitter)window.FindName("SideDivider");
        if (splitter.FocusVisualStyle == window.FindResource(SystemParameters.FocusVisualStyleKey))
            throw new Exception("分隔线不应使用按钮的圆角焦点框");
        var side = (Border)window.FindName("Side");
        double width = side.ActualWidth;
        splitter.RaiseEvent(new DragStartedEventArgs(6, 80) { RoutedEvent = Thumb.DragStartedEvent });
        splitter.RaiseEvent(new DragDeltaEventArgs(40, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        window.UpdateLayout();
        if (Math.Abs(side.ActualWidth - width - 40) > 1) throw new Exception("左分隔线没有实时调整侧栏宽度");
        var updateButton = (Button)window.FindName("ReviewUpdate");
        if (updateButton.Visibility != Visibility.Collapsed) throw new Exception("未发现新版时应隐藏下载按钮");
        var showUpdate = typeof(MainWindow).GetMethod("ShowAvailableUpdate", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var updateType = showUpdate.GetParameters()[0].ParameterType;
        var release = Activator.CreateInstance(updateType, new Version(99, 0, 1), "");
        showUpdate.Invoke(window, [release]);
        window.UpdateLayout();
        if (!updateButton.IsVisible || !updateButton.ToolTip.ToString()!.Contains("99.0.1")) throw new Exception("新版按钮应提示目标版本");
        var progress = typeof(MainWindow).GetMethod("UpdateProgress", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var ring = (System.Windows.Shapes.Ellipse)window.FindName("UpdateRing");
        progress.Invoke(window, ["正在下载", null]);
        if (!ring.IsVisible || !ring.RenderTransform.HasAnimatedProperties) throw new Exception("未知下载大小时应旋转进度环");
        progress.Invoke(window, ["正在下载", 33]);
        if (ring.RenderTransform.HasAnimatedProperties || Math.Abs(ring.StrokeDashArray[0] / ring.StrokeDashArray[1] - .33) > .001)
            throw new Exception("下载时应按实际百分比显示进度环");
        var gap = updateButton.TranslatePoint(new Point(), settings).X - settings.ActualWidth;
        if (gap is < 2 or > 8 || settings.ActualHeight != updateButton.ActualHeight || ToolTipService.GetPlacement(settings) != PlacementMode.Top)
            throw new Exception("设置应填满底栏到更新按钮前，等高留间距，提示显示在上方");
        var partialField = typeof(MainWindow).GetField("partialUpdate", BindingFlags.NonPublic | BindingFlags.Instance)!;
        using (var part = File.OpenWrite(Path.GetTempFileName()))
        {
            partialField.SetValue(window, part);
            showUpdate.Invoke(window, [Activator.CreateInstance(updateType, new Version(99, 0, 1), "")]);
            if (!part.CanWrite || !ring.IsVisible) throw new Exception("同一版本应保留断点和下载进度");
            showUpdate.Invoke(window, [Activator.CreateInstance(updateType, new Version(99, 0, 2), "")]);
            if (File.Exists(part.Name) || partialField.GetValue(window) != null || ring.IsVisible || !updateButton.ToolTip.ToString()!.Contains("99.0.2"))
                throw new Exception("出现新版本时应清除旧断点并切换目标版本");
        }
        showUpdate.Invoke(window, [null]);
        if (updateButton.Visibility != Visibility.Collapsed) throw new Exception("新版撤回后应隐藏下载按钮");
        splitter.RaiseEvent(new DragCompletedEventArgs(40, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        var model = (Button)window.FindName("Model");
        model.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (((Border)window.FindName("Overlay")).Child != null ||
            window.FindName("ModelPopup") is not Popup { IsOpen: true, Placement: PlacementMode.Top } picker ||
            picker.PlacementTarget != model)
            throw new Exception("未打开项目时应在按钮上方选择模型，不能跳转到设置");
        picker.IsOpen = false;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var busy = typeof(MainWindow).GetField("busy", flags)!;
        var start = typeof(MainWindow).GetMethod("StartTool", flags)!;
        var end = typeof(MainWindow).GetMethod("EndTool", flags)!;
        var status = (TextBlock)window.FindName("Status");
        busy.SetValue(window, true);
        start.Invoke(window, ["1", "bash\ngit status"]);
        start.Invoke(window, ["2", "read\nREADME.md"]);
        end.Invoke(window, ["2"]);
        if (!status.Text.Contains("git status") || status.Text.Contains("read"))
            throw new Exception("并行读取结束后应显示仍在运行的命令");
        end.Invoke(window, ["1"]);
        start.Invoke(window, ["job", "Agent\nExplore · test"]);
        var rows = (Panel)window.FindName("SubagentRows");
        if (rows.Children.Count != 1) throw new Exception("子代理应有独立进度行");
        start.Invoke(window, ["job", "Agent\nExplore · 25 tokens\nread a.cs"]);
        if (rows.Children.Count != 1) throw new Exception("子代理进度更新不应重复创建任务");
        end.Invoke(window, ["job"]);
        if (rows.Children.Count != 0) throw new Exception("子代理结束后应清除进度行");
        busy.SetValue(window, false);
        if (status.Text != (string)window.FindResource("等待模型响应…")) throw new Exception("命令结束后应清除工具状态");
        var tray = typeof(MainWindow).GetMethod("TrayMenu", flags) ?? throw new Exception("缺少托盘菜单");
        ContextMenu TrayMenu() => (ContextMenu)tray.Invoke(window, null)!;
        var active = typeof(MainWindow).GetField("active", flags)!;
        var filesDivider = (GridSplitter)window.FindName("TreeDivider");
        if (filesDivider == null || filesDivider.IsVisible) throw new Exception("无项目时不应显示文件区分隔条");
        var state = typeof(MainWindow).GetField("state", flags)!.GetValue(window)!;
        CheckHome(window, state, active);
        var session = Activator.CreateInstance(active.FieldType)!;
        active.FieldType.GetProperty("Root")!.SetValue(session, @"D:\Projects\PiLite");
        active.FieldType.GetProperty("Title")!.SetValue(session, "检查工作区_01");
        active.SetValue(window, session);
        MenuItem[] ChatMenu() => ((ContextMenu)typeof(MainWindow).GetMethod("SidebarMenu", flags)!
            .Invoke(window, [project, @"D:\Projects\PiLite", session])!).Items.OfType<MenuItem>().ToArray();
        if (string.Concat(ChatMenu().Select(item => item.InputGestureText)) != "PRFUAICD")
            throw new Exception("会话操作或快捷键不正确");
        busy.SetValue(window, true);
        if (ChatMenu().Any(item => item.InputGestureText is "A" or "D" && item.IsEnabled))
            throw new Exception("不能归档或删除运行中的会话");
        busy.SetValue(window, false);
        var filesTab = state.GetType().GetProperty("FilesTab")!;
        var filesHeight = state.GetType().GetProperty("FilesHeight")!;
        var originalTab = filesTab.GetValue(state);
        var originalHeight = filesHeight.GetValue(state);
        var tree = (UserControl)window.FindName("Tree");
        var filesBody = (FrameworkElement)tree.FindName("Body");
        var list = (FrameworkElement)window.FindName("ProjectList");
        void ShowFiles(bool tabs, double? height)
        {
            filesTab.SetValue(state, tabs);
            filesHeight.SetValue(state, height);
            typeof(MainWindow).GetMethod("ShowSide", flags)!.Invoke(window, [true]);
            window.UpdateLayout();
        }
        ShowFiles(false, null);
        // 只操作临时树，包含已折叠父目录下仍保留展开状态的子目录。
        var sample = (UserControl)Activator.CreateInstance(tree.GetType())!;
        var sampleFiles = (TreeView)sample.FindName("Files");
        var outer = new TreeViewItem { Tag = new DirectoryInfo("outer") };
        var inner = new TreeViewItem { Tag = new DirectoryInfo("outer/inner"), IsExpanded = true };
        var sibling = new TreeViewItem { Tag = new DirectoryInfo("sibling"), IsExpanded = true };
        outer.Items.Add(inner);
        sampleFiles.Items.Add(outer);
        sampleFiles.Items.Add(sibling);
        var expandedFolders = (HashSet<string>)tree.GetType().GetField("expanded", flags)!.GetValue(sample)!;
        expandedFolders.Add("unloaded");
        ((Button)sample.FindName("CollapseAllButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (inner.IsExpanded || sibling.IsExpanded || expandedFolders.Count != 0 || sampleFiles.Items.Count != 2)
            throw new Exception("一键收起应清除所有层级的展开状态，并保留顶层文件列表");
        // 使用真实文件树模板，避免改动当前工作区的展开和滚动位置。
        var fileTree = new TreeView { Template = ((TreeView)tree.FindName("Files")).Template };
        fileTree.Items.Add(new Border { Height = 500 });
        fileTree.Measure(new Size(260, 160));
        fileTree.Arrange(new Rect(0, 0, 260, 160));
        fileTree.UpdateLayout();
        var scroll = (ScrollViewer)fileTree.Template.FindName("FileScroll", fileTree);
        var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
        void CheckEdges(double top, double bottom)
        {
            fileTree.UpdateLayout();
            if (SystemParameters.HighContrast) return;
            if (viewport.OpacityMask is not LinearGradientBrush mask ||
                Math.Abs(mask.GradientStops[1].Offset * scroll.ViewportHeight - top) > .1 ||
                Math.Abs((1 - mask.GradientStops[2].Offset) * scroll.ViewportHeight - bottom) > .1)
                throw new Exception("文件列表应仅在尚有内容的方向渐隐");
        }
        CheckEdges(0, 20);
        scroll.ScrollToVerticalOffset(8);
        CheckEdges(8, 20);
        scroll.ScrollToEnd();
        CheckEdges(20, 0);
        fileTree.Items.Clear();
        fileTree.UpdateLayout();
        if (viewport.OpacityMask != null) throw new Exception("文件列表不溢出时不应渐隐");
        double initial = tree.ActualHeight;
        if (!filesDivider.IsVisible || Math.Abs(initial - (initial + list.ActualHeight) * .45) > 1)
            throw new Exception("文件区默认应占可用高度的 45%");
        filesDivider.RaiseEvent(new DragStartedEventArgs(50, 3) { RoutedEvent = Thumb.DragStartedEvent });
        filesDivider.RaiseEvent(new DragDeltaEventArgs(0, -40) { RoutedEvent = Thumb.DragDeltaEvent });
        window.UpdateLayout();
        if (Math.Abs(tree.ActualHeight - initial - 40) > 1) throw new Exception("向上拖动应实时增大文件区高度");
        // 测试不写入本机的布局偏好。
        filesDivider.RaiseEvent(new DragCompletedEventArgs(0, -40, true) { RoutedEvent = Thumb.DragCompletedEvent });
        ShowFiles(false, 260);
        filesBody.Visibility = Visibility.Collapsed;
        window.UpdateLayout();
        if (filesDivider.IsVisible || tree.ActualHeight > 31) throw new Exception("折叠文件区应仅保留标题");
        filesBody.Visibility = Visibility.Visible;
        window.UpdateLayout();
        if (Math.Abs(tree.ActualHeight - 260) > 1) throw new Exception("展开文件区应恢复用户高度");
        ShowFiles(false, 1500);
        if (list.ActualHeight < 119 || (double?)filesHeight.GetValue(state) != 1500)
            throw new Exception("小窗口应为会话区保留空间，不应覆盖用户高度");
        ShowFiles(true, 260);
        if (filesDivider.IsVisible || list.IsVisible || tree.ActualHeight <= 260)
            throw new Exception("独立文件标签页应占满可用高度");
        ShowFiles((bool)originalTab!, (double?)originalHeight);
        var approval = (Button)window.FindName("Approval");
        var shield = (FrameworkElement)window.FindName("FullAccessShield");
        var approvalMode = active.FieldType.GetProperty("Approval", flags)!;
        var legacySession = JsonSerializer.Deserialize("{\"Root\":\"test\"}", active.FieldType);
        if (!Equals(approvalMode.GetValue(legacySession), "auto")) throw new Exception("旧会话不能自动提权");
        foreach (string mode in new[] { "full", "ask", "auto" })
        {
            approvalMode.SetValue(session, mode);
            var reopened = JsonSerializer.Deserialize(JsonSerializer.Serialize(session), active.FieldType);
            if (!Equals(approvalMode.GetValue(reopened), mode)) throw new Exception("重开会话应保留审批模式");
            typeof(MainWindow).GetMethod("UpdateControls", flags)!.Invoke(window, null);
            window.UpdateLayout();
            if (shield.IsVisible != (mode == "full") || approval.Background is not SolidColorBrush { Color.A: 0 })
                throw new Exception("权限按钮应为透明底，仅完全访问模式显示盾牌");
        }
        var receive = typeof(MainWindow).GetMethod("Receive", flags)!;
        void Emit(string kind, string value) => receive.Invoke(window, [kind, value, null]);
        var sendButton = (Button)window.FindName("Send");
        var stopButton = (Button)window.FindName("Stop");
        var queueRows = (StackPanel)window.FindName("QueueRows");
        var transcript = (StackPanel)window.FindName("Messages");
        var composer = (TextBox)window.FindName("Input");
        bool Arrow(Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            composer.RaiseEvent(args);
            return args.Handled;
        }
        int previousRows = transcript.Children.Count;
        Emit("user", "第一条\n\n<file source=\"PiLite\" name=\"a.txt\">\n附件内容\n</file>");
        Emit("user", "提交并打TAG, Push");
        if (!Arrow(Key.Up) || composer.Text != "提交并打TAG, Push" || composer.CaretIndex != composer.Text.Length ||
            !Arrow(Key.Up) || composer.Text != "第一条" || !Arrow(Key.Down) || composer.Text != "提交并打TAG, Push" ||
            !Arrow(Key.Down) || composer.Text != "") throw new Exception("上下键应按顺序回填当前对话的用户输入，不包含附件内容");
        composer.Text = "保留草稿";
        composer.CaretIndex = 2;
        if (!Arrow(Key.Up) || !Arrow(Key.Down) || composer.Text != "保留草稿" || composer.CaretIndex != 2)
            throw new Exception("下键应恢复历史浏览前的草稿和光标");
        composer.Text = "第一行\r\n第二行";
        composer.CaretIndex = composer.Text.Length;
        window.UpdateLayout();
        if (Arrow(Key.Up)) throw new Exception("多行编辑时应优先移动光标");
        composer.Clear();
        transcript.Children.RemoveRange(previousRows, transcript.Children.Count - previousRows);
        var addUser = typeof(MainWindow).GetMethod("AddUser", flags)!;
        addUser.Invoke(window, ["用户消息", false, null]);
        var userFooter = (StackPanel)transcript.Children[transcript.Children.Count - 1];
        if (userFooter.HorizontalAlignment != HorizontalAlignment.Right || userFooter.Children.Count != 2 ||
            userFooter.Children[0] is not Button copyMessage || userFooter.Children[1] is not TextBlock ||
            System.Windows.Automation.AutomationProperties.GetName(copyMessage) != (string)window.FindResource("复制"))
            throw new Exception("用户气泡下方应在时间左侧提供复制按钮");
        copyMessage.ApplyTemplate();
        if (VisualTreeHelper.GetChild(copyMessage, 0) is not Border copyBorder || copyBorder.CornerRadius != project.CornerRadius)
            throw new Exception("复制按钮和侧栏应使用同一悬停圆角");
        transcript.Children.RemoveRange(transcript.Children.Count - 2, 2);
        int beforeQueue = transcript.Children.Count;
        Emit("started", "");
        if (sendButton.Visibility != Visibility.Collapsed || stopButton.Visibility != Visibility.Visible || stopButton.Width != stopButton.Height)
            throw new Exception("运行时只应显示圆形停止按钮");
        var enqueue = typeof(MainWindow).GetMethod("Enqueue", flags)!;
        foreach (string prompt in new[] { "下一轮", "再下一轮" })
            enqueue.Invoke(window, [session, prompt, prompt, Array.CreateInstance(enqueue.GetParameters()[3].ParameterType.GetElementType()!, 0)]);
        Emit("stopped", "");
        if (queueRows.Children.Count != 2 || transcript.Children.Count != beforeQueue || sendButton.Visibility != Visibility.Visible ||
            ((Button)window.FindName("ResumeQueue")).Visibility != Visibility.Visible)
            throw new Exception("停止不应提前发送或丢弃排队消息");
        foreach (string expected in new[] { "下一轮", "再下一轮" })
        {
            var row = (DockPanel)queueRows.Children[0];
            if (row.Children.OfType<TextBlock>().Single().Text != expected) throw new Exception("排队顺序错误");
            row.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        if (((Border)window.FindName("QueueCard")).Visibility != Visibility.Collapsed) throw new Exception("清空后应收起队列");
        var expandThinking = state.GetType().GetProperty("ExpandThinking")!;
        var expandSteps = state.GetType().GetProperty("ExpandSteps")!;
        var originalSteps = expandSteps.GetValue(state);
        var originalExpand = expandThinking.GetValue(state);
        expandSteps.SetValue(state, false);
        expandThinking.SetValue(state, false);
        Emit("meta", """{"role":"assistant","toolCalls":1,"usage":{"cost":{"total":0.12}}}""");
        Emit("assistant", "先查看 **工作区**");
        Emit("meta", """{"role":"toolResult","command":"git status","output":"clean","durationMs":1700}""");
        Emit("tool", "bash");
        var messages = (StackPanel)window.FindName("Messages");
        var chatScroll = (ScrollViewer)window.FindName("History");
        if (chatScroll.FocusVisualStyle != null) throw new Exception("消息区获得焦点时不应整块变灰");
        var inputBox = (Grid)window.FindName("Composer");
        void CheckChatAlignment()
        {
            window.UpdateLayout();
            var left = messages.TranslatePoint(new Point(), inputBox).X;
            if (Math.Abs(left) > 1 || Math.Abs(left + messages.ActualWidth - inputBox.ActualWidth) > 1)
                throw new Exception("消息与输入框的左右边缘应始终对齐");
        }
        CheckChatAlignment();
        var spacer = new Border { Height = 2000 };
        messages.Children.Add(spacer);
        CheckChatAlignment();
        if (chatScroll.ComputedVerticalScrollBarVisibility != Visibility.Visible) throw new Exception("长对话应显示滚动条");
        messages.Children.Remove(spacer);
        CheckChatAlignment();
        var messageTime = typeof(MainWindow).GetMethod("MessageTime", BindingFlags.NonPublic | BindingFlags.Static)!;
        string Stamp(DateTime date) => ((TextBlock)messageTime.Invoke(null,
            [new DateTimeOffset(date.AddHours(19).AddMinutes(11)).ToUnixTimeMilliseconds()])!).Text;
        var today = DateTime.Today;
        var otherDay = today.AddDays(today.DayOfYear == 1 ? 1 : -1);
        string expectedDay = window.Language.IetfLanguageTag == "en"
            ? otherDay.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture) : $"{otherDay.Month}月{otherDay.Day}日";
        if (Stamp(today) != "19:11" || Stamp(otherDay) != expectedDay + " 19:11"
            || !Stamp(today.AddYears(-1)).Contains((today.Year - 1).ToString()))
            throw new Exception("消息时间应按本地日期区分今天、同年和跨年");
        void CheckMarkdown(string stage)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background,
                (_, _) => frame.Continue = false, window.Dispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
            var doc = messages.Children.OfType<FlowDocumentScrollViewer>().SingleOrDefault()?.Document;
            if (doc == null || messages.Children.OfType<TextBox>().Any() ||
                doc.Blocks.OfType<Paragraph>().ToArray() is not [var title, var body] ||
                title.FontSize <= body.FontSize || new TextRange(title.ContentStart, title.ContentEnd).Text != "检查结果" ||
                body.Inlines.FirstInline is not Bold bold || new TextRange(bold.ContentStart, bold.ContentEnd).Text != "工作区干净" ||
                Children(doc).OfType<Table>().SingleOrDefault()?.RowGroups.FirstOrDefault()?.Rows.Count != 2)
                throw new Exception(stage + "应仅显示一份带标题、粗体和表格的 Markdown 回答");
        }
        const string first = "## 检查结果\n\n**工作区";
        const string last = "干净**\n\n| 命令 | 状态 |\n|---|---|\n| git status | 正常 |\n";
        Emit("delta", first);
        // 用未启动进程的客户端模拟流式回答中途切换，不连接模型或写入真实会话。
        var agent = typeof(MainWindow).GetField("agent", flags)!;
        var client = Activator.CreateInstance(agent.FieldType)!;
        agent.SetValue(window, client);
        Emit("started", "");
        typeof(MainWindow).GetMethod("LeaveChat", flags)!.Invoke(window, null);
        messages.Children.Clear();
        active.SetValue(window, null);
        var background = typeof(MainWindow).GetMethod("ReceiveBackground", flags)!;
        background.Invoke(window, [session, client, "delta", last, null]);
        if (messages.Children.Count != 0 || (bool)busy.GetValue(window)! ||
            !TrayMenu().Items.OfType<MenuItem>().Any(item => item.ToolTip as string == "检查工作区_01") ||
            ChatMenu().Any(item => item.InputGestureText is "A" or "D" && item.IsEnabled))
            throw new Exception("后台对话应独立运行，不能串入当前对话、被归档或被删除");
        active.SetValue(window, session);
        typeof(MainWindow).GetMethod("ResumeChat", flags)!.Invoke(window, [session]);
        if (agent.GetValue(window) != client || !(bool)busy.GetValue(window)!)
            throw new Exception("切回时应继续使用原客户端");
        CheckMarkdown("生成中");
        Emit("meta", """{"role":"assistant","timestamp":1700000000000,"usage":{"input":321,"output":42}}""");
        Emit("assistant", first + last);
        CheckMarkdown("生成结束后");
        // 在已有回答上切换排版，不覆盖本机配置。
        var fonts = state.GetType().GetProperty("Fonts")!;
        var savedFonts = fonts.GetValue(state);
        var applyFonts = typeof(MainWindow).GetMethod("ApplyFonts", flags)!;
        try
        {
            fonts.SetValue(state, Activator.CreateInstance(fonts.PropertyType, "Arial", 500, "Consolas", 600, 21, 1100));
            applyFonts.Invoke(window, null);
            var reply = messages.Children.OfType<FlowDocumentScrollViewer>().Single();
            if (reply.Zoom != 150 || !reply.Document.FontFamily.Source.StartsWith("Arial") ||
                reply.Document.FontWeight != FontWeights.Medium || window.FindName("Input") is not TextBox { FontSize: 21 } ||
                messages.MaxWidth != 1100 || window.FindName("ComposerColumn") is not StackPanel { MaxWidth: 1100 } ||
                !((FontFamily)window.FindResource("MonoFont")).Source.StartsWith("Consolas") ||
                (FontWeight)window.FindResource("MonoWeight") != FontWeights.SemiBold)
                throw new Exception("字体与排版未应用到现有消息和输入框");
        }
        finally
        {
            fonts.SetValue(state, savedFonts);
            applyFonts.Invoke(window, null);
        }
        var steps = messages.Children.OfType<StackPanel>().Single();
        if (steps.Visibility != Visibility.Collapsed)
            throw new Exception("中间步骤应收起，最终回答及用量应单独显示");
        if (Children(steps).Any(c => c is Button or FlowDocumentScrollViewer or TextBlock))
            throw new Exception("首次展开前不应创建工具按钮、中间回复或用量明细");
        var input = Children(messages).OfType<TextBlock>().Single(t => t.Text == "321");
        if (input.Parent is not StackPanel metric || metric.Children[0] is not Icon { Kind: "arrowUp" })
            throw new Exception("输入用量应使用矢量箭头");
        var cost = Children(messages).OfType<TextBlock>().Single(t => t.Text.StartsWith(" · $"));
        var display = typeof(MainWindow).GetMethod("ApplyUsageDisplay", flags)!;
        foreach (bool enabled in new[] { true, false })
        {
            state.GetType().GetProperty("ShowInput")!.SetValue(state, enabled);
            state.GetType().GetProperty("ShowCost")!.SetValue(state, !enabled);
            display.Invoke(window, null);
            window.UpdateLayout();
            if (input.IsVisible != enabled || cost.IsVisible == enabled)
                throw new Exception("用量开关应独立控制已显示的回答和步骤摘要");
        }
        var stepsButton = messages.Children.OfType<Button>().Single();
        stepsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Children(steps).OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!steps.IsVisible || !Children(steps).OfType<TextBox>().Any(t => t.IsVisible && t.Text == "clean"))
            throw new Exception("展开工具应显示执行输出");
        var intermediate = Children(steps).OfType<FlowDocumentScrollViewer>().Single();
        stepsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        stepsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Children(steps).OfType<FlowDocumentScrollViewer>().Single() != intermediate ||
            !Children(steps).OfType<TextBox>().Any(t => t.IsVisible && t.Text == "clean"))
            throw new Exception("再次展开应保留中间回复与工具展开状态");
        expandSteps.SetValue(state, true);
        Emit("meta", """{"role":"assistant","toolCalls":1}""");
        Emit("meta", """{"role":"toolResult","command":"git status","output":"clean"}""");
        Emit("tool", "bash");
        window.UpdateLayout();
        var summaryOnly = messages.Children.OfType<StackPanel>().Last();
        if (!summaryOnly.IsVisible || Children(summaryOnly).OfType<TextBox>().Any(t => t.IsVisible))
            throw new Exception("只展开步骤列表时不应显示工具详情");
        Emit("meta", """{"role":"user"}""");
        expandSteps.SetValue(state, false);
        expandThinking.SetValue(state, true);
        Emit("meta", """{"role":"assistant","toolCalls":1}""");
        Emit("thinking", "检查工作区");
        Emit("meta", """{"role":"toolResult","command":"git status","output":"clean"}""");
        Emit("tool", "bash");
        window.UpdateLayout();
        var expandedSteps = messages.Children.OfType<StackPanel>().Last();
        if (expandedSteps.Visibility != Visibility.Collapsed) throw new Exception("展开详情不应自动展开步骤列表");
        messages.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        var visibleDetails = Children(expandedSteps).OfType<TextBox>().Where(t => t.IsVisible).Select(t => t.Text).ToArray();
        if (!expandedSteps.IsVisible || !visibleDetails.Contains("检查工作区") || !visibleDetails.Contains("clean"))
            throw new Exception("开启默认展开后，步骤、思考和工具输出应直接可见");
        messages.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (expandedSteps.Visibility != Visibility.Collapsed) throw new Exception("默认展开的步骤仍应支持手动收起");
        expandSteps.SetValue(state, originalSteps);
        expandThinking.SetValue(state, originalExpand);
        typeof(MainWindow).GetMethod("LeaveChat", flags)!.Invoke(window, null);
        active.SetValue(window, null);
        background.Invoke(window, [session, client, "stopped", "", null]);
        if (TrayMenu().Items.OfType<MenuItem>().Any(item => item.Tag == session && item.InputGestureText == (string)window.FindResource("运行中")) ||
            (bool)active.FieldType.GetProperty("CompletedUnread")!.GetValue(session)!)
            throw new Exception("后台停止不能显示完成圆点或继续占用托盘任务");
        active.SetValue(window, session);
        busy.SetValue(window, true);
        window.Close();
        if (window.IsVisible || !(bool)busy.GetValue(window)!) throw new Exception("收进托盘不能中断任务");
        var running = TrayMenu().Items.OfType<MenuItem>().Single(i => i.ToolTip as string == "检查工作区_01");
        if (running.Icon != null || running.InputGestureText != (string)window.FindResource("运行中"))
            throw new Exception("托盘应以文字标识运行中的对话");
        running.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (!window.IsVisible || active.GetValue(window) != session) throw new Exception("托盘应唤回原对话");
        busy.SetValue(window, false);
        active.SetValue(window, null);
        var historyProperty = state.GetType().GetProperty("Sessions")!;
        var originalHistory = historyProperty.GetValue(state);
        var recentChats = (System.Collections.IList)Activator.CreateInstance(historyProperty.PropertyType)!;
        historyProperty.SetValue(state, recentChats);
        try
        {
            var now = DateTime.UtcNow;
            for (int i = 0; i <= 12; i++)
            {
                var chat = Activator.CreateInstance(active.FieldType)!;
                active.FieldType.GetProperty("Title")!.SetValue(chat, $"对话_{i}");
                active.FieldType.GetProperty("UpdatedAt")!.SetValue(chat, now.AddMinutes(i - 12));
                if (i == 12) active.FieldType.GetProperty("ArchivedAt")!.SetValue(chat, now);
                recentChats.Add(chat);
            }
            var popup = TrayMenu();
            var items = popup.Items.OfType<MenuItem>().ToArray();
            if (items.Any(i => i.Icon != null)) throw new Exception("托盘菜单不应显示图标");
            string[] Titles() => items.Where(i => i.Tag != null && i.Visibility == Visibility.Visible).Select(i => (string)i.ToolTip).ToArray();
            if (!Titles().SequenceEqual(["对话_11", "对话_10", "对话_9"]) || popup.Items.OfType<Separator>().Count() != 2 ||
                !Equals(items[^2].Header, window.FindResource("新建对话")) || !Equals(items[^1].Header, window.FindResource("退出 PiLite")))
                throw new Exception("托盘应分组显示最近三条未归档对话、新建对话和退出");
            var more = items.Single(i => i.StaysOpenOnClick);
            more.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (Titles().Length != 10) throw new Exception("查看更多应展开至十条对话");
            more.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (Titles().Length != 3) throw new Exception("收起后应恢复三条对话");
        }
        finally { historyProperty.SetValue(state, originalHistory); }
        var menu = TrayMenu().Items.OfType<MenuItem>().ToArray();
        window.Close();
        menu.Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (app.Windows.OfType<MainWindow>().Any()) throw new Exception("托盘退出应关闭主窗口");
        Console.WriteLine("外观、侧栏拖动、模型快捷选择、并行命令、流式 Markdown、消息折叠和托盘验证通过");
    }
}
