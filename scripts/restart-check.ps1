param([string]$AppPath, [string]$Evidence)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Hosted runner only' }
$until = [DateTime]::UtcNow.AddSeconds(40)
$proc = $null
try {
  do {
    $proc = Get-Process -Name pilite -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $AppPath } | Select-Object -First 1
    if ($proc -and $proc.MainWindowHandle -and $proc.Responding) { break }
    Start-Sleep -Milliseconds 500
  } while ([DateTime]::UtcNow -lt $until)
  if (!$proc -or !$proc.MainWindowHandle -or !$proc.Responding) { throw 'Installer failed to restart the installed application' }
  Start-Sleep -Seconds 3
  & powershell.exe -NoProfile -NonInteractive -File "$PSScriptRoot/window-evidence.ps1" $proc.Id (Join-Path $Evidence 'restarted.png')
  if ($LASTEXITCODE) { throw 'Could not capture restarted client' }
  & powershell.exe -NoProfile -NonInteractive -File "$PSScriptRoot/native-check.ps1" $proc.Id $Evidence -HistoryOnly
  if ($LASTEXITCODE) { throw 'History could not be reopened after installer restart' }
  Write-Host 'Installer restarted the installed application; previous session and offline response reopened'
} finally {
  if ($proc -and !$proc.HasExited) { $proc.Kill(); $proc.WaitForExit(10000) | Out-Null }
}
