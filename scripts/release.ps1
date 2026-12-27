#requires -Version 7.2
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $version = (Get-Content -LiteralPath 'package.json' -Raw | ConvertFrom-Json).version
    $desktopVersion = ([xml](Get-Content -LiteralPath 'src\Shiye\Shiye.csproj' -Raw)).Project.PropertyGroup.Version
    if ($version -ne $desktopVersion -or $version -notmatch '^\d+\.\d+\.\d+$') { throw '请核对版本号。' }
    $name = "Shiye-v$version-win-x64"
    $artifacts = Join-Path $root 'artifacts'
    $stage = Join-Path $artifacts ([Guid]::NewGuid().ToString('N'))
    $bundle = Join-Path $stage $name
    $app = Join-Path $bundle 'app'
    $scripts = Join-Path $bundle 'scripts'
    $zip = Join-Path $stage "$name.zip"

    # Build into a new, empty directory so that a developer's library cannot be packaged.
    New-Item -ItemType Directory -Path $scripts -Force | Out-Null
    & (Join-Path $PSScriptRoot 'build.ps1') -SelfContained -Output $app -RestoreTools
    Copy-Item -LiteralPath 'LICENSE', 'THIRD_PARTY_NOTICES.md', '使用说明.txt' -Destination $bundle
    # The public README uses versioned CDN links. Portable copies must work without a network.
    $readme = Get-Content -LiteralPath 'README.md' -Raw
    $readme = $readme -replace 'https://cdn\.jsdelivr\.net/gh/zerobeyondlogic/Shiye@[^/]+/docs/images/', 'docs/images/'
    Set-Content -LiteralPath (Join-Path $bundle 'README.md') -Value $readme -Encoding utf8 -NoNewline
    Copy-Item -LiteralPath 'scripts\install.ps1', 'scripts\uninstall.ps1', 'scripts\collect.mjs' -Destination $scripts
    $images = Join-Path $bundle 'docs\images'
    New-Item -ItemType Directory -Path $images -Force | Out-Null
    foreach ($picture in 'library.png','dark.png','provider.png','usage.png','collections.png') {
        Copy-Item -LiteralPath "docs\images\$picture" -Destination $images
    }
    foreach ($file in '拾页.exe','coreclr.dll','wwwroot\index.html','licenses\Frontend.txt','licenses\WebView2-LICENSE.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $app $file) -PathType Leaf)) { throw "便携包缺少 $file" }
    }
    foreach ($entry in Get-ChildItem -LiteralPath $bundle -Recurse -Force) {
        if ($entry.Name -match '^(收藏库|\.拾页|\.local|\.env.*|\.git|node_modules)$|\.(sqlite3?|db|log|pdb|pfx|key|pem)(-.*)?$' -or
            ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "拒绝打包 $($entry.Name)" }
    }
    node scripts\check-bundle.mjs $bundle
    if ($LASTEXITCODE -ne 0) { throw '便携包包含本机路径，已取消压缩。' }
    [IO.Compression.ZipFile]::CreateFromDirectory($bundle, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    $digest = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
    "$digest  $name.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    [pscustomobject]@{Archive=$zip; Sha256=$digest}
}
finally { Pop-Location }
