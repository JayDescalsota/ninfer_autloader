# Draws the NInfer Autorun "reload" icon at 1024x1024 with System.Drawing.
# Output: assets/icon-reload.png
param(
    [string]$Out = "D:\Code\ninfer-switcher\assets\icon-reload.png"
)

Add-Type -AssemblyName System.Drawing

$S = 1024
$bmp = [System.Drawing.Bitmap]::new($S, $S)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic

function New-RoundedRectPath([double]$x, [double]$y, [double]$w, [double]$h, [double]$r) {
    $p = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $p.AddArc([float]$x, [float]$y, [float]$d, [float]$d, 180, 90)
    $p.AddArc([float]($x + $w - $d), [float]$y, [float]$d, [float]$d, 270, 90)
    $p.AddArc([float]($x + $w - $d), [float]($y + $h - $d), [float]$d, [float]$d, 0, 90)
    $p.AddArc([float]$x, [float]($y + $h - $d), [float]$d, [float]$d, 90, 90)
    $p.CloseFigure()
    return $p
}

# ---- background: dark navy tile ----
$bgPath = New-RoundedRectPath 0 0 $S $S 190
$bgRect = [System.Drawing.Rectangle]::new(0, 0, $S, $S)
$c1 = [System.Drawing.Color]::FromArgb(255, 23, 28, 60)
$c2 = [System.Drawing.Color]::FromArgb(255, 9, 12, 30)
$bgBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($bgRect, $c1, $c2, [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
$g.FillPath($bgBrush, $bgPath)

# faint inner rim highlight
$rimColor = [System.Drawing.Color]::FromArgb(60, 140, 160, 255)
$rimPen = [System.Drawing.Pen]::new($rimColor, 6)
$g.DrawPath($rimPen, $bgPath)
$rimPen.Dispose()

# ---- reload ring: cyan -> violet gradient arc ----
$cx = 512.0; $cy = 512.0; $radius = 285.0; $penW = 78.0
$startAngle = 115.0; $sweep = 295.0

$cyan = [System.Drawing.Color]::FromArgb(255, 34, 211, 238)
$violet = [System.Drawing.Color]::FromArgb(255, 139, 92, 246)
$gradRect = [System.Drawing.Rectangle]::new([int]($cx - $radius - $penW), [int]($cy - $radius - $penW), [int](2 * ($radius + $penW)), [int](2 * ($radius + $penW)))
$ringGrad = [System.Drawing.Drawing2D.LinearGradientBrush]::new($gradRect, $cyan, $violet, [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
$ringPen = [System.Drawing.Pen]::new($ringGrad, $penW)
$ringPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$ringPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

$ringPath = [System.Drawing.Drawing2D.GraphicsPath]::new()
$ring = [System.Drawing.RectangleF]::new([float]($cx - $radius), [float]($cy - $radius), [float](2 * $radius), [float](2 * $radius))
$ringPath.AddArc($ring, [float]$startAngle, [float]$sweep)
$g.DrawPath($ringPen, $ringPath)

# ---- arrowhead at the arc end, tangent to the circle ----
$endDeg = $startAngle + $sweep
$th = $endDeg * [Math]::PI / 180.0
$tipX = $cx + $radius * [Math]::Cos($th)
$tipY = $cy + $radius * [Math]::Sin($th)
$tx = -[Math]::Sin($th); $ty = [Math]::Cos($th)   # tangent (clockwise travel)
$nx = [Math]::Cos($th);  $ny = [Math]::Sin($th)   # outward normal

$headLen = $penW * 1.7; $headHalf = $penW * 1.02
$p1x = [float]($tipX + $tx * $headLen * 0.95);          $p1y = [float]($tipY + $ty * $headLen * 0.95)
$p2x = [float]($tipX + $tx * $headLen * 0.10 + $nx * $headHalf)
$p2y = [float]($tipY + $ty * $headLen * 0.10 + $ny * $headHalf)
$p3x = [float]($tipX + $tx * $headLen * 0.10 - $nx * $headHalf)
$p3y = [float]($tipY + $ty * $headLen * 0.10 - $ny * $headHalf)
$arrow = [System.Drawing.Drawing2D.GraphicsPath]::new()
$arrow.AddPolygon([System.Drawing.PointF[]]@(
    [System.Drawing.PointF]::new($p1x, $p1y),
    [System.Drawing.PointF]::new($p2x, $p2y),
    [System.Drawing.PointF]::new($p3x, $p3y)))
$arrowBrush = [System.Drawing.SolidBrush]::new($violet)
$g.FillPath($arrowBrush, $arrow)
$arrowBrush.Dispose(); $ringPen.Dispose(); $ringGrad.Dispose()

# ---- CPU chip in the middle ----
$chip = 240.0
$chipX = $cx - $chip / 2; $chipY = $cy - $chip / 2
$chipColor = [System.Drawing.Color]::FromArgb(235, 168, 190, 255)
$chipPen = [System.Drawing.Pen]::new($chipColor, 34)
$chipPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
$chipPath = New-RoundedRectPath $chipX $chipY $chip $chip 46
$g.DrawPath($chipPen, $chipPath)

# die
$diePen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(200, 34, 211, 238), 20)
$die = 90.0
$g.DrawRectangle($diePen, [float]($cx - $die / 2), [float]($cy - $die / 2), [float]$die, [float]$die)
$diePen.Dispose()

# pins: 3 per side
$pinPen = [System.Drawing.Pen]::new($chipColor, 26)
$pinPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$pinPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$pinOut = 52.0
foreach ($f in @(-0.6, 0.0, 0.6)) {
    $off = $f * ($chip / 2.4)
    $g.DrawLine($pinPen, [float]($cx + $off), [float]($chipY - 10), [float]($cx + $off), [float]($chipY - $pinOut))
    $g.DrawLine($pinPen, [float]($cx + $off), [float]($chipY + $chip + 10), [float]($cx + $off), [float]($chipY + $chip + $pinOut))
    $g.DrawLine($pinPen, [float]($chipX - 10), [float]($cy + $off), [float]($chipX - $pinOut), [float]($cy + $off))
    $g.DrawLine($pinPen, [float]($chipX + $chip + 10), [float]($cy + $off), [float]($chipX + $chip + $pinOut), [float]($cy + $off))
}
$pinPen.Dispose(); $chipPen.Dispose()

$dir = Split-Path $Out -Parent
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Host "Wrote $Out"