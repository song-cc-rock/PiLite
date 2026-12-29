using System.Text.Json;

namespace PiLite;

internal static class TokenActivity
{
    sealed record Usage(long Input, long Output, long CacheRead, long CacheWrite);
    sealed record Message(string Role, Usage? Usage);
    sealed record Entry(string? Id, DateTimeOffset Timestamp, string Type, Message? Message, Usage? Usage);

    internal static Dictionary<DateOnly, long> Read(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        var totals = new Dictionary<DateOnly, long>();
        var seen = new HashSet<(string, DateTimeOffset)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl", options))
        {
            try
            {
                using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                while (reader.ReadLine() is { } line)
                {
                    if (!line.Contains("\"usage\"")) continue;
                    Entry? entry;
                    try { entry = JsonSerializer.Deserialize<Entry>(line, JsonSerializerOptions.Web); }
                    catch (JsonException) { continue; }
                    if (entry == null || entry.Timestamp == default) continue;
                    var usage = entry.Type switch
                    {
                        "message" when entry.Message?.Role is "assistant" or "toolResult" => entry.Message.Usage,
                        "usage" or "compaction" or "branch_summary" => entry.Usage,
                        _ => null
                    };
                    if (usage == null) continue;
                    long tokens = usage.Input + usage.Output + usage.CacheRead + usage.CacheWrite;
                    if (tokens <= 0) continue;
                    // 复制和派生会话保留原条目的 ID 和时间戳，共享历史只计一次。
                    if (entry.Id != null && !seen.Add((entry.Id, entry.Timestamp))) continue;
                    var day = DateOnly.FromDateTime(entry.Timestamp.LocalDateTime);
                    totals[day] = totals.GetValueOrDefault(day) + tokens;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return totals;
    }
}
