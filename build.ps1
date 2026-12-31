# Trove 빌드. Windows에 들어 있는 csc.exe와 WPF만 쓴다.
#   build.ps1         dist\Trove.exe
#   build.ps1 -Test   빌드 후 단위 테스트까지
#   build.ps1 -Out obj\verify   Trove가 켜져 있어 dist에 쓸 수 없을 때
param([switch]$Test, [string]$Out)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
foreach ($needed in $csc, (Join-Path $wpf 'PresentationFramework.dll')) {
    if (-not (Test-Path -LiteralPath $needed)) { throw "$needed 이(가) 없습니다. .NET Framework 4.8이 필요합니다." }
}

function Invoke-Csc([string[]]$Arguments) {
    # /noconfig: csc.rsp의 기본 참조를 빼야 모듈별 참조 경계가 지켜진다.
    & $csc /noconfig /nologo /codepage:65001 /utf8output /langversion:5 /platform:x64 /optimize+ /debug:pdbonly /warn:4 /warnaserror+ @Arguments
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

function Get-Sources([string]$Folder) {
    Get-ChildItem -LiteralPath (Join-Path $root $Folder) -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
}

function New-TroveIcon([string]$Path) {
    Add-Type -AssemblyName System.Drawing
    $images = foreach ($size in 16, 20, 24, 32, 48, 64, 256) {
        $bitmap = New-Object System.Drawing.Bitmap $size, $size
        $g = [System.Drawing.Graphics]::FromImage($bitmap)
        $g.SmoothingMode = 'AntiAlias'
        $g.ScaleTransform($size / 16, $size / 16)
        $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
        foreach ($corner in @(0, 0, 180), @(9, 0, 270), @(9, 9, 0), @(0, 9, 90)) { $tile.AddArc($corner[0], $corner[1], 7, 7, $corner[2], 90) }
        $tile.CloseFigure()
        $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(15, 118, 110))), $tile)
        $white = [System.Drawing.Brushes]::White
        $g.FillRectangle($white, 3.5, 4, 9, 2)
        $g.FillRectangle($white, 7, 6, 2, 6.5)
        $g.Dispose()
        $png = New-Object System.IO.MemoryStream
        $bitmap.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
        [pscustomobject]@{ Size = $size; Bytes = $png.ToArray() }
    }
    $w = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($Path))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($image in $images) {
        $w.Write([byte]($image.Size % 256)); $w.Write([byte]($image.Size % 256)); $w.Write([uint16]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$image.Bytes.Length); $w.Write([uint32]$offset)
        $offset += $image.Bytes.Length
    }
    foreach ($image in $images) { $w.Write([byte[]]$image.Bytes) }
    $w.Close()
}

$obj = Join-Path $root 'obj'
$dist = if ($Out) { [IO.Path]::GetFullPath($Out) } else { Join-Path $root 'dist' }
New-Item -ItemType Directory -Force $obj, $dist | Out-Null
$base = 'mscorlib', 'System', 'System.Core' | ForEach-Object { '/reference:' + (Join-Path $framework "$_.dll") }

if ($Test) {
    $exe = Join-Path $obj 'Trove.Tests.exe'
    Invoke-Csc (@('/target:exe', "/out:$exe") + $base + (Get-Sources 'src\Core') + (Get-Sources 'tests\unit'))
    & $exe
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$icon = Join-Path $obj 'trove.ico'
New-TroveIcon $icon
$ui = @('System.Xaml', 'System.Xml', 'System.Drawing', 'System.Windows.Forms', 'Microsoft.CSharp' | ForEach-Object { '/reference:' + (Join-Path $framework "$_.dll") }) +
      @('WindowsBase', 'PresentationCore', 'PresentationFramework' | ForEach-Object { '/reference:' + (Join-Path $wpf "$_.dll") })
$app = Join-Path $root 'src\App'
Invoke-Csc (@('/target:winexe', "/out:$(Join-Path $dist 'Trove.exe')", "/win32icon:$icon", "/win32manifest:$(Join-Path $app 'app.manifest')",
    "/resource:$icon,trove.ico", "/resource:$(Join-Path $app 'Popup.xaml'),Popup.xaml") + $base + $ui +
    (Get-Sources 'src\Core') + (Get-Sources 'src\Win') + (Get-Sources 'src\App'))
Write-Host (Join-Path $dist 'Trove.exe')
