# Рисует значок «Калибр» (губки штангенциркуля) и собирает .ico из PNG 16–256 px.
# Запуск из корня проекта в PowerShell командой .\tools\make-icon.ps1
param(
    [string]$OutIco = (Join-Path $PSScriptRoot '..\src\Kalibr.App\Assets\Kalibr.ico'),
    [string]$OutPng = (Join-Path $PSScriptRoot '..\src\Kalibr.App\Assets\Kalibr-256.png')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

# Геометрия в координатах 256×256 — та же, что у логотипа в окне (Theme\Icons.xaml).
$caliper = 'M44,64 H212 V96 H44 Z M44,96 H80 V200 L44,168 Z M148,96 H184 V168 L148,200 Z'
$bg = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(0x17, 0x19, 0x1C))
$accent = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb(0x7B, 0x8C, 0xFF))
$bg.Freeze(); $accent.Freeze()
$geometry = [System.Windows.Media.Geometry]::Parse($caliper)
$geometry.Freeze()

function Render([int]$size) {
    $visual = [System.Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $scale = $size / 256.0
    $dc.PushTransform([System.Windows.Media.ScaleTransform]::new($scale, $scale))
    $dc.DrawRoundedRectangle($bg, $null, [System.Windows.Rect]::new(0, 0, 256, 256), 56, 56)
    $dc.DrawGeometry($accent, $null, $geometry)
    $dc.Pop()
    $dc.Close()
    $bmp = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = [System.IO.MemoryStream]::new()
    $encoder.Save($ms)
    return , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = @()
foreach ($s in $sizes) { $images += , (Render $s) }

New-Item -ItemType Directory -Force (Split-Path $OutIco) | Out-Null
$fs = [System.IO.File]::Create($OutIco)
$bw = [System.IO.BinaryWriter]::new($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $images[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length); $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $bw.Write($data) }
$bw.Close(); $fs.Close()

[System.IO.File]::WriteAllBytes($OutPng, $images[-1])
Write-Output "Значок: $OutIco ($((Get-Item $OutIco).Length) байт)"
