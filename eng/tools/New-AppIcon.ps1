<#
.SYNOPSIS
  Regenerates src/Watchtower.App/Assets/watchtower.ico (a ward-eye glyph) at all standard sizes.
.DESCRIPTION
  Sizes up to 64 px are stored as 32-bit DIBs (best compatibility with System.Drawing / NotifyIcon);
  256 px is stored as PNG. Optionally writes a 256 px PNG preview.
#>
[CmdletBinding()]
param(
    [string]$OutFile = (Join-Path $PSScriptRoot '..\..\src\Watchtower.App\Assets\watchtower.ico'),
    [string]$PreviewPng
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Frame([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [single]([Math]::Max(0.5, $s * 0.03))
    $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 18, 24, 33))
    $g.FillEllipse($bg, $pad, $pad, $s - 2 * $pad, $s - 2 * $pad)

    $ringWidth = [single]([Math]::Max(1.0, $s * 0.075))
    $ring = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 63, 208, 201)), $ringWidth
    $r = $pad + $ringWidth / 2
    $g.DrawEllipse($ring, $r, $r, $s - 2 * $r, $s - 2 * $r)

    # Almond-shaped eye.
    $w = $s * 0.62; $h = $s * 0.40
    $x0 = ($s - $w) / 2; $x1 = $x0 + $w; $cy = $s / 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddBezier([single]$x0, [single]$cy, [single]($x0 + $w * 0.28), [single]($cy - $h * 0.75), [single]($x1 - $w * 0.28), [single]($cy - $h * 0.75), [single]$x1, [single]$cy)
    $path.AddBezier([single]$x1, [single]$cy, [single]($x1 - $w * 0.28), [single]($cy + $h * 0.75), [single]($x0 + $w * 0.28), [single]($cy + $h * 0.75), [single]$x0, [single]$cy)
    $path.CloseFigure()
    $eye = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 232, 238, 245))
    $g.FillPath($eye, $path)

    $pupil = $s * 0.25
    $gold = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 240, 180, 41))
    $g.FillEllipse($gold, [single](($s - $pupil) / 2), [single](($s - $pupil) / 2), [single]$pupil, [single]$pupil)
    $dot = $s * 0.09
    $g.FillEllipse($bg, [single](($s - $dot) / 2), [single](($s - $dot) / 2), [single]$dot, [single]$dot)

    $g.Dispose()
    return $bmp
}

function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([int]40); $bw.Write([int]$s); $bw.Write([int]($s * 2))
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0)
    $bw.Write([int]($s * $s * 4 + $maskRow * $s))
    $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $bw.Write((New-Object byte[] ($maskRow * $s)))   # AND mask unused: the alpha channel carries transparency
    $bw.Flush()
    return , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($s in $sizes) {
    $bmp = New-Frame $s
    if ($s -eq 256) {
        $png = New-Object System.IO.MemoryStream
        $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
        if ($PreviewPng) { $bmp.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
        , $png.ToArray()
    } else {
        , (Get-DibBytes $bmp)
    }
    $bmp.Dispose()
}

$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $images[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]$data.Length); $bw.Write([int]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $bw.Write([byte[]]$data) }
$bw.Flush()
$full = [System.IO.Path]::GetFullPath($OutFile)
[System.IO.File]::WriteAllBytes($full, $out.ToArray())
Write-Output "Wrote $full ($($out.Length) bytes)"
