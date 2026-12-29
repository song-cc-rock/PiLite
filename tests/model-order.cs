#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.Reflection;
using PiLite;

// 只用合成模型目录，不读取账号或请求服务商。
var type = typeof(MainWindow).Assembly.GetType("PiLite.ModelInfo")!;
var display = type.GetMethod("ForDisplay", BindingFlags.Static | BindingFlags.NonPublic)!;
void Check(string[] ids, params int[] expected)
{
    var models = Array.CreateInstance(type, ids.Length);
    for (int i = 0; i < ids.Length; i++)
        models.SetValue(Activator.CreateInstance(type, ids[i], ids[i], null), i);
    var actual = (Array)display.Invoke(null, [models, new[] { "custom" }])!;
    if (!actual.Cast<object>().SequenceEqual(expected.Select(i => models.GetValue(i))))
        throw new Exception($"模型排序错误 {string.Join(", ", ids)}");
}

Check(["openai/chat-latest", "openai/gpt-6.2-astra", "openai/gpt-6.2-sol", "openai/gpt-6.3-astra-healthcare",
    "openai/gpt-6.3-astra", "openai-codex/gpt-6-healthcare"], 4, 1, 2, 0);
Check(["pi/claude-opus-4-8", "pi/claude-sonnet-5-6", "pi/claude-opus-5-5", "pi/claude-sonnet-5-10"], 2, 0, 3, 1);
Check(["pi/k3-256k", "pi/k3.1-pro", "pi/k3.2-flash", "pi/qwen3-7b", "pi/qwen3-70b", "pi/qwen3.5-plus"], 2, 1, 0, 5, 3, 4);
Check(["pi/model-2025-12-01", "pi/model-20260101", "pi/model-2025-12-31"], 1, 2, 0);
Check(["custom/a-1", "pi/gpt-6.9", "custom/a-2", "pi/gpt-6.10", "pi/gpt-6-healthcare"], 0, 2, 3, 1, 4);
Console.WriteLine("模型过滤、版本和日期排序、手填顺序验证通过");
