param([switch]$Installer)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$out = "$PSScriptRoot\dist\PiLite"
$node = (Get-Command node.exe).Source
$license = Join-Path (Split-Path $node) LICENSE
if (!(Test-Path -LiteralPath $license)) { throw 'Node.js LICENSE not found' }
if ((& $node -p "process.arch") -ne 'x64') { throw 'Node.js x64 required' }

# 本地迭代复用已安装的依赖，生成安装包时始终从锁文件干净安装。
$runtime = Join-Path $out 'runtime'
New-Item -ItemType Directory -Path $runtime -Force | Out-Null
Copy-Item -LiteralPath runtime\package.json, runtime\package-lock.json -Destination $runtime
$install = if ($Installer) { 'ci --include=dev' } else { 'install --no-save --omit=dev' }
$npm = Start-Process -FilePath (Get-Command npm.cmd).Source -WorkingDirectory $runtime -NoNewWindow -PassThru `
    -ArgumentList "$install --ignore-scripts --no-audit --no-fund --prefer-offline"
try {
    dotnet publish src\PiLite.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -o $out
    if ($LASTEXITCODE) { throw 'dotnet publish failed' }
} finally {
    $npm.WaitForExit()
}
if ($npm.ExitCode) { throw "npm $install failed" }
Copy-Item -LiteralPath $node -Destination "$out\runtime\node.exe"
Copy-Item -LiteralPath $license -Destination "$out\runtime\Node-LICENSE.txt"
Copy-Item -Path 'assets\*.txt' -Destination $out
if ($Installer) {
    # 只合并模型 SDK 的 Node 入口和 TypeBox 的公共入口，保留动态加载的 Pi 模块与资源路径。
    Push-Location "$runtime\node_modules"
    try {
        $esbuild = '.\@esbuild\win32-x64\esbuild.exe'
        $options = '--bundle', '--minify', '--keep-names', '--platform=node', '--target=node24',
            '--packages=external', '--legal-comments=inline', '--outbase=.', '--outdir=.packed'
        $exports = (Get-Content typebox\package.json -Raw | ConvertFrom-Json).exports
        $box = $exports.PSObject.Properties.Value.import | ForEach-Object { "typebox/$_" }
        & $esbuild @options --format=esm --splitting --out-extension:.js=.mjs $box 'openai/index.mjs' '@anthropic-ai/sdk/index.mjs' '@google/genai/dist/node/index.mjs'
        if ($LASTEXITCODE) { throw 'ESM 入口打包失败' }
        & $esbuild @options --format=cjs 'openai/index.js' '@anthropic-ai/sdk/index.js'
        if ($LASTEXITCODE) { throw 'CommonJS 入口打包失败' }
        & $esbuild @options --format=cjs --out-extension:.js=.cjs '@google/genai/dist/node/index.cjs'
        if ($LASTEXITCODE) { throw 'Google SDK 打包失败' }
        foreach ($pkg in 'typebox', 'openai', '@anthropic-ai/sdk', '@google/genai') {
            Copy-Item -LiteralPath "$pkg\package.json", "$pkg\LICENSE" -Destination ".packed\$pkg"
        }
    } finally {
        Pop-Location
    }
    makensis.exe /INPUTCHARSET UTF8 /V3 installer.nsi
    if ($LASTEXITCODE) { throw 'makensis failed' }
}
Write-Host "$out\PiLite.exe"
