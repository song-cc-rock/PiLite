param([Parameter(Mandatory)][string]$InstallDir, [switch]$KeepData)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:OS -ne 'Windows_NT') {
  throw '仅允许在一次性 GitHub 托管 Windows 运行器上执行'
}
$temp = Get-Item -LiteralPath (Resolve-Path -LiteralPath $env:RUNNER_TEMP).ProviderPath
$dir = Get-Item -LiteralPath (Resolve-Path -LiteralPath $InstallDir).ProviderPath
if (!$dir.PSIsContainer -or $dir.Name -ne 'client' -or $dir.Parent.Name -notmatch '^PiLite QA [a-z0-9_-]+$' -or
    $dir.Parent.Parent.FullName -ne $temp.FullName) { throw '安装目录不在预期的临时测试目录内' }
$exe = Get-Item -LiteralPath (Join-Path $dir.FullName 'uninstall.exe')
$app = Get-Item -LiteralPath (Join-Path $dir.FullName 'pilite.exe')
foreach ($item in $temp, $dir.Parent, $dir, $exe, $app) {
  if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '测试路径不能包含链接或联接点' }
}

# 仅操作本进程启动的 NSIS 窗口。内置复选框没有控件 ID，按内层对话框和文案识别。
Add-Type -Namespace PiLite -Name NSIS -MemberDefinition @'
[DllImport("user32.dll", CharSet=CharSet.Unicode)]
static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
[DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr parent, int id);
[DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
[DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr wp, IntPtr lp);
[DllImport("user32.dll", CharSet=CharSet.Unicode)]
static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr wp, System.Text.StringBuilder lp, uint flags, uint ms, out IntPtr result);
static int Send(IntPtr h, uint msg, System.Text.StringBuilder text) {
  IntPtr result;
  if (SendMessageTimeout(h, msg, (IntPtr)(text == null ? 0 : text.Capacity), text, 2, 2000, out result) == IntPtr.Zero)
    throw new Exception("NSIS 窗口无响应");
  return result.ToInt32();
}
public static string Caption(IntPtr h) {
  var text = new System.Text.StringBuilder(256);
  Send(h, 0x000D, text);
  return text.ToString().Replace("&", "");
}
public static IntPtr FindCheckbox(IntPtr window) {
  var page = FindWindowEx(window, IntPtr.Zero, "#32770", null);
  if (page == IntPtr.Zero) return IntPtr.Zero;
  var button = IntPtr.Zero;
  while ((button = FindWindowEx(page, button, "Button", null)) != IntPtr.Zero) {
    var label = Caption(button);
    if (label == "Delete the application data" || label == "删除应用程序数据") return button;
  }
  return IntPtr.Zero;
}
public static int CheckState(IntPtr h) { return Send(h, 0xF0, null); }
public static void Toggle(IntPtr h) { Send(h, 0xF5, null); }
public static void Click(IntPtr h) {
  if (!PostMessage(h, 0xF5, IntPtr.Zero, IntPtr.Zero)) throw new Exception("无法点击 NSIS 按钮");
}
'@

# 最后一个参数不加引号，避免 NSIS 从临时副本重启。不要用 /DELETEAPPDATA 影响默认值。
$proc = Start-Process -FilePath $exe.FullName -ArgumentList "_?=$($dir.FullName)" -WindowStyle Normal -PassThru
$deadline = [DateTime]::UtcNow.AddSeconds(25)
$zero = [IntPtr]::Zero
do {
  if ($proc.WaitForExit(150)) { throw '卸载程序在显示确认页之前退出' }
  $proc.Refresh()
  $window = $proc.MainWindowHandle
  if ($window -eq $zero) { continue }
  $check = [PiLite.NSIS]::FindCheckbox($window)
  $button = [PiLite.NSIS]::GetDlgItem($window, 1)
  if ($check -ne $zero -and [PiLite.NSIS]::IsWindowEnabled($button) -and
      [PiLite.NSIS]::Caption($button) -match '^(Uninstall|卸载)') { break }
} while ([DateTime]::UtcNow -lt $deadline)
if ([DateTime]::UtcNow -ge $deadline) { throw '未找到 NSIS 卸载确认按钮和删除数据复选框' }
if ([PiLite.NSIS]::CheckState($check) -ne 1) { throw '删除应用程序数据未默认勾选' }
if ($KeepData) {
  [PiLite.NSIS]::Toggle($check)
  if ([PiLite.NSIS]::CheckState($check) -ne 0) { throw '未能取消勾选' }
}
Write-Host "已验证默认勾选，保留数据 = $KeepData"
[PiLite.NSIS]::Click($button)
$deadline = [DateTime]::UtcNow.AddSeconds(120)
while (!$proc.WaitForExit(250)) {
  if ([DateTime]::UtcNow -ge $deadline) { throw '等待卸载结束超时' }
  if ([PiLite.NSIS]::IsWindowEnabled($button) -and [PiLite.NSIS]::Caption($button) -match '^(Close|Finish|关闭|完成)') {
    [PiLite.NSIS]::Click($button)
    $button = $zero
  }
}
if ($proc.ExitCode -ne 0 -or (Test-Path -LiteralPath $app.FullName)) { throw "卸载失败，退出码 $($proc.ExitCode)" }
