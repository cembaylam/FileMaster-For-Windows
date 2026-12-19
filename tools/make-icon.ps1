# Generates Assets\FileMaster.ico (multi-size, PNG-compressed) and Assets\FileMaster.png from code.
# Design (FLAT: solid colours only, no gradients, shadows or gloss): Windows-11 style squircle tile in solid blue,
# a white folder whose body shows the three Miller columns (parent | current | preview) with the current column highlighted.
# Run:  pwsh -NoProfile -File tools\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}
function Col([string]$hex) {
    [System.Drawing.Color]::FromArgb(255, [Convert]::ToInt32($hex.Substring(0, 2), 16), [Convert]::ToInt32($hex.Substring(2, 2), 16), [Convert]::ToInt32($hex.Substring(4, 2), 16))
}
function Flat($g, [string]$hex, [float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = RoundRect $x $y $w $h $r
    $brush = New-Object System.Drawing.SolidBrush (Col $hex)
    $g.FillPath($brush, $path)
    $brush.Dispose(); $path.Dispose()
}

# palette
$tile      = '0F62D9'   # tile
$folder    = 'FFFFFF'   # folder tab + body
$sideCol   = 'D6E5FB'   # parent / preview columns
$sideInk   = 'A3C0F2'   # hints inside the side columns
$current   = '2B7BF0'   # current column
$rowSel    = 'FFFFFF'   # selected row
$rowOther  = 'A9CAFF'   # other rows

$S = 1024
$bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.InterpolationMode = 'HighQualityBicubic'
$g.PixelOffsetMode = 'HighQuality'
$g.Clear([System.Drawing.Color]::Transparent)

# tile
Flat $g $tile 48 48 928 928 230

# folder: tab + body
Flat $g $folder 196 256 290 130 44
Flat $g $folder 170 318 684 470 64

# the three columns inside the folder
Flat $g $sideCol 214 368 148 372 30       # parent
Flat $g $current 382 368 262 372 30       # current
Flat $g $sideCol 664 368 146 372 30       # preview

# rows in the current column (first one is the selection)
Flat $g $rowSel 404 396 218 44 22
foreach ($y in 468, 540, 612) { Flat $g $rowOther 404 $y 218 30 15 }

# tiny hints in the side columns
foreach ($y in 400, 462, 524, 586) { Flat $g $sideInk 232 $y 112 22 11 }
Flat $g $sideInk 684 400 106 150 14
foreach ($y in 574, 616, 658) { Flat $g $sideInk 684 $y 106 18 9 }
$g.Dispose()

function Resize($src, [int]$size) {
    $b = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $gg = [System.Drawing.Graphics]::FromImage($b)
    $gg.InterpolationMode = 'HighQualityBicubic'; $gg.PixelOffsetMode = 'HighQuality'; $gg.SmoothingMode = 'HighQuality'; $gg.CompositingQuality = 'HighQuality'
    $gg.DrawImage($src, 0, 0, $size, $size)
    $gg.Dispose()
    return $b
}
function PngBytes($b) { $ms = New-Object System.IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $ms.ToArray() }

$base256 = Resize $bmp 256
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = @()
foreach ($s in $sizes) {
    $src = if ($s -ge 128) { $bmp } else { $base256 }
    $b = Resize $src $s
    $frames += , @($s, (PngBytes $b))
    $b.Dispose()
}

# write the .ico (PNG-compressed frames)
$icoPath = Join-Path $assets 'FileMaster.ico'
$fs = [System.IO.File]::Create($icoPath)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $s = $f[0]; $data = $f[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim)
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f[1]) }
$w.Dispose(); $fs.Dispose()

$png = Resize $bmp 512
$png.Save((Join-Path $assets 'FileMaster.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$png.Dispose(); $base256.Dispose(); $bmp.Dispose()
"wrote $icoPath ($($frames.Count) sizes) and FileMaster.png"
