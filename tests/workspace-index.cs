#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../src/WorkspaceIndex.cs

using System.Diagnostics;
using PiLite;

var temp = Directory.CreateTempSubdirectory("pilite-workspace-");
try
{
    var project = temp.CreateSubdirectory("示例 项目");
    var src = project.CreateSubdirectory("src");
    string PathOf(string path) => Path.GetFullPath(path, project.FullName);
    void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
    void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git.exe")
        {
            WorkingDirectory = project.FullName, UseShellExecute = false,
            ArgumentList = { "-c", "core.hooksPath=.disabled-hooks" }
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Check(process.ExitCode == 0, $"临时仓库命令失败 {args[0]}");
    }

    project.CreateSubdirectory("dist");
    project.CreateSubdirectory("cache");
    foreach (var file in new[] { "src/名称.txt", "src/旧.md", "src/删除.md", ".DS_Store", "dist/a", "dist/b", "cache/隐藏" })
        File.WriteAllText(PathOf(file), file);
    var index = await WorkspaceIndex.LoadAsync(project.FullName, default);
    Check(await index.GetStatsAsync(default) == null, "普通目录不显示 Git 行数");
    var top = await index.ListAsync(project.FullName, false, default);
    Check(index.Changes.Count == 0 && top.Select(row => row.Entry.Name).SequenceEqual(["cache", "src"]), "普通目录排除规则");
    Check((await index.ListAsync(project.FullName, true, default)).Any(row => row.Entry.Name == "dist" && row.Hidden), "显示排除项");
    Check((await index.ListAsync(temp.FullName, true, default)).Count == 0, "禁止查看工作区外目录");
    Check((await index.SearchAsync("dist/", false, default)).Count == 0, "普通目录默认跳过构建文件");

    File.WriteAllText(PathOf(".gitignore"), "cache/\ndist/\n");
    Git("init", "-q");
    Git("add", "-f", "dist/a", ".gitignore", "src");
    File.AppendAllText(PathOf("src/名称.txt"), "\n追加一行");
    var written = File.GetLastWriteTimeUtc(PathOf(".git/index"));
    index = await WorkspaceIndex.LoadAsync(project.FullName, default);
    Check(await index.GetStatsAsync(default) == (7, 0), "首次提交前按当前文本行数统计新增");
    Check(written == File.GetLastWriteTimeUtc(PathOf(".git/index")), "读取状态不应重写 Git 索引");
    Check(index.Status(PathOf("dist/a")) == "A" && index.Status(src.FullName) == ".", "无提交仓库与父级变更标记");
    top = await index.ListAsync(project.FullName, false, default);
    Check(top.Select(row => row.Entry.Name).SequenceEqual(["dist", "src", ".gitignore"]), "已跟踪目录不应被隐藏");
    Check((await index.SearchAsync("dist/", false, default)).Single().Name == "a", "忽略目录内强制跟踪文件");
    Check((await index.SearchAsync("隐藏", true, default)).Single().Name == "隐藏", "搜索被忽略文件");
    Check((await index.SearchAsync(".git/", true, default)).Count == 0, "不得搜索 Git 元数据");
    File.WriteAllText(PathOf("src/名称.txt"), "src/名称.txt");
    Git("-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgSign=false", "commit", "-qm", "init");
    Git("mv", "src/旧.md", "src/新 名称.md");
    File.AppendAllText(PathOf("src/名称.txt"), "新增");
    Git("add", "src/名称.txt");
    File.AppendAllText(PathOf("src/名称.txt"), "再次修改");
    File.Delete(PathOf("src/删除.md"));
    File.WriteAllText(PathOf("new"), "");
    index = await WorkspaceIndex.LoadAsync(project.FullName, default);
    Check(index.Status(PathOf("new")) == "?" && index.Changes.Count == 4, "未跟踪文件和重命名计数");
    Check(await index.GetStatsAsync(default) == (1, 2), "暂存与未暂存的同一行仅算一次，空文件及纯重命名不计行数");
    File.WriteAllText(PathOf("[示例] new.txt"), "1\r\n2");
    File.WriteAllBytes(PathOf("binary"), [1, 0, 10]);
    File.WriteAllText(PathOf("large.txt"), new string('x', 256 * 1024 + 1));
    index = await WorkspaceIndex.LoadAsync(project.FullName, default);
    Check(await index.GetStatsAsync(default) == (3, 2), "未跟踪文本包含末尾无换行的行，跳过二进制和大文件");
    Git("add", "binary");
    index = await WorkspaceIndex.LoadAsync(project.FullName, default);
    Check(await index.GetStatsAsync(default) == (3, 2), "暂存的二进制文件不影响行数");
    index = await WorkspaceIndex.LoadAsync(src.FullName, default);
    Check(await index.GetStatsAsync(default) == (1, 2), "子目录不统计其他路径");
    try { await index.GetStatsAsync(new(true)); throw new Exception("统计未响应取消"); }
    catch (OperationCanceledException) { }
    Check(index.Changes.Count == 3 && index.Status(PathOf("src/新 名称.md")) == "R"
        && index.Status(PathOf("src/名称.txt")) == "M" && index.Status(PathOf("src/删除.md")) == "D", "子项目路径和变更类型");
    Check((await index.SearchAsync("名称.TXT", false, default)).Single().Name == "名称.txt", "文件名大小写");
    for (int i = 0; i < 101; i++) File.WriteAllText(PathOf($"src/{i}.data"), "");
    Check((await index.SearchAsync(".data", false, default)).Count == 100, "搜索结果上限");
    try { await index.SearchAsync("txt", false, new(true)); throw new Exception("未响应取消"); }
    catch (OperationCanceledException) { }
    Console.WriteLine("工作区目录、Git 状态、隐藏项、搜索及取消验证通过");
}
finally
{
    // Windows 上 Git 的对象文件可能为只读。
    foreach (var file in temp.EnumerateFiles("*", SearchOption.AllDirectories))
        if (file.IsReadOnly) file.IsReadOnly = false;
    temp.Delete(true);
}
