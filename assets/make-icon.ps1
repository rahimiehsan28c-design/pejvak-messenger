# Generates assets\app.ico and assets\logo-512.png from assets\logo.svg (the Pejvak Messenger logo).
# Handles what that file uses: a rounded <rect> and <path> elements filled through .cls-N classes.
# Run with:  powershell -STA -ExecutionPolicy Bypass -File assets\make-icon.ps1
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase
$ErrorActionPreference = 'Stop'

$svgText = Get-Content (Join-Path $PSScriptRoot 'logo.svg') -Raw
[xml]$svg = $svgText
$fills = @{}
foreach ($m in [regex]::Matches($svgText, '\.(cls-\d+)\s*\{\s*fill:\s*(#[0-9a-fA-F]{3,6})')) { $fills[$m.Groups[1].Value] = $m.Groups[2].Value }
$vb = $svg.svg.viewBox -split '\s+' | ForEach-Object { [double]$_ }
$vbW = $vb[2]; $vbH = $vb[3]

function Get-Brush($cls) {
    $hex = $fills[$cls]; if (-not $hex) { $hex = '#000000' }
    $b = New-Object System.Windows.Media.SolidColorBrush ([System.Windows.Media.ColorConverter]::ConvertFromString($hex))
    $b.Freeze(); return $b
}

# Build one drawing in SVG coordinates, in document order.
$group = New-Object System.Windows.Media.DrawingGroup
$ns = New-Object System.Xml.XmlNamespaceManager $svg.NameTable
$ns.AddNamespace('s', 'http://www.w3.org/2000/svg')
foreach ($el in $svg.SelectNodes('//s:rect | //s:path', $ns)) {
    if ($el.LocalName -eq 'rect') {
        $w = [double]$el.width; $h = [double]$el.height
        $rx = if ($el.rx) { [double]$el.rx } else { 0 }; $ry = if ($el.ry) { [double]$el.ry } else { $rx }
        $x = if ($el.x) { [double]$el.x } else { 0 }; $y = if ($el.y) { [double]$el.y } else { 0 }
        $geo = New-Object System.Windows.Media.RectangleGeometry (New-Object System.Windows.Rect $x, $y, $w, $h), $rx, $ry
    } else {
        $geo = [System.Windows.Media.Geometry]::Parse('F1 ' + $el.d)
    }
    $group.Children.Add((New-Object System.Windows.Media.GeometryDrawing (Get-Brush $el.class), $null, $geo))
}
$group.Freeze()

function Render-Icon([int]$s) {
    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform ($s / $vbW), ($s / $vbH)))
    $dc.DrawDrawing($group)
    $dc.Pop()
    $dc.Close()
    $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $s, $s, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($dv)
    return $rtb
}

function Get-Png($bmp) {
    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object System.IO.MemoryStream
    $enc.Save($ms)
    return ,([byte[]]$ms.ToArray())
}

function Get-Dib($bmp) {
    $s = $bmp.PixelWidth
    $stride = $s * 4
    $px = New-Object byte[] ($stride * $s)
    $bmp.CopyPixels($px, $stride, 0)
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([int]40); $bw.Write([int]$s); $bw.Write([int]($s * 2))
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0)
    $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $i = $y * $stride + $x * 4
            $a = $px[$i + 3]
            if ($a -gt 0 -and $a -lt 255) {   # premultiplied -> straight alpha
                $bw.Write([byte][math]::Min(255, [int]($px[$i] * 255 / $a)))
                $bw.Write([byte][math]::Min(255, [int]($px[$i + 1] * 255 / $a)))
                $bw.Write([byte][math]::Min(255, [int]($px[$i + 2] * 255 / $a)))
            } else {
                $bw.Write([byte]$px[$i]); $bw.Write([byte]$px[$i + 1]); $bw.Write([byte]$px[$i + 2])
            }
            $bw.Write([byte]$a)
        }
    }
    $maskRow = [int]([math]::Ceiling($s / 32.0) * 4)
    $bw.Write([byte[]](New-Object byte[] ($maskRow * $s)))
    $bw.Flush()
    return ,([byte[]]$ms.ToArray())
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = @()
foreach ($s in $sizes) {
    $bmp = Render-Icon $s
    if ($s -eq 256) { $images += , (Get-Png $bmp) } else { $images += , (Get-Dib $bmp) }
}

$out = Join-Path $PSScriptRoot 'app.ico'
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $images[$i].Length
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$len); $w.Write([int]$offset)
    $offset += $len
}
foreach ($img in $images) { $w.Write([byte[]]$img) }
$w.Close()

[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'logo-512.png'), (Get-Png (Render-Icon 512)))
Write-Host "Wrote $out"

# macOS icon (AppIcon.icns): the logo inset to about 80% like other Mac app icons, as PNGs at every size.
function Render-MacIcon([int]$s) {
    $inset = $s * 0.0977; $body = $s * 0.8047
    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $dc.PushTransform((New-Object System.Windows.Media.TranslateTransform $inset, $inset))
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform ($body / $vbW), ($body / $vbH)))
    $dc.DrawDrawing($group)
    $dc.Pop(); $dc.Pop()
    $dc.Close()
    $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $s, $s, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($dv)
    return $rtb
}
function BE32([int]$v) { $b = [BitConverter]::GetBytes($v); [Array]::Reverse($b); return ,$b }
$icnsTypes = [ordered]@{ 'icp4' = 16; 'icp5' = 32; 'ic11' = 32; 'icp6' = 64; 'ic12' = 64; 'ic07' = 128; 'ic08' = 256; 'ic13' = 256; 'ic09' = 512; 'ic14' = 512; 'ic10' = 1024 }
$pngs = @{}
$body = New-Object System.IO.MemoryStream
foreach ($t in $icnsTypes.Keys) {
    $s = $icnsTypes[$t]
    if (-not $pngs.ContainsKey($s)) { $pngs[$s] = Get-Png (Render-MacIcon $s) }
    [byte[]]$data = $pngs[$s]
    [int]$len = $data.Length + 8
    $body.Write([System.Text.Encoding]::ASCII.GetBytes($t), 0, 4)
    $body.Write((BE32 $len), 0, 4)
    $body.Write($data, 0, $data.Length)
}
[int]$total = $body.Length + 8
$icns = New-Object System.IO.MemoryStream
$icns.Write([System.Text.Encoding]::ASCII.GetBytes('icns'), 0, 4)
$icns.Write((BE32 $total), 0, 4)
$body.WriteTo($icns)
$icnsPath = Join-Path $PSScriptRoot 'AppIcon.icns'
[System.IO.File]::WriteAllBytes($icnsPath, $icns.ToArray())
Write-Host "Wrote $icnsPath"

# Linux icons (hicolor theme sizes), full size like other Linux app icons.
$linuxDir = Join-Path $PSScriptRoot 'linux'
New-Item -ItemType Directory -Force $linuxDir | Out-Null
foreach ($s in 32, 48, 64, 128, 256, 512) {
    [System.IO.File]::WriteAllBytes((Join-Path $linuxDir "pejvak-messenger-$s.png"), (Get-Png (Render-Icon $s)))
}
Write-Host "Wrote $linuxDir"
