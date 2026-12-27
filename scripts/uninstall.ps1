[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$exe = Join-Path (Split-Path -Parent $PSScriptRoot) 'app\拾页.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startup = Get-ItemPropertyValue -LiteralPath $run -Name ShiyeFavorites -ErrorAction SilentlyContinue
if ($startup -eq ('"'+$exe+'" --background')) {
    Remove-ItemProperty -LiteralPath $run -Name ShiyeFavorites
}
$active = Get-Process -Name '拾页' -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe
if ($active -and (Test-Path -LiteralPath $exe)) {
    Start-Process -FilePath $exe -ArgumentList '--quit' -WindowStyle Hidden -Wait
    $active | Wait-Process -Timeout 24
}
$desktop=[Environment]::GetFolderPath('Desktop')
$shell=New-Object -ComObject WScript.Shell
foreach ($name in @('拾页.lnk','拾页 - 个人收藏库.lnk')) {
    $link=Join-Path $desktop $name
    if ((Test-Path -LiteralPath $link) -and $shell.CreateShortcut($link).TargetPath -eq $exe) { Remove-Item -LiteralPath $link }
}
'已退出拾页并移除本用户的启动项和快捷方式，所有收藏及程序文件均保留。'
