$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

function New-RoundedRectPath {
    param([float]$x, [float]$y, [float]$w, [float]$h, [float]$r)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-IconPng {
    param([int]$size)
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size
    $pad = $s * 0.06
    $w = $s - ($pad * 2)
    $r = $s * 0.22

    # 1. Back stacked card (subtle Win11 Fluent layered depth)
    $backPath = New-RoundedRectPath ($pad + $s * 0.07) $pad ($w * 0.88) ($w * 0.88) ($r * 0.9)
    $backBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(100, 96, 165, 250))
    $g.FillPath($backBrush, $backPath)
    $backBrush.Dispose()
    $backPath.Dispose()

    # 2. Main Fluent squircle tile (Win11 cool azure-to-indigo gradient)
    $tileX = $pad
    $tileY = $pad + $s * 0.08
    $tileW = $w * 0.90
    $tileH = $w * 0.90
    $tilePath = New-RoundedRectPath $tileX $tileY $tileW $tileH $r
    $rect = New-Object System.Drawing.RectangleF($tileX, $tileY, $tileW, $tileH)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 56, 189, 248),
        [System.Drawing.Color]::FromArgb(255, 37, 99, 235),
        45.0
    )
    $g.FillPath($grad, $tilePath)

    # 3. Minimal frosted inner photo frame
    $inPad = $tileW * 0.14
    $inX = $tileX + $inPad
    $inY = $tileY + $inPad
    $inW = $tileW - ($inPad * 2)
    $inH = $tileH - ($inPad * 2)
    $inR = [Math]::Max(1.5, $s * 0.10)
    $inPath = New-RoundedRectPath $inX $inY $inW $inH $inR

    $glassBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(46, 255, 255, 255))
    $g.FillPath($glassBrush, $inPath)

    # Clip minimalist landscape inside frosted frame
    $g.SetClip($inPath)

    $pts1 = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($inX - $inW * 0.05), ($inY + $inH * 1.05))),
        (New-Object System.Drawing.PointF(($inX + $inW * 0.34), ($inY + $inH * 0.44))),
        (New-Object System.Drawing.PointF(($inX + $inW * 0.78), ($inY + $inH * 1.05)))
    )
    $m1Brush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(238, 255, 255, 255))
    $g.FillPolygon($m1Brush, $pts1)

    $pts2 = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($inX + $inW * 0.36), ($inY + $inH * 1.05))),
        (New-Object System.Drawing.PointF(($inX + $inW * 0.72), ($inY + $inH * 0.56))),
        (New-Object System.Drawing.PointF(($inX + $inW * 1.08), ($inY + $inH * 1.05)))
    )
    $m2Brush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(180, 224, 242, 254))
    $g.FillPolygon($m2Brush, $pts2)

    $sunD = [Math]::Max(2.0, $inW * 0.22)
    $sunX = $inX + $inW * 0.62
    $sunY = $inY + $inH * 0.16
    $sunBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 254, 240, 138))
    $g.FillEllipse($sunBrush, $sunX, $sunY, $sunD, $sunD)

    $g.ResetClip()

    # Crisp glass inner border + outer highlight
    if ($size -ge 24) {
        $inPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(155, 255, 255, 255), [Math]::Max(1.0, $s * 0.026))
        $g.DrawPath($inPen, $inPath)
        $inPen.Dispose()

        $outPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(95, 255, 255, 255), [Math]::Max(1.0, $s * 0.02))
        $g.DrawPath($outPen, $tilePath)
        $outPen.Dispose()
    }

    $m1Brush.Dispose(); $m2Brush.Dispose()
    $sunBrush.Dispose(); $glassBrush.Dispose()
    $inPath.Dispose(); $grad.Dispose(); $tilePath.Dispose()
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$assetsDir = "C:\Users\晓无\.gemini\antigravity\scratch\DesktopPinWidget\assets"
if (!(Test-Path $assetsDir)) { New-Item -ItemType Directory -Path $assetsDir | Out-Null }
$icoPath = Join-Path $assetsDir "app.ico"

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$pngs = New-Object System.Collections.ArrayList
foreach ($sz in $sizes) {
    $bytes = Render-IconPng -size $sz
    [void]$pngs.Add($bytes)
}

$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    [byte[]]$data = $pngs[$i]
    $bw.Write([Byte]($(if ($sz -eq 256) { 0 } else { $sz })))
    $bw.Write([Byte]($(if ($sz -eq 256) { 0 } else { $sz })))
    $bw.Write([Byte]0)
    $bw.Write([Byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
for ($i = 0; $i -lt $sizes.Count; $i++) {
    [byte[]]$data = $pngs[$i]
    $bw.Write($data)
}
$bw.Flush()
$bw.Close()
$fs.Close()

Write-Host "Generated $icoPath ($((Get-Item $icoPath).Length) bytes)" -ForegroundColor Green
