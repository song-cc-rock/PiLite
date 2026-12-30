#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../src/PiLite.csproj

using System.IO;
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
await Verify("PiLite");
try { await Verify("被更改"); }
catch (InvalidDataException) { Console.WriteLine("正式版本、安装包地址和 SHA256 校验通过"); return; }
throw new Exception("未拒绝被更改的安装包");
