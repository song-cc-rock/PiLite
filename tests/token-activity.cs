#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../src/TokenActivity.cs

using PiLite;

var temp = Directory.CreateTempSubdirectory("pilite-activity-");
try
{
    var copy = Path.Combine(temp.FullName, "分支");
    if (TokenActivity.Read(copy).Daily.Count != 0) throw new Exception("首次使用应返回空统计");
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
    var totals = TokenActivity.Read(temp.FullName).Daily;
    var day = DateOnly.FromDateTime(DateTimeOffset.Parse("2026-02-10T20:00:00Z").LocalDateTime);
    if (totals.Count != 2 || totals[day] != 21 || totals[day.AddDays(1)] != 15)
        throw new Exception("每日用量或复制会话去重不正确");
    File.WriteAllLines(Path.Combine(copy, "跨年.jsonl"), [
        """{"type":"message","timestamp":"2025-12-30T12:00:00Z","message":{"role":"user"}}""",
        """{"type":"message","timestamp":"2025-12-30T12:00:01Z","message":{"role":"assistant","stopReason":"aborted"}}""",
        """{"type":"usage","timestamp":"2025-12-31T12:00:00Z","usage":{"input":23}}""",
        """{"type":"message","timestamp":"2026-01-01T11:58:59Z","message":{"role":"user","timestamp":1767268739000}}""",
        """{"type":"message","timestamp":"2026-01-01T11:59:10Z","message":{"role":"assistant","stopReason":"toolUse","usage":{"input":1}}}""",
        """{"type":"message","timestamp":"2026-01-01T12:00:00.001Z","message":{"role":"assistant","stopReason":"stop","timestamp":1767268798000,"durationMs":2001,"usage":{"output":1}}}""",
        """{"type":"message","timestamp":"2026-01-02T12:00:00Z","message":{"role":"assistant","stopReason":"stop","usage":{"output":1}}}"""
    ]);
    var history = TokenActivity.Read(temp.FullName);
    var last = DateOnly.FromDateTime(DateTimeOffset.Parse("2026-01-02T12:00:00Z").LocalDateTime);
    if (history.LongestTask.TotalMilliseconds != 61001 || history.Daily.Values.Sum() != 62 || history.Daily.Values.Max() != 23)
        throw new Exception("应统计完整任务，排除空闲时间，累计和单日峰值应包含所有年份");
    if (history.Streaks(last) != (3, 3) || history.Streaks(last.AddDays(1)) != (3, 3) ||
        history.Streaks(last.AddDays(2)) != (3, 0) || history.Streaks(day.AddDays(1)) != (3, 2))
        throw new Exception("连续天数应跨年计算，间隔一整天后中断");
    Console.WriteLine("每日用量、复制去重、损坏行、写入中会话、跨年总览和任务计时验证通过");
}
finally { temp.Delete(true); }
