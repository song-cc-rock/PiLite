param([switch]$Installer)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$out = "$PSScriptRoot\dist\PiLite"
$node = (Get-Command node.exe).Source
$license = Join-Path (Split-Path $node) LICENSE
if (!(Test-Path -LiteralPath $license)) { throw 'Node.js LICENSE not found' }
if ((& $node -p "process.arch") -ne 'x64') { throw 'Node.js x64 required' }

# npm 只重建 node_modules，可与 .NET 发布并行。两者完成后再启动压缩。
$runtime = Join-Path $out 'runtime'
New-Item -ItemType Directory -Path $runtime -Force | Out-Null
Copy-Item -LiteralPath runtime\package.json, runtime\package-lock.json -Destination $runtime
$npm = Start-Process -FilePath (Get-Command npm.cmd).Source -WorkingDirectory $runtime -NoNewWindow -PassThru `
    -ArgumentList 'ci --omit=dev --ignore-scripts --no-audit --no-fund --prefer-offline'
try {
    dotnet publish src\PiLite.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -o $out
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }
} finally {
    $npm.WaitForExit()
}
if ($npm.ExitCode) { throw 'npm ci failed' }
Copy-Item -LiteralPath $node -Destination "$out\runtime\node.exe"
Copy-Item -LiteralPath $license -Destination "$out\runtime\Node-LICENSE.txt"
Copy-Item -Path 'assets\*.txt' -Destination $out
if ($Installer) {
    makensis.exe /INPUTCHARSET UTF8 /V3 installer.nsi
    if ($LASTEXITCODE) { throw 'makensis failed' }
}
Write-Host "$out\PiLite.exe"
