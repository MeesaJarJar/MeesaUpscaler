Add-Type -AssemblyName System.Drawing

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $repoRoot 'src\FolderUpscaler\Assets'
$output = Join-Path $assets 'app.ico'
New-Item -ItemType Directory -Force $assets | Out-Null

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconBitmap([int]$size) {
    $scale = 4
    $s = [float]($size * $scale)
    $bmp = New-Object System.Drawing.Bitmap ([int]$s), ([int]$s), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square with a violet-to-blue gradient.
    $outer = New-RoundedPath (0.035 * $s) (0.035 * $s) (0.93 * $s) (0.93 * $s) (0.215 * $s)
    $gradientRect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $gradientRect,
        [System.Drawing.ColorTranslator]::FromHtml('#5B4BF5'),
        [System.Drawing.ColorTranslator]::FromHtml('#2563EB'),
        45.0)
    $g.FillPath($gradient, $outer)

    # Soft top-left highlight.
    $glowRect = New-Object System.Drawing.RectangleF (-0.15 * $s), (-0.2 * $s), (0.85 * $s), (0.85 * $s)
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse($glowRect)
    $glowBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $glowBrush.CenterColor = [System.Drawing.Color]::FromArgb(38, 255, 255, 255)
    $glowBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 255, 255, 255))
    $g.FillPath($glowBrush, $glowPath)

    # Inner rounded frame: a subtle image/tile motif.
    $framePath = New-RoundedPath (0.125 * $s) (0.125 * $s) (0.75 * $s) (0.75 * $s) (0.15 * $s)
    $framePen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(34, 255, 255, 255)), (0.012 * $s)
    $g.DrawPath($framePen, $framePath)

    # White upward arrow: shaft plus triangular head, with rounded joins.
    $white = [System.Drawing.Color]::FromArgb(255, 255, 255)
    $shaft = New-RoundedPath (0.435 * $s) (0.335 * $s) (0.13 * $s) (0.405 * $s) (0.055 * $s)
    $shaftBrush = New-Object System.Drawing.SolidBrush $white
    $g.FillPath($shaftBrush, $shaft)

    $head = New-Object System.Drawing.Drawing2D.GraphicsPath
    $head.AddPolygon(@(
        (New-Object System.Drawing.PointF (0.5 * $s), (0.225 * $s)),
        (New-Object System.Drawing.PointF (0.735 * $s), (0.485 * $s)),
        (New-Object System.Drawing.PointF (0.265 * $s), (0.485 * $s))
    ))
    $headPen = New-Object System.Drawing.Pen $white, (0.035 * $s)
    $headPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.FillPath($shaftBrush, $head)
    $g.DrawPath($headPen, $head)

    # Two small image-like bars below the arrow.
    $bar1 = New-RoundedPath (0.35 * $s) (0.79 * $s) (0.18 * $s) (0.028 * $s) (0.014 * $s)
    $bar2 = New-RoundedPath (0.585 * $s) (0.79 * $s) (0.075 * $s) (0.028 * $s) (0.014 * $s)
    $g.FillPath($shaftBrush, $bar1)
    $g.FillPath($shaftBrush, $bar2)

    $down = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $dg = [System.Drawing.Graphics]::FromImage($down)
    $dg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $dg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $dg.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $dg.DrawImage($bmp, 0, 0, $size, $size)

    # Convert the bitmap to a classic 32-bit DIB icon image (not PNG-compressed),
    # which System.Drawing.Icon and Windows shell both handle reliably at every size.
    $rect = New-Object System.Drawing.Rectangle 0, 0, $size, $size
    $locked = $down.LockBits(
        $rect,
        [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $locked.Stride
    $pixels = New-Object byte[] ($stride * $size)
    [System.Runtime.InteropServices.Marshal]::Copy($locked.Scan0, $pixels, 0, $pixels.Length)
    $down.UnlockBits($locked)

    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($stream)

    # BITMAPINFOHEADER. Height is doubled to account for the AND mask.
    $writer.Write([UInt32]40)
    $writer.Write([Int32]$size)
    $writer.Write([Int32]($size * 2))
    $writer.Write([UInt16]1)
    $writer.Write([UInt16]32)
    $writer.Write([UInt32]0)
    $writer.Write([UInt32]($size * $size * 4))
    $writer.Write([Int32]0)
    $writer.Write([Int32]0)
    $writer.Write([UInt32]0)
    $writer.Write([UInt32]0)

    # XOR pixels, bottom-up, BGRA.
    for ($y = $size - 1; $y -ge 0; $y--) {
        $rowOffset = $y * $stride
        for ($x = 0; $x -lt $size; $x++) {
            $index = $rowOffset + ($x * 4)
            $writer.Write([Byte]$pixels[$index])
            $writer.Write([Byte]$pixels[$index + 1])
            $writer.Write([Byte]$pixels[$index + 2])
            $writer.Write([Byte]$pixels[$index + 3])
        }
    }

    # AND mask, bottom-up, zeroed (alpha channel carries transparency).
    $maskStride = [int]([Math]::Floor(($size + 31) / 32) * 4)
    $mask = New-Object byte[] ($maskStride * $size)
    $writer.Write($mask)

    $writer.Flush()
    $bytes = $stream.ToArray()

    $writer.Dispose()
    $stream.Dispose()
    $dg.Dispose()
    $down.Dispose()
    $headPen.Dispose()
    $head.Dispose()
    $shaftBrush.Dispose()
    $shaft.Dispose()
    $bar1.Dispose()
    $bar2.Dispose()
    $framePen.Dispose()
    $framePath.Dispose()
    $glowBrush.Dispose()
    $glowPath.Dispose()
    $gradient.Dispose()
    $outer.Dispose()
    $g.Dispose()
    $bmp.Dispose()

    return ,$bytes
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = @{}
foreach ($size in $sizes) {
    $images[$size] = New-IconBitmap $size
}

$file = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($file)
$writer.Write([UInt16]0)
$writer.Write([UInt16]1)
$writer.Write([UInt16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
foreach ($size in $sizes) {
    $bytes = $images[$size]
    $dimension = if ($size -ge 256) { 0 } else { $size }
    $writer.Write([Byte]$dimension)
    $writer.Write([Byte]$dimension)
    $writer.Write([Byte]0)
    $writer.Write([Byte]0)
    $writer.Write([UInt16]1)
    $writer.Write([UInt16]32)
    $writer.Write([UInt32]$bytes.Length)
    $writer.Write([UInt32]$offset)
    $offset += $bytes.Length
}

foreach ($size in $sizes) {
    $writer.Write($images[$size])
}

$writer.Flush()
[System.IO.File]::WriteAllBytes($output, $file.ToArray())
$writer.Dispose()
$file.Dispose()

Write-Output "Wrote $output ($((Get-Item $output).Length) bytes, sizes: $($sizes -join ', '))"
