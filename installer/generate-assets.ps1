$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$assetsDir = Join-Path $PSScriptRoot "..\src\SparkRecorder.App\Assets"
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    if ($d -gt $w) { $d = $w }
    if ($d -gt $h) { $d = $h }
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-SparkCameraIcon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $k = $size / 512.0

    # Outer soft cyan-violet glow
    $pad = 28.0 * $k
    $box = 456.0 * $k
    $rad = 104.0 * $k
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, $box, $box)

    $glowPath = New-RoundedRectPath ($pad - 4*$k) ($pad - 4*$k) ($box + 8*$k) ($box + 8*$k) ($rad + 4*$k)
    $glowGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(95, 56, 189, 248), [System.Drawing.Color]::FromArgb(110, 217, 70, 239), 45)
    $glowPen = New-Object System.Drawing.Pen($glowGrad, [Math]::Max(2.0, 28.0 * $k))
    $g.DrawPath($glowPen, $glowPath)
    $glowPen.Dispose(); $glowGrad.Dispose(); $glowPath.Dispose()

    # Main dark navy-to-deep-violet squircle background
    $sqPath = New-RoundedRectPath $pad $pad $box $box $rad
    $bgGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(255, 8, 26, 86), [System.Drawing.Color]::FromArgb(255, 42, 14, 96), 45)
    $g.FillPath($bgGrad, $sqPath)
    $bgGrad.Dispose()

    # Inner ambient radial spotlight behind camera
    $spotPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $spotPath.AddEllipse((80 * $k), (80 * $k), (352 * $k), (352 * $k))
    $spotBrush = New-Object System.Drawing.Drawing2D.PathGradientBrush($spotPath)
    $spotBrush.CenterColor = [System.Drawing.Color]::FromArgb(130, 59, 130, 246)
    $spotBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 30, 27, 75))
    $g.SetClip($sqPath)
    $g.FillPath($spotBrush, $spotPath)
    $spotBrush.Dispose(); $spotPath.Dispose()

    # Crisp neon cyan -> blue -> violet -> magenta squircle border
    $rimGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(255, 34, 211, 238), [System.Drawing.Color]::FromArgb(255, 232, 121, 249), 42)
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend
    $blend.Colors = @(
        [System.Drawing.Color]::FromArgb(255, 56, 226, 255),
        [System.Drawing.Color]::FromArgb(255, 59, 130, 246),
        [System.Drawing.Color]::FromArgb(255, 139, 92, 246),
        [System.Drawing.Color]::FromArgb(255, 232, 121, 249)
    )
    $blend.Positions = @(0.0, 0.35, 0.72, 1.0)
    $rimGrad.InterpolationColors = $blend
    $rimPen = New-Object System.Drawing.Pen($rimGrad, [Math]::Max(1.6, 17.0 * $k))
    $g.ResetClip()
    $g.DrawPath($rimPen, $sqPath)
    $rimPen.Dispose(); $rimGrad.Dispose(); $sqPath.Dispose()

    # Viewfinder corner brackets (top-left and bottom-right)
    if ($size -ge 24) {
        $brPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(245, 248, 250, 252), [Math]::Max(1.4, 13.5 * $k))
        $brPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $brPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $brPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

        $tl = New-Object System.Drawing.Drawing2D.GraphicsPath
        $tl.AddLine((96*$k), (168*$k), (96*$k), (114*$k))
        $tl.AddArc((96*$k), (96*$k), (36*$k), (36*$k), 180, 90)
        $tl.AddLine((114*$k), (96*$k), (168*$k), (96*$k))
        $g.DrawPath($brPen, $tl)
        $tl.Dispose()

        $br = New-Object System.Drawing.Drawing2D.GraphicsPath
        $br.AddLine((416*$k), (344*$k), (416*$k), (398*$k))
        $br.AddArc((380*$k), (380*$k), (36*$k), (36*$k), 0, 90)
        $br.AddLine((398*$k), (416*$k), (344*$k), (416*$k))
        $g.DrawPath($brPen, $br)
        $br.Dispose()
        $brPen.Dispose()

        # Glowing Red REC Dot inside top-left bracket (soft radial bloom)
        $recPath = New-Object System.Drawing.Drawing2D.GraphicsPath
        $recPath.AddEllipse((116*$k), (116*$k), (68*$k), (68*$k))
        $recGlow = New-Object System.Drawing.Drawing2D.PathGradientBrush($recPath)
        $recGlow.CenterColor = [System.Drawing.Color]::FromArgb(150, 255, 42, 42)
        $recGlow.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 255, 42, 42))
        $g.FillPath($recGlow, $recPath)
        $recGlow.Dispose(); $recPath.Dispose()
        $recDot = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 48, 48))
        $g.FillEllipse($recDot, (134*$k), (134*$k), (32*$k), (32*$k))
        $recDot.Dispose()
    }

    # Sweeping Neon Cyan -> Violet Orbital Swoosh (behind/around camera)
    $swooshPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $swooshPath.AddBezier(
        (New-Object System.Drawing.PointF((138*$k), (298*$k))),
        (New-Object System.Drawing.PointF((52*$k),  (392*$k))),
        (New-Object System.Drawing.PointF((244*$k), (446*$k))),
        (New-Object System.Drawing.PointF((378*$k), (318*$k)))
    )
    $swooshRect = New-Object System.Drawing.RectangleF((70*$k), (110*$k), (360*$k), (310*$k))
    $swooshBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($swooshRect, [System.Drawing.Color]::FromArgb(255, 34, 211, 238), [System.Drawing.Color]::FromArgb(255, 217, 70, 239), 20)
    $swooshPen = New-Object System.Drawing.Pen($swooshBrush, [Math]::Max(2.0, 28.0 * $k))
    $swooshPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $swooshPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawPath($swooshPen, $swooshPath)
    $swooshPen.Dispose(); $swooshPath.Dispose()

    # Upper thin orbital arc reaching to the spark star
    $topArc = New-Object System.Drawing.Drawing2D.GraphicsPath
    $topArc.AddBezier(
        (New-Object System.Drawing.PointF((205*$k), (168*$k))),
        (New-Object System.Drawing.PointF((280*$k), (112*$k))),
        (New-Object System.Drawing.PointF((384*$k), (110*$k))),
        (New-Object System.Drawing.PointF((404*$k), (218*$k)))
    )
    $topArcPen = New-Object System.Drawing.Pen($swooshBrush, [Math]::Max(1.2, 11.0 * $k))
    $topArcPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $topArcPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawPath($topArcPen, $topArc)
    $topArcPen.Dispose(); $topArc.Dispose(); $swooshBrush.Dispose()

    # Glossy White Camera Body + Lens
    $camRect = New-Object System.Drawing.RectangleF((132*$k), (182*$k), (198*$k), (148*$k))
    $camPath = New-RoundedRectPath $camRect.X $camRect.Y $camRect.Width $camRect.Height (34*$k)
    $camGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($camRect, [System.Drawing.Color]::FromArgb(255, 255, 255, 255), [System.Drawing.Color]::FromArgb(255, 206, 219, 255), 80)
    $g.FillPath($camGrad, $camPath)

    # Camera Lens trapezoid
    $lensPts = @(
        (New-Object System.Drawing.PointF((336*$k), (224*$k))),
        (New-Object System.Drawing.PointF((404*$k), (186*$k))),
        (New-Object System.Drawing.PointF((404*$k), (326*$k))),
        (New-Object System.Drawing.PointF((336*$k), (288*$k)))
    )
    $lensPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $lensPath.AddPolygon($lensPts)
    $g.FillPath($camGrad, $lensPath)
    $camGrad.Dispose(); $camPath.Dispose(); $lensPath.Dispose()

    # Electric Blue Play Triangle inside Camera
    $playPts = @(
        (New-Object System.Drawing.PointF((204*$k), (214*$k))),
        (New-Object System.Drawing.PointF((278*$k), (256*$k))),
        (New-Object System.Drawing.PointF((204*$k), (298*$k)))
    )
    $playRect = New-Object System.Drawing.RectangleF((200*$k), (210*$k), (84*$k), (92*$k))
    $playGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($playRect, [System.Drawing.Color]::FromArgb(255, 14, 165, 233), [System.Drawing.Color]::FromArgb(255, 37, 99, 235), 45)
    $g.FillPolygon($playGrad, $playPts)
    $playPen = New-Object System.Drawing.Pen($playGrad, [Math]::Max(1.0, 10.0 * $k))
    $playPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPolygon($playPen, $playPts)
    $playPen.Dispose(); $playGrad.Dispose()

    # 4-Point Radiant Spark Star (top-right) with soft radial cyan-white bloom
    $cx = 368 * $k; $cy = 124 * $k
    $starGlowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $starGlowPath.AddEllipse(($cx - 56*$k), ($cy - 56*$k), (112*$k), (112*$k))
    $starGlow = New-Object System.Drawing.Drawing2D.PathGradientBrush($starGlowPath)
    $starGlow.CenterColor = [System.Drawing.Color]::FromArgb(200, 125, 211, 252)
    $starGlow.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 56, 189, 248))
    $g.FillPath($starGlow, $starGlowPath)
    $starGlow.Dispose(); $starGlowPath.Dispose()

    $starPts = @(
        (New-Object System.Drawing.PointF($cx, ($cy - 54*$k))),
        (New-Object System.Drawing.PointF(($cx + 10*$k), ($cy - 10*$k))),
        (New-Object System.Drawing.PointF(($cx + 54*$k), $cy)),
        (New-Object System.Drawing.PointF(($cx + 10*$k), ($cy + 10*$k))),
        (New-Object System.Drawing.PointF($cx, ($cy + 54*$k))),
        (New-Object System.Drawing.PointF(($cx - 10*$k), ($cy + 10*$k))),
        (New-Object System.Drawing.PointF(($cx - 54*$k), $cy)),
        (New-Object System.Drawing.PointF(($cx - 10*$k), ($cy - 10*$k)))
    )
    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillPolygon($whiteBrush, $starPts)
    $whiteBrush.Dispose()

    $g.Dispose()
    return $bmp
}

