# Renders the popup with made-up data into PNG files, without showing a window.
param([string]$Out = (Join-Path $PSScriptRoot '..\..\obj\snapshots'))
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
# Popup.xaml refers to assembly "Trove", so the output must have that name.
$exe = Join-Path $root 'obj\snapshot\Trove.exe'
New-Item -ItemType Directory -Force (Split-Path $exe) | Out-Null
$refs = 'mscorlib', 'System', 'System.Core', 'System.Xaml', 'System.Xml', 'System.Drawing', 'System.Windows.Forms', 'Microsoft.CSharp', 'WPF\WindowsBase', 'WPF\PresentationCore', 'WPF\PresentationFramework' |
    ForEach-Object { "/reference:$fw\$_.dll" }
$sources = Get-ChildItem (Join-Path $root 'src'), $PSScriptRoot -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
& "$fw\csc.exe" /noconfig /nologo /codepage:65001 /utf8output /langversion:5 /platform:x64 /target:exe /main:Trove.Snapshot "/out:$exe" `
    "/resource:$root\src\App\Popup.xaml,Popup.xaml" "/win32manifest:$root\src\App\app.manifest" $refs $sources
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $exe $Out
exit $LASTEXITCODE
