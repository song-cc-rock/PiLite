#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../src/FileSuggestions.cs

using PiLite;

var temp = Directory.CreateTempSubdirectory("pilite-suggest-");
try
{
    var root = temp.CreateSubdirectory("项目");
    var src = root.CreateSubdirectory("src");
    File.WriteAllText(Path.Combine(src.FullName, "示例 文件.cs"), "");
    File.WriteAllText(Path.Combine(root.FullName, "README.md"), "");
    foreach (var dir in new[] { root.CreateSubdirectory(".git"), root.CreateSubdirectory("node_modules"), temp.CreateSubdirectory("外部") })
        File.WriteAllText(Path.Combine(dir.FullName, "隐藏.txt"), "");

    void Check(string query, params string[] expected)
    {
        var actual = FileSuggestions.Find(root.FullName, query, default);
        if (!actual.SequenceEqual(expected)) throw new Exception($"查询 {query} 返回 {string.Join(", ", actual)}");
    }
    Check("", "src/", "README.md");
    Check(@"src\", "src/示例 文件.cs");
    Check("文件.CS", "src/示例 文件.cs");
    foreach (string query in new[] { "../外部/", "src/../../外部/", ".git/", "node_modules/", "隐藏", temp.FullName + "/" }) Check(query);
    for (int i = 0; i < 24; i++) File.WriteAllText(Path.Combine(src.FullName, $"{i}.txt"), "");
    if (FileSuggestions.Find(root.FullName, "src/", default).Length != 20) throw new Exception("结果数量异常");
    try { FileSuggestions.Find(root.FullName, "", new(true)); throw new Exception("未响应取消"); }
    catch (OperationCanceledException) { }
    Console.WriteLine("文件建议的路径、搜索、排除目录、数量和取消验证通过");
}
finally { temp.Delete(true); }