function Save-MultiResIco([string]$icoPath) {
    $sizes = @(16, 24, 32, 48, 64, 128, 256)
    $pngList = New-Object System.Collections.Generic.List[byte[]]
    foreach ($sz in $sizes) {
        $b = Render-SparkCameraIcon $sz
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngList.Add($ms.ToArray())
        $ms.Dispose()
        $b.Dispose()
    }

    $fs = [System.IO.File]::Create($icoPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([UInt16]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]$sizes.Count)

    $offset = 6 + ($sizes.Count * 16)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]
        $data = $pngList[$i]
        $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
        $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([UInt16]1)
        $bw.Write([UInt16]32)
        $bw.Write([UInt32]$data.Length)
        $bw.Write([UInt32]$offset)
        $offset += $data.Length
    }
    foreach ($data in $pngList) {
        $bw.Write($data)
    }
    $bw.Flush(); $bw.Dispose(); $fs.Dispose()
}

# Generate multi-resolution app icon (.ico) & crisp PNGs
Save-MultiResIco (Join-Path $assetsDir "SparkRecorder.ico")

foreach ($spec in @(
    @{ Name = "AppIcon512.png"; S = 512 },
    @{ Name = "AppIcon256.png"; S = 256 },
    @{ Name = "Square150x150Logo.png"; S = 150 },
    @{ Name = "Square44x44Logo.png"; S = 44 },
    @{ Name = "StoreLogo.png"; S = 64 }
)) {
    $bmp = Render-SparkCameraIcon $spec.S
    $bmp.Save((Join-Path $assetsDir $spec.Name), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

Write-Host "Generated new Spark Recorder camera-spark icon & assets in $assetsDir" -ForegroundColor Green
