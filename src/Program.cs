using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.ApplicationServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: System.Reflection.AssemblyTitle("Pi-Gui")]
[assembly: System.Reflection.AssemblyVersion("0.1.0.0")]

sealed class Program : WindowsFormsApplicationBase
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        new Program { IsSingleInstance = true }.Run(new string[0]);
    }

    protected override void OnCreateMainForm() { MainForm = new MainWindow(); }

    protected override void OnStartupNextInstance(StartupNextInstanceEventArgs args)
    {
        if (MainForm.WindowState == FormWindowState.Minimized)
            MainForm.WindowState = FormWindowState.Normal;
        MainForm.Activate();
    }
}

sealed class MainWindow : Form
{
    readonly WebView2 view = new WebView2 { Dock = DockStyle.Fill, Visible = false };
    Process launcher;

    public MainWindow()
    {
        Text = "Pi-Gui";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        WindowState = FormWindowState.Maximized;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1100, 740);
        BackColor = Color.White;
        Controls.Add(view);
        Controls.Add(new Label { Text = "正在启动 Pi…", Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.DimGray });
    }

    async Task<Uri> StartServer()
    {
        var root = Application.StartupPath;
        var info = new ProcessStartInfo(Path.Combine(root, @"node\node.exe"), "server.cjs") {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        info.EnvironmentVariables["PATH"] += ";" + Path.Combine(root, "node");
        info.EnvironmentVariables["PI_WEB_SKIP_VERSION_CHECK"] = "1";
        var ready = new TaskCompletionSource<Uri>();
        Uri address = null;
        launcher = Process.Start(info);
        launcher.OutputDataReceived += (sender, e) => {
            if (e.Data == null) {
                ready.TrySetException(new Exception("Pi Web 启动失败，请检查运行目录和端口。"));
                return;
            }
            var fields = e.Data.Split(' ');
            int port;
            if (fields.Length == 2 && (fields[0] == "start" || fields[0] == "reuse") &&
                int.TryParse(fields[1], out port) && port > 0 && port <= 65535) {
                address = new Uri("http://127.0.0.1:" + port);
                if (fields[0] == "reuse") ready.TrySetResult(address);
            }
            if (address != null && e.Data.Contains("Ready")) ready.TrySetResult(address);
        };
        launcher.BeginOutputReadLine();
        if (await Task.WhenAny(ready.Task, Task.Delay(30000)) != ready.Task)
            throw new TimeoutException("等待 Pi Web 启动超时。");
        return await ready.Task;
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try {
            var address = await StartServer();
            if (IsDisposed) return;
            var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pi-Gui", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, profile);
            if (IsDisposed) return;
            await view.EnsureCoreWebView2Async(env);
            var web = view.CoreWebView2;
            web.Settings.IsStatusBarEnabled = false;
            web.NavigationStarting += (s, nav) => {
                var uri = new Uri(nav.Uri);
                if (address.IsBaseOf(uri)) return;
                nav.Cancel = true;
                if (nav.IsUserInitiated) OpenLink(uri);
            };
            web.NewWindowRequested += (s, request) => {
                request.Handled = true;
                if (request.IsUserInitiated) OpenLink(new Uri(request.Uri));
            };
            web.NavigationCompleted += (s, result) => { view.Visible = true; view.Focus(); };
            web.Navigate(address.AbsoluteUri);
        } catch (Exception error) {
            if (IsDisposed) return;
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    static void OpenLink(Uri uri)
    {
        if (uri.Scheme == "https" || uri.Scheme == "http")
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (launcher != null) {
            launcher.StandardInput.Close();
            launcher.Dispose();
        }
        base.OnFormClosed(e);
    }
}
