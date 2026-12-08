# Обложка для GitHub (Settings → Social preview), 1280×640.
# Берёт иконку и скриншоты из docs/. Запуск: powershell -ExecutionPolicy Bypass -File tools\make-social.ps1
Add-Type -AssemblyName System.Drawing

$root = Join-Path $PSScriptRoot '..'
$W = 1280; $H = 640
$bmp = New-Object System.Drawing.Bitmap $W, $H
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'
$g.InterpolationMode = 'HighQualityBicubic'
$g.TextRenderingHint = 'AntiAliasGridFit'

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
function Font([string]$family, [float]$size, [string]$style = 'Regular') {
    try { return New-Object System.Drawing.Font($family, $size, [System.Drawing.FontStyle]$style, [System.Drawing.GraphicsUnit]::Pixel) }
    catch { return New-Object System.Drawing.Font('Segoe UI', $size, [System.Drawing.FontStyle]$style, [System.Drawing.GraphicsUnit]::Pixel) }
}

# --- Фон: тёмный градиент + мягкое фиолетовое свечение справа
$bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $W, $H),
    [System.Drawing.Color]::FromArgb(255, 22, 26, 58), [System.Drawing.Color]::FromArgb(255, 9, 11, 20))
$g.FillRectangle($bg, 0, 0, $W, $H)
$glow = New-Object System.Drawing.Drawing2D.GraphicsPath
$glow.AddEllipse(560, -260, 900, 900)
$pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glow)
$pgb.CenterColor = [System.Drawing.Color]::FromArgb(90, 124, 92, 255)
$pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 124, 92, 255))
$g.FillPath($pgb, $glow)

# --- Скриншоты: окно программы справа, уходит за нижний край
function Draw-Shot([string]$file, [float]$x, [float]$y, [float]$scale, [int]$alpha) {
    $img = [System.Drawing.Image]::FromFile($file)
    # отрезаем системную рамку и заголовок окна (PrintWindow снимает их тоже)
    $crop = New-Object System.Drawing.Rectangle 8, 31, ($img.Width - 16), ($img.Height - 39)
    $w = $crop.Width * $scale; $h = $crop.Height * $scale
    $frame = RoundRect $x $y $w $h 18
    # тень
    for ($i = 1; $i -le 6; $i++) {
        $sh = RoundRect ($x - $i*3) ($y - $i*3 + 10) ($w + $i*6) ($h + $i*6) (18 + $i*3)
        $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(14, 0, 0, 0))), $sh)
    }
    $state = $g.Save()
    $g.SetClip($frame)
    $attrs = New-Object System.Drawing.Imaging.ImageAttributes
    $cm = New-Object System.Drawing.Imaging.ColorMatrix
    $cm.Matrix33 = $alpha / 255.0
    $attrs.SetColorMatrix($cm)
    $dest = New-Object System.Drawing.Rectangle ([int]$x), ([int]$y), ([int]$w), ([int]$h)
    $g.DrawImage($img, $dest, $crop.X, $crop.Y, $crop.Width, $crop.Height, 'Pixel', $attrs)
    $g.Restore($state)
    $g.DrawPath((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 255, 255, 255)), 1.5), $frame)
    $img.Dispose()
}
Draw-Shot (Join-Path $root 'docs\settings.png') 1000 150 0.78 235
Draw-Shot (Join-Path $root 'docs\main.png')  690 86 0.86 255

# --- Иконка
$icon = [System.Drawing.Image]::FromFile((Join-Path $root 'src\DreddZapret\Assets\app.png'))
$g.DrawImage($icon, 64, 84, 116, 116)
$icon.Dispose()

# --- Текст
$white = [System.Drawing.Brushes]::White
$soft = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 214, 220, 235))
$accent = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 157, 132, 255))
$muted = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 138, 146, 168))

$g.DrawString('DREDDZAPRET', (Font 'Segoe UI Black' 66 'Regular'), $white, 56, 226)
$g.DrawString("Discord, YouTube и Telegram`nбез танцев с бубном", (Font 'Segoe UI Semibold' 34), $soft, 62, 318)
$g.DrawString('автоподбор · проверка DNS · режим для игр', (Font 'Segoe UI' 21), $accent, 64, 424)
$g.DrawString('github.com/PiloTDredd', (Font 'Segoe UI' 22), $muted, 64, 556)

$out = Join-Path $root 'docs\social-preview.png'
$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
"OK: $out"
