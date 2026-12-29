using System.Text.Json;

namespace PiLite;

internal sealed class TokenActivity
{
    sealed record Usage(long Input, long Output, long CacheRead, long CacheWrite);
    sealed record Message(string Role, Usage? Usage, long? Timestamp, double? DurationMs, string? StopReason);
    sealed record Entry(string? Id, DateTimeOffset Timestamp, string Type, Message? Message, Usage? Usage);

    internal Dictionary<DateOnly, long> Daily { get; } = [];
    internal TimeSpan LongestTask { get; private set; }

    internal (int Longest, int Current) Streaks(DateOnly today)
    {
        int? previous = null;
        int longest = 0, current = 0;
        foreach (var day in Daily.Keys.Order())
        {
            if (day > today) break;
            current = day.DayNumber == previous + 1 ? current + 1 : 1;
            previous = day.DayNumber;
            longest = Math.Max(longest, current);
        }
        // 今天还没产生用量时，昨天的连续记录仍有效。
        return (longest, today.DayNumber - previous <= 1 ? current : 0);
    }

    internal static TokenActivity Read(string directory)
    {
        var activity = new TokenActivity();
        if (!Directory.Exists(directory)) return activity;
        var seen = new HashSet<(string, DateTimeOffset)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(directory, "*.jsonl", options))
        {
            try
            {
                using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                long? started = null;
                while (reader.ReadLine() is { } line)
                {
                    if (!line.Contains("\"usage\"") && !line.Contains("\"user\"") && !line.Contains("\"stopReason\"")) continue;
                    Entry? entry;
                    try { entry = JsonSerializer.Deserialize<Entry>(line, JsonSerializerOptions.Web); }
                    catch (JsonException) { continue; }
                    if (entry == null || entry.Timestamp == default) continue;
                    if (entry.Type == "message" && entry.Message is { } message)
                    {
                        if (message.Role == "user") started = message.Timestamp ?? entry.Timestamp.ToUnixTimeMilliseconds();
                        if (message.Role == "assistant" && started is long start && message.StopReason == "stop")
                        {
                            double end = message.Timestamp is long at && message.DurationMs is double ms
                                ? at + ms : entry.Timestamp.ToUnixTimeMilliseconds();
                            double elapsed = end - start;
                            if (elapsed > activity.LongestTask.TotalMilliseconds && elapsed < TimeSpan.MaxValue.TotalMilliseconds)
                                activity.LongestTask = TimeSpan.FromMilliseconds(elapsed);
                            started = null;
                        }
                        if (message.StopReason is "error" or "aborted" or "length") started = null;
                    }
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
                    activity.Daily[day] = activity.Daily.GetValueOrDefault(day) + tokens;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return activity;
    }
}
