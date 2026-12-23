param([string]$OutIco, [string]$PreviewPng)
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # Rounded-square base with a blue gradient
    # 角丸の四角い下地、青のグラデーション
    $r = 56 * $s; $d = 2 * $r; $m = 8 * $s; $w = $size - 2 * $m
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($m, $m, $d, $d, 180, 90)
    $path.AddArc($m + $w - $d, $m, $d, $d, 270, 90)
    $path.AddArc($m + $w - $d, $m + $w - $d, $d, $d, 0, 90)
    $path.AddArc($m, $m + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 38, 132, 255)), ([System.Drawing.Color]::FromArgb(255, 0, 72, 168)), 60.0
    $g.FillPath($brush, $path)

    $white = [System.Drawing.Color]::White
    $cx = 128 * $s; $cy = 112 * $s

    # Antenna mast: a triangular support going down from the emission point
    # アンテナの支柱：放射点から下へ伸びる三角形の脚
    $pen = New-Object System.Drawing.Pen $white, ([Math]::Max(1.5, 14 * $s))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLine($pen, $cx, $cy, 92 * $s, 212 * $s)
    $g.DrawLine($pen, $cx, $cy, 164 * $s, 212 * $s)
    if ($size -ge 32) { $g.DrawLine($pen, 106 * $s, 172 * $s, 150 * $s, 172 * $s) }

    # Emission point
    # 放射点
    $dot = 20 * $s
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $white), $cx - $dot, $cy - $dot, 2 * $dot, 2 * $dot)

    # Radio-wave arcs on both sides
    # 両側の電波の弧
    $arcPen = New-Object System.Drawing.Pen $white, ([Math]::Max(1.5, 13 * $s))
    $arcPen.StartCap = 'Round'; $arcPen.EndCap = 'Round'
    $radii = if ($size -ge 32) { @(50, 84) } else { @(62) }
    foreach ($radius in $radii) {
        $rr = $radius * $s
        $g.DrawArc($arcPen, $cx - $rr, $cy - $rr, 2 * $rr, 2 * $rr, -42, 84)
        $g.DrawArc($arcPen, $cx - $rr, $cy - $rr, 2 * $rr, 2 * $rr, 138, 84)
    }
    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 256
$pngs = foreach ($size in $sizes) {
    $bmp = New-IconBitmap $size
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($size -eq 256 -and $PreviewPng) { $bmp.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    , $ms.ToArray()
}

# ICO container: file header + one directory entry per size + the PNG data of each size
# ICO コンテナ：ファイルヘッダー + サイズごとに 1 件のディレクトリエントリ + 各サイズの PNG データ
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $bw.Write($png) }
$bw.Flush()
[System.IO.File]::WriteAllBytes($OutIco, $out.ToArray())
"wrote $OutIco ($($out.Length) bytes, sizes: $($sizes -join ', '))"
