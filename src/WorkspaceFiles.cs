using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PiLite;

internal static class WorkspaceFiles
{
    static bool IsGit(string name) => name.Equals(".git", StringComparison.OrdinalIgnoreCase);

    internal static string Local(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("需要绝对路径");
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (path.StartsWith(@"\\") || path.AsSpan(2).Contains(':')) throw new IOException("只支持本地路径");
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
        {
            if (IsGit(Path.GetFileName(part)) || part.EndsWith('.') || part.EndsWith(' ') ||
                File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("不能操作 Git 元数据、链接或特殊路径");
        }
        return path;
    }

    internal static bool Outside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(@"..\");
    }

    static string Within(string root, string path, bool allowRoot = false)
    {
        root = Local(root);
        path = Local(path);
        if (Outside(root, path) || !allowRoot && root.Equals(path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("只能操作工作区内的文件或文件夹");
        return path;
    }

    static string Destination(string directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || IsGit(name) || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name, @"^(CON|NUL|AUX|PRN|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|$)", RegexOptions.IgnoreCase))
            throw new IOException("文件名无效或受保护");
        var path = Path.Combine(directory, name);
        if (Path.Exists(path)) throw new IOException($"已存在同名文件或文件夹：{name}");
        return path;
    }

    public static string CreateFolder(string root, string directory, string name)
    {
        var path = Destination(Within(root, directory, true), name);
        Directory.CreateDirectory(path);
        return path;
    }

    public static string Rename(string root, string path, string name, Func<string, bool>? beforeMove = null)
    {
        path = Within(root, path);
        var destination = Destination(Path.GetDirectoryName(path)!, name);
        if (beforeMove?.Invoke(path) == false) return path;
        if (Directory.Exists(path)) Directory.Move(path, destination);
        else File.Move(path, destination);
        return destination;
    }

    public static void SaveCopy(string root, string path, string target)
    {
        path = Within(root, path);
        if (!Path.IsPathFullyQualified(target) || Path.GetDirectoryName(target) is not string directory)
            throw new IOException("需要完整的目标文件路径");
        File.Copy(path, Destination(Local(directory), Path.GetFileName(target)));
    }

    public static Task ImportAsync(string root, string directory, string source) => Task.Run(() =>
    {
        directory = Within(root, directory, true);
        source = Local(source);
        var destination = Destination(directory, Path.GetFileName(source));
        if (!Directory.Exists(source))
        {
            File.Copy(source, destination);
            return;
        }
        if (!Outside(source, directory)) throw new IOException("不能将文件夹复制到自身或子目录");

        // 在目标卷内暂存，全部成功后再移入，避免合并或覆盖同名目录。
        var stage = CreateFolder(root, directory, $".pilite-{Guid.NewGuid():N}");
        try
        {
            CopyFolder(new DirectoryInfo(source), stage);
            Directory.Move(stage, destination);
        }
        catch
        {
            Directory.Delete(stage, true);
            throw;
        }
    });

    static void CopyFolder(DirectoryInfo source, string destination)
    {
        foreach (var item in source.EnumerateFileSystemInfos())
        {
            if (IsGit(item.Name) || item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var target = Destination(destination, item.Name);
            if (item is DirectoryInfo folder)
            {
                Directory.CreateDirectory(target);
                CopyFolder(folder, target);
            }
            else File.Copy(item.FullName, target);
        }
    }

    public static void Reveal(string path) => Process.Start(new ProcessStartInfo(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
        $"/select,\"{Local(path)}\""));

    public static void Recycle(string root, string path)
    {
        path = Within(root, path);
        if (new DriveInfo(path).DriveType != DriveType.Fixed) throw new IOException("此位置不支持回收站");
        try
        {
            // 直接请求 Shell 回收，不回退到永久删除。
            var iid = typeof(IShellItem).GUID;
            SHCreateItemFromParsingName(path, 0, iid, out var item);
            SHGetKnownFolderItem(new Guid("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC"), 0, 0, iid, out var bin);
            // 由包含该条目的目录提供传输接口，普通文件自身不实现回收。
            item.GetParent(out var parent);
            parent.BindToHandler(0, new Guid("D5E346A1-F753-4932-B403-4574800E2498"), typeof(ITransferSource).GUID, out var transfer);
            transfer.RecycleItem(item, bin, 0, out _);
            if (Path.Exists(path)) throw new IOException("无法移入回收站");
        }
        catch (Exception ex) when (ex is COMException or NotImplementedException or InvalidCastException)
        { throw new IOException("无法移入回收站", ex); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);

    [DllImport("shell32.dll", PreserveSig = false)]
    static extern void SHGetKnownFolderItem(in Guid id, uint flags, nint token, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out ITransferSource transfer);
        void GetParent(out IShellItem parent);
    }

    [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITransferSource
    {
        void _VtblGap1_5();
        void RecycleItem(IShellItem source, IShellItem destination, uint flags, out IShellItem result);
    }
}
