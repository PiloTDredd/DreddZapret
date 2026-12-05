# Рисует иконку DreddZapret и собирает src\DreddZapret\Assets\app.ico (+ app.png).
# Стиль как у Dredd Menu: скруглённый квадрат с сине-фиолетовым градиентом и бликом.
# Запуск: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot '..\src\DreddZapret\Assets'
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

function Draw-Icon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $size / 256.0

    # Фон: скруглённый квадрат с градиентом (как у Dredd Menu)
    $bg = RoundRect (8*$k) (8*$k) (240*$k) (240*$k) (56*$k)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $size, $size),
        [System.Drawing.Color]::FromArgb(255, 56, 120, 255), [System.Drawing.Color]::FromArgb(255, 150, 60, 255))
    $g.FillPath($grad, $bg)

    # Блик сверху
    $shine = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, ($size + 1)),
        [System.Drawing.Color]::FromArgb(55, 255, 255, 255), [System.Drawing.Color]::FromArgb(0, 255, 255, 255))
    $g.FillPath($shine, $bg)

    # Значок питания: дуга + палочка. На мелких размерах линия толще, чтобы читалось.
    $thick = if ($size -le 24) { 30 } elseif ($size -le 48) { 26 } else { 22 }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ($thick*$k)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $r = 66 * $k
    $cx = 128 * $k; $cy = 136 * $k
    $g.DrawArc($pen, ($cx - $r), ($cy - $r), (2*$r), (2*$r), -55, 290)
    $g.DrawLine($pen, $cx, (54*$k), $cx, (128*$k))

    # Зелёная точка «работает» — только на крупных размерах
    if ($size -ge 48) {
        $d = 64 * $k
        $x = 176 * $k; $y = 176 * $k
        $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 24, 22, 40))), ($x - 6*$k), ($y - 6*$k), ($d + 12*$k), ($d + 12*$k))
        $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 47, 208, 122))), $x, $y, $d, $d)
    }

    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = Draw-Icon $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    if ($s -eq 256) { $bmp.Save((Join-Path $assets 'app.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

# Собираем .ico из PNG-кадров
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$len); $w.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets 'app.ico'), $out.ToArray())
"OK: $(Join-Path $assets 'app.ico')"
