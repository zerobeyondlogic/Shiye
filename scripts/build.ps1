[CmdletBinding()]
param([string]$Output='app', [switch]$RestoreTools, [switch]$SkipTests, [switch]$SelfContained)

$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    if ($RestoreTools -or !(Test-Path -LiteralPath 'node_modules\vite')) {
        npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw '依赖安装失败。' }
    }
    node scripts\icon.mjs
    if ($LASTEXITCODE -ne 0) { throw '图标构建失败。' }
    npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw '前端构建失败。' }
    if (!$SkipTests) {
        dotnet test tests\Shiye.Tests -c Release -p:RestoreLockedMode=true -v quiet
        if ($LASTEXITCODE -ne 0) { throw '测试未通过。' }
    }
    $bundle = if ($SelfContained) { 'true' } else { 'false' }
    # Keep the test build's PDB paths and debug metadata out of the distributed binaries.
    $buildDir = Join-Path $root '.local\publish'
    dotnet publish src\Shiye -c Release -r win-x64 --self-contained $bundle -o $Output --artifacts-path $buildDir -p:RestoreLockedMode=true -p:DebugType=None -p:DebugSymbols=false -v quiet
    if ($LASTEXITCODE -ne 0) { throw '程序构建失败。如果程序正在运行，请从托盘退出后重试。' }
    node scripts\notices.mjs $Output (Join-Path $buildDir 'obj\Shiye\project.assets.json')
    if ($LASTEXITCODE -ne 0) { throw '无法收集依赖许可证。' }
    $html = Join-Path $Output 'wwwroot\index.html'
    if ((Get-FileHash -LiteralPath $html).Hash -ne (Get-FileHash -LiteralPath 'web\dist\index.html').Hash) {throw '前端文件校验失败。'}
    Get-Item -LiteralPath (Join-Path $Output '拾页.exe') | Select-Object -ExpandProperty FullName
}
finally { Pop-Location }
