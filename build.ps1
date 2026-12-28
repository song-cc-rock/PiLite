param([switch]$Installer)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$out = "$PSScriptRoot\dist\PiLite"
$node = (Get-Command node.exe).Source
$license = Join-Path (Split-Path $node) LICENSE
if (!(Test-Path -LiteralPath $license)) { throw 'Node.js LICENSE not found' }
if ((& $node -p "process.arch") -ne 'x64') { throw 'Node.js x64 required' }

dotnet publish src\PiLite.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -o $out
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
Copy-Item -LiteralPath $node -Destination "$out\runtime\node.exe"
Copy-Item -LiteralPath $license -Destination "$out\runtime\Node-LICENSE.txt"
Copy-Item -LiteralPath runtime\package.json, runtime\package-lock.json -Destination "$out\runtime"
Copy-Item -Path 'assets\*.txt' -Destination $out
npm.cmd ci --prefix "$out\runtime" --omit=dev --ignore-scripts --no-audit --no-fund
if ($LASTEXITCODE) { throw 'npm ci failed' }
if ($Installer) {
    makensis.exe /INPUTCHARSET UTF8 /V3 installer.nsi
    if ($LASTEXITCODE) { throw 'makensis failed' }
}
Write-Host "$out\PiLite.exe"
