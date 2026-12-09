param([string]$outDir)
Add-Type -AssemblyName System.Drawing

function New-Hero {
  param(
    [string]$Path,
    [System.Drawing.Color]$Top, [System.Drawing.Color]$Mid, [System.Drawing.Color]$Bottom,
    [double]$SunX, [double]$SunY, [double]$SunR,
    [System.Drawing.Color]$SunCore, [System.Drawing.Color]$SunGlow,
    [System.Drawing.Color]$Horizon,
    [bool]$Crescent = $false,
    [System.Drawing.Color]$SkyBite = [System.Drawing.Color]::FromArgb(255,0,0,0)
  )
  $w = 720; $h = 200
  $bmp = New-Object System.Drawing.Bitmap($w, $h)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias

  # vertical sky gradient with 3 stops
  $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
  $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, $Top, $Bottom, 90)
  $blend = New-Object System.Drawing.Drawing2D.ColorBlend
  $blend.Colors = @($Top, $Mid, $Bottom)
  $blend.Positions = @(0.0, 0.55, 1.0)
  $brush.InterpolationColors = $blend
  $g.FillRectangle($brush, $rect)

  # wide soft glow around the sun/moon
  $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
  $gr = $SunR * 2.6
  $glowPath.AddEllipse([float]($SunX - $gr), [float]($SunY - $gr), [float]($gr * 2), [float]($gr * 2))
  $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
  $pgb.CenterColor = $SunGlow
  $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 0, 0, 0))
  $g.FillPath($pgb, $glowPath)

  if ($Crescent) {
    # moon disc, then bite it with a sky-colored circle
    $g.FillEllipse((New-Object System.Drawing.SolidBrush($SunCore)), [float]($SunX - $SunR), [float]($SunY - $SunR), [float]($SunR * 2), [float]($SunR * 2))
    $biteR = $SunR * 0.86
    $g.FillEllipse((New-Object System.Drawing.SolidBrush($SkyBite)), [float]($SunX - $biteR + $SunR * 0.66), [float]($SunY - $biteR - $SunR * 0.28), [float]($biteR * 2), [float]($biteR * 2))
  }
  else {
    $g.FillEllipse((New-Object System.Drawing.SolidBrush($SunCore)), [float]($SunX - $SunR), [float]($SunY - $SunR), [float]($SunR * 2), [float]($SunR * 2))
  }

  # stars for the night sky
  if ($Crescent) {
    $starBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(220, 235, 240, 255))
    $pts = @(@(80,40,2.2),@(160,90,1.6),@(250,35,1.8),@(340,70,1.4),@(470,30,2.0),@(560,80,1.5),@(640,45,2.2),@(300,130,1.2),@(600,140,1.3),@(120,140,1.1))
    foreach ($p in $pts) {
      $g.FillEllipse($starBrush, [float]($p[0]), [float]($p[1]), [float]($p[2] * 2), [float]($p[2] * 2))
    }
  }

  # horizon strip at the bottom
  $hz = New-Object System.Drawing.SolidBrush($Horizon)
  $g.FillRectangle($hz, 0, $h - 10, $w, 10)

  $g.Dispose()
  $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
}

function C { param($a,$r,$gr,$b) return [System.Drawing.Color]::FromArgb($a,$r,$gr,$b) }

New-Hero -Path "$outDir\hero-morning.png" `
  -Top (C 255 255 214 165) -Mid (C 255 255 176 118) -Bottom (C 255 247 138 88) `
  -SunX 216 -SunY 138 -SunR 34 `
  -SunCore (C 255 255 240 205) -SunGlow (C 190 255 235 190) `
  -Horizon (C 120 214 120 78)

New-Hero -Path "$outDir\hero-day.png" `
  -Top (C 255 92 168 235) -Mid (C 255 148 204 245) -Bottom (C 255 205 232 252) `
  -SunX 560 -SunY 56 -SunR 30 `
  -SunCore (C 255 255 252 224) -SunGlow (C 170 255 250 205) `
  -Horizon (C 120 96 176 216)

New-Hero -Path "$outDir\hero-evening.png" `
  -Top (C 255 76 52 108) -Mid (C 255 214 92 84) -Bottom (C 255 255 170 92) `
  -SunX 360 -SunY 186 -SunR 46 `
  -SunCore (C 255 255 214 150) -SunGlow (C 180 255 170 110) `
  -Horizon (C 140 62 34 58)

New-Hero -Path "$outDir\hero-night.png" `
  -Top (C 255 10 16 38) -Mid (C 255 24 40 76) -Bottom (C 255 46 70 116) `
  -SunX 540 -SunY 64 -SunR 32 `
  -SunCore (C 255 232 238 255) -SunGlow (C 120 190 205 255) `
  -Horizon (C 140 18 28 52) `
  -Crescent $true -SkyBite (C 255 24 40 76)

Write-Host "DONE"
