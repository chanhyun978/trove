# Trove를 지운다. 클립보드 기록과 폴더 점수는 -RemoveData를 줄 때만 지운다.
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Trove'),
    [string]$StartMenu = [Environment]::GetFolderPath('Programs'),
    [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'Trove'),
    [switch]$RemoveData
)
$ErrorActionPreference = 'Stop'
$InstallDir = [IO.Path]::GetFullPath($InstallDir)
$target = Join-Path $InstallDir 'Trove.exe'

Get-Process Trove -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target } |
    ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit(5000) | Out-Null }

$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$command = (Get-ItemProperty -Path $run).Trove
if ($command -and $command.StartsWith('"' + $target + '"', [StringComparison]::OrdinalIgnoreCase)) { Remove-ItemProperty -Path $run -Name Trove }

$files = @((Join-Path $StartMenu 'Trove.lnk'), $target) + ('uninstall.cmd', 'uninstall.ps1' | ForEach-Object { Join-Path $InstallDir $_ })
$folders = @($InstallDir)
if ($RemoveData) {
    $files += 'trove.db', 'trove.db-wal', 'trove.db-shm', 'trove.log' | ForEach-Object { Join-Path $DataDir $_ }
    $folders += $DataDir
}
foreach ($file in $files) { if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force } }
foreach ($folder in $folders) {
    if ((Test-Path -LiteralPath $folder) -and -not (Get-ChildItem -LiteralPath $folder -Force)) { Remove-Item -LiteralPath $folder }
}

Write-Host 'Trove를 지웠습니다.'
if (-not $RemoveData) { Write-Host "기록은 남겨 두었습니다: $DataDir" }
