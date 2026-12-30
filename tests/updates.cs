#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using PiLite;

// 仅使用合成的发布校验文件和内存字节，不联网、不启动安装程序。
var type = typeof(MainWindow).Assembly.GetType("PiLite.AppUpdate")!;
const string releases = "https://github.com/song-cc-rock/PiLite/releases/";
if ((string)type.GetField("Latest")!.GetRawConstantValue()! != releases + "latest/download/SHA256SUMS.txt")
    throw new Exception("检查更新应直接读取正式版校验文件，避免匿名 API 限流");

const string name = "PiLite-99.10.2-win-x64-setup.exe";
string hash = Convert.ToHexStringLower(SHA256.HashData("PiLite"u8));
string checksum = $"{hash}  {name}";
object? Parse(string text) => type.GetMethod("Parse")!.Invoke(null, [text]);
var update = Parse(checksum + "\r\n") ?? throw new Exception("正式版本识别失败");
if (!update.Equals(Parse(checksum + "\n")) || !update.Equals(Parse(checksum)))
    throw new Exception("校验文件换行格式不兼容");
var url = type.GetProperty("DownloadUrl", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(update);
if (!Equals(url, releases + "download/v99.10.2/" + name)) throw new Exception("安装包地址应锁定校验文件中的版本");
string current = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
if (Parse(checksum.Replace("99.10.2", "0.0.0")) != null || Parse(checksum.Replace("99.10.2", current)) != null)
    throw new Exception("不应提示降级或重复安装");
foreach (string bad in new[] { checksum[1..], "z" + checksum[1..], checksum + ".bak", checksum + "\n" + checksum,
    checksum.Replace(name, "../" + name), checksum.Replace("x64", "x86"), "<html>403</html>",
    checksum.Replace("99.10.2", "99.10.2-beta"), checksum.Replace("99.10.2", "99.10.2.0"), checksum.Replace("99.", "099.") })
{
    try { Parse(bad); }
    catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { continue; }
    throw new Exception("未拒绝无效的版本或校验文件");
}

async Task Verify(string content)
{
    using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
    await (Task)type.GetMethod("Verify")!.Invoke(update, [stream])!;
}
foreach (bool restart in new[] { false, true })
{
    var start = (System.Diagnostics.ProcessStartInfo)type.GetMethod("Installer")!.Invoke(update, [@"D:\PiLite", restart])!;
    if (start.Arguments != "/UPDATE" || start.UseShellExecute || start.Environment["PILITE_UPDATE_DIR"] != @"D:\PiLite" ||
        start.Environment["PILITE_UPDATE_RESTART"] != (restart ? "1" : "0"))
        throw new Exception("安装程序未收到正确的安装目录和重启选项");
}
// 模拟发布服务器，实际取消一次传输，校验续传位置和完整内容。
var payload = new byte[256 * 1024];
new Random(42).NextBytes(payload);
var release = Parse($"{Convert.ToHexStringLower(SHA256.HashData(payload))}  {name}")!;
using var partial = new MemoryStream();
using var pause = new CancellationTokenSource();
async Task Download(Func<HttpRequestMessage, HttpResponseMessage> reply, Action<int> report, CancellationToken token)
{
    using var client = new HttpClient(new FakeRelease(reply));
    await (Task)type.GetMethod("Download")!.Invoke(release, [client, partial, report, token])!;
}
try
{
    await Download(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) },
        p => { if (p == 50) pause.Cancel(); }, pause.Token);
    throw new Exception("未暂停下载");
}
catch (OperationCanceledException) when (pause.IsCancellationRequested) { }
int offset = payload.Length / 2;
if (partial.Length != offset) throw new Exception("暂停没有保留断点");
var reports = new List<int>();
await Download(request =>
{
    if (request.Headers.Range?.Ranges.Single().From != offset) throw new Exception("续传起点错误");
    var content = new ByteArrayContent(payload[offset..]);
    content.Headers.ContentRange = new ContentRangeHeaderValue(offset, payload.Length - 1, payload.Length);
    return new(HttpStatusCode.PartialContent) { Content = content };
}, reports.Add, default);
if (reports.First() != 50 || reports.Last() != 100 || !partial.ToArray().SequenceEqual(payload)) throw new Exception("续传进度或内容错误");
partial.SetLength(offset);
await Download(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) }, _ => { }, default);
if (!partial.ToArray().SequenceEqual(payload)) throw new Exception("忽略 Range 时应重下完整文件");
using (var client = new HttpClient(new FakeRelease(request =>
{
    if (request.RequestUri?.AbsoluteUri != releases + "latest/download/SHA256SUMS.txt" || request.Headers.CacheControl?.NoCache != true)
        throw new Exception("恢复下载前应重新检查最新版本");
    return new(HttpStatusCode.OK) { Content = new StringContent(checksum.Replace("99.10.2", "99.10.3")) };
})))
{
    var check = (Task)type.GetMethod("FetchLatest")!.Invoke(null, [client, CancellationToken.None])!;
    await check;
    if (!Equals(check.GetType().GetProperty("Result")!.GetValue(check), Parse(checksum.Replace("99.10.2", "99.10.3"))))
        throw new Exception("未识别暂停期间发布的新版本");
}
Console.WriteLine("暂停、断点续传、完整下载回退及新版检查通过");
await Verify("PiLite");
try { await Verify("被更改"); }
catch (InvalidDataException) { Console.WriteLine("正式版本、安装包地址和 SHA256 校验通过"); return; }
throw new Exception("未拒绝被更改的安装包");

sealed class FakeRelease(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(reply(request));
}
