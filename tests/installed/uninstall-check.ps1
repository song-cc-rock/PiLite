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

# 在本次启动的卸载进程内查找复选框，不依赖窗口层数、前台焦点和按钮文案。
Add-Type -Namespace PiLite -Name NSIS -MemberDefinition @'
delegate bool Visit(IntPtr h, IntPtr param);
[DllImport("user32.dll")] static extern bool EnumWindows(Visit visit, IntPtr param);
[DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Visit visit, IntPtr param);
[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
[DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
[DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h, int id);
[DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
[DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll", CharSet=CharSet.Unicode)]
static extern int GetClassName(IntPtr h, System.Text.StringBuilder text, int len);
[DllImport("user32.dll", CharSet=CharSet.Unicode)]
static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
[DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
[DllImport("user32.dll", EntryPoint="SendMessageW", CharSet=CharSet.Unicode)]
static extern IntPtr GetText(IntPtr h, int msg, IntPtr w, [Out] System.Text.StringBuilder text);
public static string Caption(IntPtr h) {
  var text = new System.Text.StringBuilder(256);
  GetText(h, 13, (IntPtr)256, text);
  return text.ToString();
}
public static IntPtr[] Find(int pid, bool report) {
  var pair = new IntPtr[2];
  EnumWindows((window, unused) => {
    int owner;
    GetWindowThreadProcessId(window, out owner);
    if (owner != pid) return true;
    if (report) Console.WriteLine("窗口 " + Caption(window));
    EnumChildWindows(window, (child, p) => {
      var cls = new System.Text.StringBuilder(64);
      GetClassName(child, cls, 64);
      var style = GetWindowLong(child, -16) & 15;
      if (report) Console.WriteLine("{0} {1} {2}", cls, style, Caption(child));
      if (cls.ToString() == "Button" && (style == 2 || style == 3) && IsWindowVisible(child)) {
        pair[0] = child;
        pair[1] = GetDlgItem(window, 1);
      }
      return true;
    }, IntPtr.Zero);
    return true;
  }, IntPtr.Zero);
  return pair;
}
public static int CheckState(IntPtr h) { return SendMessage(h, 0xF0, IntPtr.Zero, IntPtr.Zero).ToInt32(); }
public static void Toggle(IntPtr h) { SendMessage(h, 0xF5, IntPtr.Zero, IntPtr.Zero); }
public static void Click(IntPtr h) {
  if (!PostMessage(h, 0xF5, IntPtr.Zero, IntPtr.Zero)) throw new Exception("无法点击 NSIS 按钮");
}
'@

# 最后一个参数不加引号，避免 NSIS 从临时副本重启。不要用 /DELETEAPPDATA 影响默认值。
$proc = Start-Process -FilePath $exe.FullName -ArgumentList "_?=$($dir.FullName)" -WindowStyle Normal -PassThru
$deadline = [DateTime]::UtcNow.AddSeconds(25)
$zero = [IntPtr]::Zero
do {
  if ($proc.WaitForExit(200)) { throw '卸载程序在显示确认页之前退出' }
  $check, $button = [PiLite.NSIS]::Find($proc.Id, $false)
  if ($check -ne $zero -and $button -ne $zero -and [PiLite.NSIS]::IsWindowEnabled($button)) { break }
  if ([DateTime]::UtcNow -ge $deadline) {
    [void][PiLite.NSIS]::Find($proc.Id, $true)
    throw '未找到 NSIS 卸载确认按钮和删除数据复选框'
  }
} while ($true)
Write-Host ([PiLite.NSIS]::Caption($check)) ([PiLite.NSIS]::Caption($button))
if ([PiLite.NSIS]::CheckState($check) -ne 1) { throw '删除应用程序数据未默认勾选' }
if ($KeepData) {
  [PiLite.NSIS]::Toggle($check)
  if ([PiLite.NSIS]::CheckState($check) -ne 0) { throw '未能取消勾选' }
}
Write-Host "已验证默认勾选，保留数据 = $KeepData"
[PiLite.NSIS]::Click($button)
$deadline = [DateTime]::UtcNow.AddSeconds(120)
while (!$proc.WaitForExit(250)) {
  if ([DateTime]::UtcNow -ge $deadline) { [void][PiLite.NSIS]::Find($proc.Id, $true); throw '等待卸载结束超时' }
  if ([PiLite.NSIS]::IsWindowEnabled($button) -and [PiLite.NSIS]::Caption($button) -match 'Close|Finish|关闭|完成') {
    [PiLite.NSIS]::Click($button)
    $button = $zero
  }
}
if ($proc.ExitCode -ne 0 -or (Test-Path -LiteralPath $app.FullName)) { throw "卸载失败，退出码 $($proc.ExitCode)" }
