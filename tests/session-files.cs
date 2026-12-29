#!/usr/bin/env dotnet
#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:include ../src/SessionFiles.cs
#:include ../src/WorkspaceFiles.cs

using System.Text.Json;
using System.Runtime.InteropServices;
using PiLite;

[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
static extern bool CreateHardLink(string link, string target, nint attributes);

static void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
}
static void Reject(Action action)
{
    try { action(); }
    catch (IOException) { return; }
    throw new Exception("未拒绝无效会话");
}

var temp = Directory.CreateTempSubdirectory("pilite-sessions-");
try
{
    var folder = Preferences.SessionsPath = temp.CreateSubdirectory("sessions").FullName;
    var root = temp.CreateSubdirectory("示例 项目").FullName;
    var id = Guid.CreateVersion7().ToString();
    string file = $"2026-12-20T12-01-02-000Z_{id}.jsonl";
    var path = Path.Combine(folder, file);
    var session = new Session(root, path, "标题\"<&>");
    string header = JsonSerializer.Serialize(new { type = "session", version = 3, id, timestamp = "2026-12-20T12:01:02.000Z", cwd = root });
    string original = header + "\n" + """
        {"type":"message","id":"a","parentId":null,"message":{"role":"user","content":"你好 <&>"}}
        {"type":"message","id":"b","parentId":"a","message":{"role":"assistant","content":"孤立分支"}}
        {"type":"message","id":"c","parentId":"a","message":{"role":"toolResult","content":"工具结果"}}
        {"type":"message","id":"d","parentId":"c","message":{"role":"assistant","content":[{"type":"thinking","thinking":"思考内容"},{"type":"text","text":"答复"},{"type":"image","data":"原始图片"},{"type":"toolCall","text":"工具参数"}]}}
        """ + "\n";
    Check(SessionFiles.IsImageTitle($"［图片］{id}.png 文件的…") && SessionFiles.IsImageTitle($"{id}.jpg")
        && !SessionFiles.IsImageTitle($"修复 {id}.png"), "旧版图片标题识别错误");
    File.WriteAllText(path, header + "\n" + """
        {"type":"message","message":{"role":"user","content":[{"type":"image","data":"abc"},{"type":"text","text":"文件的Hover交互样式有点问题，帮我修复一下。"}]}}
        """);
    Check(SessionFiles.RecoverImageTitle(session) == "文件的Hover交互样式有点问题，帮我修复一下。", "应恢复完整图文标题");
    var target = Path.Combine(temp.FullName, "新目录", "sessions");
    SessionFiles.CreatePrivateDirectory(target);
    var snapshot = SessionFiles.CopyTo(session, target);
    Check(File.ReadAllBytes(snapshot).SequenceEqual(File.ReadAllBytes(path)), "图片会话复制不完整");
    File.AppendAllText(path, "\n");
    SessionFiles.CopyTo(session, target);
    SessionFiles.CopyTo(session, target);
    Check(File.ReadAllBytes(snapshot).SequenceEqual(File.ReadAllBytes(path)), "未补齐迁移期间的新增内容");
    File.WriteAllText(snapshot, "另一份记录");
    Reject(() => SessionFiles.CopyTo(session, target));
    Check(File.ReadAllText(snapshot) == "另一份记录", "不应覆盖冲突的历史文件");
    Check(SessionFiles.MessageTitle("  ") == "图片", "纯图片不应使用文件名");
    File.WriteAllText(path, original);
    Check(SessionFiles.RecoverImageTitle(session) == null, "普通对话不应修改标题");
    Check(SessionFiles.ReadId(session) == id, "未取得真实 UUID");
    var quote = SessionFiles.Quote(session);
    Check(quote.Contains(id) && quote.Contains("你好 &lt;&amp;&gt;") && quote.Contains("答复")
        && !new[] { "孤立分支", "工具", "思考内容", "原始图片", root, path }.Any(quote.Contains), "引用泄露其他内容");
    var typed = "原文 <session-reference>用户内容</session-reference>";
    var label = "引用 · " + session.Title;
    Check(SessionFiles.CompactQuotes($"{typed}\n\n{quote}\n\n{quote}\n［图片］") == $"{typed}\n\n{label}\n\n{label}\n［图片］",
        "历史中混合引用和图片时丢失用户内容");
    Check(SessionFiles.CompactQuotes(quote.Replace("PiLite", "Other")) == quote.Replace("PiLite", "Other"), "误折叠普通标签");
    var fork = await SessionFiles.ForkAsync(session, "副本");
    var copy = session with { Id = fork };
    Check(SessionFiles.ReadId(copy) != id && File.ReadAllText(path) == original, "分支不独立或覆盖了源文件");
    Check(!File.ReadAllText(fork).Contains("孤立分支") && SessionFiles.Quote(copy).Contains("答复"), "分支链不正确");
    File.AppendAllText(fork, JsonSerializer.Serialize(new { type = "message", id = "e", parentId = (string?)null,
        message = new { role = "user", content = typed + "\n\n" + quote } }) + "\n");
    var nested = SessionFiles.Quote(copy);
    Check(nested.Contains("用户内容") && nested.Contains("引用 · 标题") && !nested.Contains("答复"), "重复转发引用正文或丢失用户文本");
    var outside = Path.Combine(temp.FullName, file);
    File.WriteAllText(outside, original);
    foreach (var invalid in new[] { session with { Engine = "Codex" }, session with { Root = folder },
        session with { Id = outside }, session with { Id = Path.Combine(folder, "other.jsonl") } })
        Reject(() => SessionFiles.Recycle(invalid));
    Check(File.Exists(path) && File.Exists(outside), "误删文件");
    File.AppendAllText(path, JsonSerializer.Serialize(new { type = "message", id = "e", parentId = "d",
        message = new { role = "user", content = new string('x', 90000) + "末尾" } }) + "\n");
    quote = SessionFiles.Quote(session);
    Check(quote.Length <= 40000 && quote.Contains("末尾"), "引用长度");
    File.WriteAllText(path, header.Replace(id, Guid.NewGuid().ToString()));
    Reject(() => SessionFiles.Recycle(session));
    File.Delete(path);
    Check(CreateHardLink(path, outside, 0), "未能创建测试硬链接");
    Reject(() => SessionFiles.ReadId(session));
    if (args.Contains("--recycle"))
    {
        SessionFiles.Recycle(copy);
        Check(!File.Exists(fork) && File.Exists(outside), "未仅回收指定副本");
    }
    Console.WriteLine("会话 ID、分支、引用和删除范围验证通过");
}
finally { temp.Delete(true); }

namespace PiLite
{
    record Session(string Root, string Id, string Title, string Engine = "Pi", bool IsSide = false);
    static class Preferences { public static string SessionsPath = ""; }
    static class UiLanguage { public static string T(string text) => text; }
}
