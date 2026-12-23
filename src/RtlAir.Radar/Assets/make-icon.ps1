param([string]$OutIco, [string]$PreviewPng)
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # Rounded-square background with a teal gradient (to tell it apart from the radio app's blue icon)
    # 角丸の四角い背景に青緑のグラデーション（ラジオアプリの青いアイコンと区別するため）
    $r = 56 * $s; $d = 2 * $r; $m = 8 * $s; $w = $size - 2 * $m
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($m, $m, $d, $d, 180, 90)
    $path.AddArc($m + $w - $d, $m, $d, $d, 270, 90)
    $path.AddArc($m + $w - $d, $m + $w - $d, $d, $d, 0, 90)
    $path.AddArc($m, $m + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0, 178, 148)), ([System.Drawing.Color]::FromArgb(255, 0, 96, 100)), 60.0
    $g.FillPath($brush, $path)

    $white = [System.Drawing.Color]::White
    $cx = 128 * $s; $cy = 128 * $s

    # Concentric circles of the radar
    # レーダーの同心円
    $ringPen = New-Object System.Drawing.Pen $white, ([Math]::Max(1.5, 12 * $s))
    $radii = if ($size -ge 32) { @(86, 38) } else { @(80) }
    foreach ($radius in $radii) {
        $rr = $radius * $s
        $g.DrawEllipse($ringPen, $cx - $rr, $cy - $rr, 2 * $rr, 2 * $rr)
    }

    # Sweep line: from the center toward the upper right
    # 走査線：円の中心から右上へ
    $pen = New-Object System.Drawing.Pen $white, ([Math]::Max(1.5, 14 * $s))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $g.DrawLine($pen, $cx, $cy, $cx + 60 * $s, $cy - 60 * $s)

    # Center of the circles
    # 円の中心
    $dot = 14 * $s
    $g.FillEllipse((New-Object System.Drawing.SolidBrush $white), $cx - $dot, $cy - $dot, 2 * $dot, 2 * $dot)

    # One target dot (lower left)
    # 目標の点を 1 つ（左下）
    if ($size -ge 32) {
        $t = 12 * $s
        $g.FillEllipse((New-Object System.Drawing.SolidBrush $white), 84 * $s - $t, 172 * $s - $t, 2 * $t, 2 * $t)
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
