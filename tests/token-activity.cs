#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../src/TokenActivity.cs

using PiLite;

var temp = Directory.CreateTempSubdirectory("pilite-activity-");
try
{
    var copy = Path.Combine(temp.FullName, "分支");
    if (TokenActivity.Read(copy).Count != 0) throw new Exception("首次使用应返回空统计");
    Directory.CreateDirectory(copy);
    var file = Path.Combine(temp.FullName, "原会话.jsonl");
    const string shared = """{"type":"message","id":"a","timestamp":"2026-02-10T20:00:00Z","message":{"role":"assistant","usage":{"input":1,"output":2,"cacheRead":3,"cacheWrite":4,"reasoning":1,"totalTokens":10}}}""";
    File.WriteAllLines(file, [
        shared,
        """{"type":"message","id":"b","timestamp":"2026-02-10T20:00:00Z","message":{"role":"toolResult","usage":{"input":5}}}""",
        """{"type":"message","timestamp":"2026-02-10T20:00:00Z","message":{"role":"user","usage":{"input":99}}}""",
        """{"usage":""",
        """{"type":"compaction","id":"c","timestamp":"2026-02-10T20:00:00Z","usage":{"output":6}}"""
    ]);
    File.WriteAllLines(Path.Combine(copy, "复制.jsonl"), [
        shared,
        """{"type":"usage","id":"a","timestamp":"2026-02-11T20:00:00Z","usage":{"cacheRead":7}}""",
        """{"type":"branch_summary","id":"d","timestamp":"2026-02-11T20:00:00Z","usage":{"output":8}}"""
    ]);
    using var writer = File.Open(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
    writer.Write("{\"usage\":"u8);
    writer.Flush();
    var totals = TokenActivity.Read(temp.FullName);
    var day = DateOnly.FromDateTime(DateTimeOffset.Parse("2026-02-10T20:00:00Z").LocalDateTime);
    if (totals.Count != 2 || totals[day] != 21 || totals[day.AddDays(1)] != 15)
        throw new Exception("每日用量或复制会话去重不正确");
    Console.WriteLine("本地日期、用量分类、复制去重、损坏行和写入中会话验证通过");
}
finally { temp.Delete(true); }
