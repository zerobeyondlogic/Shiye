[CmdletBinding()]
param([switch]$Build, [switch]$NoDesktop)
$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\拾页.exe'
if ($Build -or !(Test-Path -LiteralPath $exe)) { & (Join-Path $PSScriptRoot 'build.ps1') }
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw '找不到拾页程序。' }
$r = Get-Process -Name '拾页' -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe
if (!$r) {
    $r=Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe) -ArgumentList '--background' -WindowStyle Hidden -PassThru
}
$headers=@{'X-Shiye'='1'}
$response=$null
for ($i=0; $i -lt 100; $i++) {
    try {
        $response=Invoke-RestMethod -Uri 'http://127.0.0.1:17361/api/settings' -Headers $headers -TimeoutSec 2
        if ($response.root -eq (Join-Path $root '收藏库') -and $response.canStart) { break }
        throw '端口冲突'
    } catch {
        if ($r.HasExited) { break }
        Start-Sleep -Milliseconds 150
    }
}
if ($response.root -ne (Join-Path $root '收藏库') -or !$response.canStart) {
    throw '拾页未能连接本机收藏库，请检查端口 17361。'
}
$settings=Invoke-RestMethod -Uri 'http://127.0.0.1:17361/api/settings' -Headers $headers -Method Patch -ContentType 'application/json' -Body '{"autoStart":true}'
if (!$settings.autoStart) { throw '开机启动写入失败。' }
$desktopLink=$null
if (!$NoDesktop) {
    $desktopLink=Join-Path ([Environment]::GetFolderPath('Desktop')) '拾页.lnk'
    $shell=New-Object -ComObject WScript.Shell
    $shortcut=$shell.CreateShortcut($desktopLink)
    if ((Test-Path -LiteralPath $desktopLink) -and ($shortcut.TargetPath -ne $exe)) {
        $desktopLink=Join-Path ([Environment]::GetFolderPath('Desktop')) '拾页 - 个人收藏库.lnk'
        $shortcut=$shell.CreateShortcut($desktopLink)
        if ((Test-Path -LiteralPath $desktopLink) -and ($shortcut.TargetPath -ne $exe)) {throw '同名快捷方式已存在。'}
    }
    $shortcut.TargetPath=$exe
    $shortcut.Arguments=''
    $shortcut.WorkingDirectory=Split-Path -Parent $exe
    $shortcut.IconLocation=$exe+',0'
    $shortcut.Description='打开拾页个人收藏库'
    $shortcut.Save()
}
# Ask Windows 11 to show just this app's icon, without touching other notification preferences.
$area='HKCU:\Control Panel\NotifyIconSettings'
$promoted=$false
if (Test-Path -LiteralPath $area) {
    foreach ($key in Get-ChildItem -LiteralPath $area) {
        $entry = Get-ItemProperty -LiteralPath $key.PSPath
        if ($entry.ExecutablePath -eq $exe) {
            New-ItemProperty -LiteralPath $key.PSPath -Name IsPromoted -Value 1 -PropertyType DWord -Force | Out-Null
            $promoted = (Get-ItemPropertyValue -LiteralPath $key.PSPath -Name IsPromoted) -eq 1
        }
    }
}
[pscustomobject]@{Executable=$exe;Desktop=$desktopLink;Library=$settings.root;AutoStart=$settings.autoStart;TrayPromotion=$promoted;Pid=$r.Id}
