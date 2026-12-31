param([int]$AppPid, [string]$Evidence, [switch]$HistoryOnly)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Hosted runner only' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class NativeQA {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
'@
$app = Get-Process -Id $AppPid
$hwnd = $app.MainWindowHandle
if (!$hwnd) { throw 'No main window' }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
function Find-ItemByName([string]$label) {
  $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$label)
  $until = [DateTime]::UtcNow.AddSeconds(20)
  do {
    $item = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
    if ($item) { return $item }
    Start-Sleep -Milliseconds 250
  } while ([DateTime]::UtcNow -lt $until)
  $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
  $all | Select-Object -First 60 | ForEach-Object { Write-Host $_.Current.ControlType.ProgrammaticName $_.Current.Name }
  throw "Not found: $label"
}
function Invoke-Button([string]$label) {
  $button = Find-ItemByName $label
  $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Keys([string]$text) {
  for ($i = 0; $i -lt 10 -and [NativeQA]::GetForegroundWindow() -ne $hwnd; $i++) {
    [void][NativeQA]::SetForegroundWindow($hwnd)
    $editor.SetFocus()
    Start-Sleep -Milliseconds 300
  }
  if ([NativeQA]::GetForegroundWindow() -ne $hwnd) { throw 'PiLite not foreground' }
  [System.Windows.Forms.SendKeys]::SendWait($text)
  Start-Sleep -Milliseconds 400
}
function Capture([string]$name) {
  & powershell.exe -NoProfile -NonInteractive -File "$PSScriptRoot/window-evidence.ps1" $AppPid (Join-Path $Evidence "$name.png")
  if ($LASTEXITCODE) { throw 'Screenshot failed' }
}
# Keep the file ASCII-compatible for Windows PowerShell 5.1.
$save = -join [char[]](0x4fdd,0x5b58)
$settings = -join [char[]](0x8bbe,0x7f6e)
[void](Find-ItemByName $settings)
if (!$HistoryOnly) {
Capture 'welcome'
Invoke-Button $settings
[void](Find-ItemByName $save)
Capture 'settings'
Invoke-Button $save
Start-Sleep -Milliseconds 800
$editor = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Edit))
if (!$editor) { throw 'Missing chat editor after saving settings' }
$editor.SetFocus()
Keys 'Offline QA'
Keys '{ENTER}'
[void](Find-ItemByName 'PiLite QA response')
Capture 'chat'
Invoke-Button (-join [char[]](0x65b0,0x5efa))
$response = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'PiLite QA response')
$until = [DateTime]::UtcNow.AddSeconds(10)
while ($root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$response)) {
  if ([DateTime]::UtcNow -ge $until) { throw 'New session did not open' }
  Start-Sleep -Milliseconds 200
}
}
Invoke-Button 'Offline QA'
[void](Find-ItemByName 'PiLite QA response')
if ($HistoryOnly) { Capture 'restored-history' } else { Capture 'history' }
