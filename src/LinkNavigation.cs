using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using static PiLite.UiLanguage;

namespace PiLite;

public partial class MainWindow
{
    internal string? LinkPath(DependencyObject source, LinkTarget link)
    {
        if (link.Web != null || active == null) return null;
        string folder = active.Root;
        // 聊天链接相对项目根目录，右侧 Markdown 预览中的链接相对文档目录。
        for (var node = source; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is FileDocument document) { folder = document.Folder; break; }
        try { return Path.GetFullPath(link.Address, folder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    internal string? RelativeLinkPath(string path) => active == null ? null : Path.GetRelativePath(active.Root, path);

    internal void OpenLink(LinkTarget link, string? path, bool reveal = false)
    {
        try
        {
            if (link.Web is { Scheme: "http" or "https" } url)
            {
                Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose();
                return;
            }
            if (active == null || path == null) { Notify(T("无法打开链接"), true); return; }
            string root = active.Root;
            bool outside = WorkspaceFiles.Outside(root, path);
            if (outside && !Dialog.Confirm(T("此路径位于当前工作区之外，是否继续？") + "\n\n" + path, "打开")) return;
            if (active?.Root != root) return;
            path = WorkspaceFiles.Local(path);
            if (reveal) WorkspaceFiles.Reveal(path);
            else if (Directory.Exists(path))
            {
                if (outside) WorkspaceFiles.Reveal(path);
                else Tree.LocateFolder(path);
            }
            else
            {
                ShowViewer();
                Viewer.Open(root, path, line: link.Line, column: link.Column, externalPreview: outside);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception or InvalidOperationException)
        { Notify(T("无法打开链接") + " · " + ex.Message, true); }
    }

    internal void CopyLink(string text)
    {
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { Notify(T("剪贴板正忙，请重试。"), true); }
    }
}
