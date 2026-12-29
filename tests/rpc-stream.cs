#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using PiLite;

var agent = typeof(MainWindow).Assembly.GetType("PiLite.Agent")!;
var read = agent.GetMethod("ReadMessages", BindingFlags.Static | BindingFlags.NonPublic)!;
// 让中文字符跨过读取边界，连续发送小事件、大历史响应和没有末尾换行的事件。
var first = new string('x', 16382) + "截图";
var history = new string('a', 4 * 1024 * 1024);
using var stream = new MemoryStream(Encoding.UTF8.GetBytes($"\"{first}\"\r\n\n1\n\"{history}\"\n2\n3"));
var messages = (IAsyncEnumerable<JsonElement>)read.Invoke(null, [stream])!;
var results = new List<JsonElement>();
await foreach (var message in messages) results.Add(message);
// 缓冲区已复用，先前分派的异步事件仍应可读。
if (results.Count != 5 || results[0].GetString() != first || results[1].GetInt32() != 1 ||
    results[2].GetString() != history || results[3].GetInt32() != 2 || results[4].GetInt32() != 3)
    throw new Exception("RPC 消息丢失或分帧错误");
Console.WriteLine("RPC 分片、连续消息和大历史响应验证通过");
