# 배포용 dist\Trove.zip을 만든다. 먼저 build.ps1로 dist\Trove.exe를 만들어야 한다.
$ErrorActionPreference = 'Stop'
$dist = Join-Path (Split-Path $PSScriptRoot) 'dist'
$files = @(Join-Path $dist 'Trove.exe') + ('install.cmd', 'install.ps1', 'uninstall.cmd', 'uninstall.ps1' | ForEach-Object { Join-Path $PSScriptRoot $_ })
$zip = Join-Path $dist 'Trove.zip'
Compress-Archive -LiteralPath $files -DestinationPath $zip -Force
Write-Host $zip
