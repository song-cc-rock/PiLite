#!/usr/bin/env dotnet
#:property PublishAot=false
#:property TargetFramework=net10.0-windows
#:include ../src/WorkspaceFiles.cs

using PiLite;

static void Reject(Action action)
{
    try { action(); }
    catch (IOException) { return; }
    throw new Exception("未拦截危险操作或同名覆盖");
}

var temp = Directory.CreateTempSubdirectory("pilite-files-");
try
{
    var root = temp.CreateSubdirectory("项目").FullName;
    var source = temp.CreateSubdirectory("项目外").FullName;
    var data = Path.Combine(source, "测试 文件.txt");
    File.WriteAllText(data, "示例");
    Directory.CreateDirectory(Path.Combine(source, ".git"));
    Directory.CreateDirectory(Path.Combine(source, "子目录"));
    var git = Directory.CreateDirectory(Path.Combine(root, ".git")).FullName;
    var config = Path.Combine(git, "config");
    File.WriteAllText(config, "");
    foreach (var invalid in new[] { ".", "..", ".Git", @"..\目录", "NUL.txt", "file:stream", "a." })
        Reject(() => WorkspaceFiles.CreateFolder(root, root, invalid));
    foreach (var path in new[] { root, source, git, config })
    {
        Reject(() => WorkspaceFiles.Rename(root, path, "更名"));
        Reject(() => WorkspaceFiles.Recycle(root, path));
    }

    var folder = WorkspaceFiles.CreateFolder(root, root, "目录");
    Reject(() => WorkspaceFiles.CreateFolder(root, root, "目录"));
    folder = WorkspaceFiles.Rename(root, folder, "新目录");
    void Import(string from, string to) => WorkspaceFiles.ImportAsync(root, to, from).GetAwaiter().GetResult();
    Reject(() => Import(root, folder));
    Reject(() => Import(root, root));
    Reject(() => Import(data, git));
    Reject(() => Import(data, source));
    Import(data, folder);
    File.WriteAllText(data, "修改");
    Reject(() => Import(data, folder));
    var renamed = WorkspaceFiles.Rename(root, Path.Combine(folder, Path.GetFileName(data)), "测试.txt");
    if (File.ReadAllText(renamed) != "示例") throw new Exception("文件已被覆盖");
    var exported = Path.Combine(temp.FullName, "副本.txt");
    Reject(() => WorkspaceFiles.SaveCopy(root, data, exported));
    Reject(() => WorkspaceFiles.SaveCopy(root, config, exported));
    Reject(() => WorkspaceFiles.SaveCopy(root, renamed, data));
    Reject(() => WorkspaceFiles.SaveCopy(root, renamed, Path.Combine(git, "副本.txt")));
    WorkspaceFiles.SaveCopy(root, renamed, exported);
    if (File.ReadAllText(exported) != "示例" || File.ReadAllText(data) != "修改") throw new Exception("另存为异常");
    var link = Path.Combine(source, "链接");
    try { Directory.CreateSymbolicLink(link, root); }
    catch (Exception ex) when (ex is UnauthorizedAccessException || (ex.HResult & 0xffff) == 1314)
    { Console.WriteLine("当前环境不允许创建符号链接"); }
    Import(source, root);
    var copy = Path.Combine(root, "项目外");
    if (File.ReadAllText(Path.Combine(copy, Path.GetFileName(data))) != "修改" ||
        !Directory.Exists(Path.Combine(copy, "子目录")) || Directory.Exists(Path.Combine(copy, ".git")) ||
        Path.Exists(Path.Combine(copy, "链接"))) throw new Exception("导入的目录与预期不符");
    Reject(() => Import(source, root));
    Reject(() => WorkspaceFiles.Rename(root, copy, "新目录", _ => throw new Exception("重名时不应关闭标签")));
    if (WorkspaceFiles.Rename(root, copy, "已取消", _ => false) != copy || !Directory.Exists(copy))
        throw new Exception("取消关闭标签后仍移动了目录");
    if (Directory.Exists(link))
    {
        Directory.Delete(link);
        var redirect = Path.Combine(root, "链接");
        Directory.CreateSymbolicLink(redirect, source);
        Reject(() => WorkspaceFiles.CreateFolder(root, redirect, "越界"));
        Reject(() => WorkspaceFiles.Recycle(root, redirect));
        Reject(() => WorkspaceFiles.Rename(root, Path.Combine(redirect, Path.GetFileName(data)), "越界"));
        Reject(() => Import(redirect, folder));
    }
    if (args.Contains("--recycle"))
    {
        WorkspaceFiles.Recycle(root, folder);
        if (Directory.Exists(folder)) throw new Exception("测试目录未移入回收站");
    }
    Console.WriteLine("工作区文件创建、改名、导入、另存为、冲突及回收保护验证通过");
}
finally { temp.Delete(true); }
