using System.Text.Json;

namespace PiLite;

// 只保留本次压缩的状态与计数，不在界面或配置中复制上下文摘要。
internal sealed record CompactionNotice(string Text, bool Success = false, bool Error = false)
{
    internal static CompactionNotice Completed(JsonElement result)
    {
        var text = UiLanguage.T("上下文压缩完成");
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("tokensBefore", out var before) && before.ValueKind == JsonValueKind.Number &&
            result.TryGetProperty("estimatedTokensAfter", out var after) && after.ValueKind == JsonValueKind.Number)
            text += " · " + string.Format(UiLanguage.T("{0:N0} → 约 {1:N0} tokens"), before.GetDouble(), after.GetDouble());
        return new(text, Success: true);
    }

    internal static CompactionNotice Failed(string reason)
    {
        const string prefix = "Compaction failed: ";
        if (reason.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) reason = reason[prefix.Length..];
        return reason switch
        {
            "Compaction cancelled" or "Compaction aborted" => new(UiLanguage.T("压缩已取消")),
            "Already compacted" => new(UiLanguage.T("上下文已压缩，没有新内容。")),
            "Nothing to compact (session too small)" => new(UiLanguage.T("当前对话较短，暂时无需压缩。")),
            _ => new(string.Format(UiLanguage.T("上下文压缩失败：{0}"), reason), Error: true)
        };
    }
}
