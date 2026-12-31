param([int]$AppPid, [string]$OutputPath)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Hosted runner only' }
Get-CimInstance Win32_Process -Filter "ParentProcessId=$AppPid" | ForEach-Object {
  $port = [regex]::Match($_.CommandLine, '--remote-debugging-port=\d+').Value
  Write-Host "Child: $($_.Name) $port"
}
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class WindowEvidence {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w, IntPtr dc, uint flags);
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr w, out Rect r);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr w);
  public struct Rect { public int x, y, width, height; }
}
'@
$app = Get-Process -Id $AppPid
$hwnd = $app.MainWindowHandle
Write-Host "Window: $hwnd, responding: $($app.Responding), DPI: $([WindowEvidence]::GetDpiForWindow($hwnd))"
$r = New-Object WindowEvidence+Rect
if (!$hwnd -or ![WindowEvidence]::GetClientRect($hwnd,[ref]$r)) { throw 'No client area' }
$bmp = New-Object System.Drawing.Bitmap($r.width,$r.height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$dc = $g.GetHdc()
try { if (![WindowEvidence]::PrintWindow($hwnd,$dc,3)) { throw 'Capture failed' } }
finally { $g.ReleaseHdc($dc); $g.Dispose() }
$bmp.Save($OutputPath,[System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
