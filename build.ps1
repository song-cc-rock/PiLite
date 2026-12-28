$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$cache = "$PSScriptRoot\.cache"
$out = "$PSScriptRoot\dist\Pi-Gui"
New-Item -ItemType Directory -Force -Path $cache, $out | Out-Null

function Get-PinnedPackage($name, $url, $sha256) {
    $file = "$cache\$name.zip"
    if (!(Test-Path -LiteralPath $file)) {
        curl.exe --fail --location --retry 2 --output "$file.tmp" $url
        if ($LASTEXITCODE) { throw "下载失败 $name" }
        Move-Item -LiteralPath "$file.tmp" -Destination $file
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $sha256) {
        throw "文件校验失败，请删除 $file 后重试"
    }
    return $file
}

$webview = Get-PinnedPackage 'webview2-1.0.4402.50' 'https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.4402.50/microsoft.web.webview2.1.0.4402.50.nupkg' 'CE932A5FC2E49A050839434EEC3D31F8FF0B7CB8E2FFCC79CB541B256F4B1F2B'
$pi = Get-PinnedPackage 'pi-web-0.26.1' 'https://github.com/agegr/pi-web/releases/download/v0.26.1/Pi-Web-windows-x64.zip' '2AD2E07CA7003629B716FEA969D6B6E8C1402E07383153D391FBFE406F6879EC'

tar.exe -xf $webview -C $cache lib/net462 runtimes/win-x64/native LICENSE.txt NOTICE.txt
if ($LASTEXITCODE) { throw 'WebView2 解压失败' }
$core = 'Microsoft.Web.WebView2.Core.dll'
$forms = 'Microsoft.Web.WebView2.WinForms.dll'
Copy-Item -LiteralPath "$cache\lib\net462\$core", "$cache\lib\net462\$forms", "$cache\runtimes\win-x64\native\WebView2Loader.dll" -Destination $out
Copy-Item -LiteralPath "$cache\LICENSE.txt" -Destination "$out\WebView2-LICENSE.txt"
Copy-Item -LiteralPath "$cache\NOTICE.txt" -Destination "$out\WebView2-NOTICE.txt"

$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /win32manifest:src\app.manifest "/out:$out\Pi-Gui.exe" "/r:$out\$core" "/r:$out\$forms" "/r:$framework\Microsoft.VisualBasic.dll" src\Program.cs
if ($LASTEXITCODE) { throw 'Pi-Gui 编译失败' }

# 仅解包本地服务和 Node，不带上游托盘程序及远程访问组件。
tar.exe -xf $pi -C $out --strip-components 2 'Pi Web/payload/app' 'Pi Web/payload/node'
if ($LASTEXITCODE) { throw 'Pi Web 解压失败' }
Copy-Item -LiteralPath 'src\server.cjs' -Destination $out
Write-Host "$out\Pi-Gui.exe"
