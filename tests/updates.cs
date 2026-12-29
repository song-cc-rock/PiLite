#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using PiLite;

// 只验证合成的正式版本元数据和内存字节，不发请求、不启动安装程序。
var type = typeof(MainWindow).Assembly.GetType("PiLite.AppUpdate")!;
const string name = "PiLite-99.1.2-win-x64-setup.exe";
const string url = "https://github.com/song-cc-rock/PiLite/releases/download/v99.1.2/";
var assets = new[] { name, "SHA256SUMS.txt" }.Select(n => new { name = n, browser_download_url = url + n }).ToArray();
object? Parse(string tag = "v99.1.2", bool draft = false, bool prerelease = false, string replace = "", string with = "")
{
    var json = JsonSerializer.Serialize(new { tag_name = tag, draft, prerelease, assets });
    if (replace != "") json = json.Replace(replace, with);
    using var doc = JsonDocument.Parse(json);
    return type.GetMethod("Parse")!.Invoke(null, [doc.RootElement]);
}
void Reject(Func<object?> parse)
{
    try { parse(); }
    catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { return; }
    throw new Exception("未拒绝无效版本或资产");
}
var update = Parse() ?? throw new Exception("正式版本识别失败");
if (Parse("v0.0.0") != null) throw new Exception("不应提示降级");
Reject(() => Parse("v99.1.2-beta"));
Reject(() => Parse("v99.1.2.0"));
Reject(() => Parse(draft: true));
Reject(() => Parse(prerelease: true));
Reject(() => Parse(replace: "github.com", with: "github.com.example.org"));
Reject(() => Parse(replace: "SHA256SUMS.txt", with: "other.txt"));
Reject(() => Parse(replace: "x64", with: "x86"));

string checksum = Convert.ToHexStringLower(SHA256.HashData("PiLite"u8)) + "  " + name;
async Task Verify(string content, string sum)
{
    using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
    await (Task)type.GetMethod("Verify")!.Invoke(update, [stream, sum])!;
}
await Verify("PiLite", checksum);
foreach (var (content, sum) in new[] { ("被更改", checksum), ("PiLite", checksum + ".bak") })
{
    try { await Verify(content, sum); }
    catch (InvalidDataException) { continue; }
    throw new Exception("未拒绝安装包或校验文件异常");
}
Console.WriteLine("正式版本、资产地址和 SHA256 校验通过");
