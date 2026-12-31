param([string]$Out = (Join-Path $PSScriptRoot '..\..\dist\e2e.exe'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$outPath = [IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force (Split-Path $outPath) | Out-Null
& "$framework\csc.exe" /nologo /codepage:65001 /platform:x64 "/out:$outPath" "/win32manifest:$PSScriptRoot\e2e.manifest" `
    "/lib:$framework\WPF" /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll "$PSScriptRoot\E2E.cs"
exit $LASTEXITCODE
