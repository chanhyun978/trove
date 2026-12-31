# Trove를 현재 사용자에게 설치한다. 관리자 권한은 필요 없다.
#   install.cmd              설치하고 시작한다
#   install.cmd -Autostart   로그인할 때마다 켜지게도 한다
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Trove'),
    [string]$StartMenu = [Environment]::GetFolderPath('Programs'),
    [switch]$Autostart,
    [switch]$NoStart
)
$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot 'Trove.exe'
if (-not (Test-Path -LiteralPath $source)) { throw 'Trove.exe가 없습니다. 압축을 모두 푼 폴더에서 install.cmd를 실행하세요.' }
$InstallDir = [IO.Path]::GetFullPath($InstallDir)
$target = Join-Path $InstallDir 'Trove.exe'

# 실행 중인 파일은 덮어쓸 수 없다. 다른 폴더에서 켠 Trove와 단축키를 다투지 않게 모두 끈다.
Get-Process Trove -ErrorAction SilentlyContinue | ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit(5000) | Out-Null }

New-Item -ItemType Directory -Force $InstallDir | Out-Null
Copy-Item -LiteralPath $source -Destination $target -Force
foreach ($name in 'uninstall.cmd', 'uninstall.ps1') { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $InstallDir -Force }
Get-ChildItem -LiteralPath $InstallDir -File | Unblock-File

$link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $StartMenu 'Trove.lnk'))
$link.TargetPath = $target
$link.WorkingDirectory = $InstallDir
$link.Save()

if ($Autostart) {
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name Trove -Value ('"' + $target + '"')
}

Write-Host "설치했습니다: $target"
if (-not (Get-Process Everything -ErrorAction SilentlyContinue)) {
    Write-Host '파일 검색(Win+F)을 쓰려면 Everything이 필요합니다: winget install voidtools.Everything'
}
if (-not $NoStart) {
    Start-Process -FilePath $target
    Write-Host 'Trove를 켰습니다. Win+V, Win+F, Win+Z를 눌러 보세요.'
}
