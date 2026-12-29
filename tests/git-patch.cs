#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../src/GitPatch.cs

using System.Diagnostics;
using PiLite;

var temp = Directory.CreateTempSubdirectory("pilite-diff-");
try
{
    void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git.exe") { WorkingDirectory = temp.FullName, UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new Exception($"临时仓库命令失败 {args[0]}");
    }
    var root = temp.CreateSubdirectory("示例 文件").FullName;
    const string name = "-[A].txt";
    string file = Path.Combine(root, name);
    Task<List<GitPatch.Row>> Read() => GitPatch.ReadAsync(root, name, default);
    Git("init", "-q");
    Git("config", "core.autocrlf", "false");
    File.WriteAllText(file, "原文\n");
    if (!(await Read()).Contains(new("+", "+原文", null, 1))) throw new Exception("未跟踪文件");
    Git("add", ".");
    if (!(await Read()).Contains(new("@", "已暂存"))) throw new Exception("首次提交前已暂存");
    Git("-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgSign=false", "commit", "-qm", "init");
    if ((await Read()).Count != 0) throw new Exception("未修改文件");
    File.WriteAllText(file, "已改\n");
    Git("add", ".");
    File.WriteAllText(file, "原文\n");
    var patch = await Read();
    if (!patch.Contains(new("@", "未暂存")) || !patch.Contains(new("+", "+已改", null, 1)) || !patch.Contains(new("-", "-已改", 1)))
        throw new Exception("暂存区和工作副本的变更必须分别显示");
    File.Delete(file);
    if (!(await Read()).Contains(new("-", "-已改", 1))) throw new Exception("未暂存删除");
    Git("add", ".");
    if (!(await Read()).Contains(new("-", "-原文", 1))) throw new Exception("已暂存删除");
    File.WriteAllLines(file, Enumerable.Range(1, 20).Select(n => n.ToString()));
    Git("add", ".");
    File.WriteAllLines(file, Enumerable.Range(1, 20).Select(n => n is 2 or 18 ? "更新" : n.ToString()));
    var ranges = await Read();
    if (!ranges.Contains(new("@", "⋯  9 行未改动")) || !ranges.Contains(new("+", "+更新", null, 18)))
        throw new Exception("分段变更折叠行数或行号不正确");
    Console.WriteLine("Git 变更预览验证通过");
}
finally
{
    foreach (var file in temp.EnumerateFiles("*", SearchOption.AllDirectories))
        if (file.IsReadOnly) file.IsReadOnly = false;
    temp.Delete(true);
}

namespace PiLite
{
    static class UiLanguage { public static string T(string text) => text; }
}
