# Рисует WinStyler.ico (несколько размеров, PNG внутри). Запуск: powershell -ExecutionPolicy Bypass -File make-icon.ps1 <out.ico>
param([string]$Out)
Add-Type -AssemblyName System.Drawing
function New-Png([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
  $m = [Math]::Max(1, [int]($s * 0.04)); $w = $s - 2 * $m; $r = $w * 0.46
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc($m, $m, $r, $r, 180, 90); $path.AddArc($m + $w - $r, $m, $r, $r, 270, 90)
  $path.AddArc($m + $w - $r, $m + $w - $r, $r, $r, 0, 90); $path.AddArc($m, $m + $w - $r, $r, $r, 90, 90); $path.CloseFigure()
  $rect = New-Object System.Drawing.RectangleF $m, $m, $w, $w
  $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 10, 132, 255)), ([System.Drawing.Color]::FromArgb(255, 191, 90, 242)), 60.0
  $g.FillPath($br, $path)
  $fs = $s * 0.52
  $font = New-Object System.Drawing.Font 'Segoe UI', $fs, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
  $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
  $txt = New-Object System.Drawing.RectangleF 0, (-$s * 0.08), $s, $s
  $g.DrawString('W', $font, [System.Drawing.Brushes]::White, $txt, $sf)
  if ($s -ge 32) {
    # мини-Dock: полупрозрачная полоска с тремя точками
    $dw = $s * 0.56; $dh = $s * 0.13; $dx = ($s - $dw) / 2; $dy = $s * 0.70
    $dock = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(110, 255, 255, 255))
    $dp = New-Object System.Drawing.Drawing2D.GraphicsPath; $dr = $dh
    $dp.AddArc($dx, $dy, $dr, $dr, 90, 180); $dp.AddArc($dx + $dw - $dr, $dy, $dr, $dr, 270, 180); $dp.CloseFigure()
    $g.FillPath($dock, $dp)
    $d = $dh * 0.5
    foreach ($i in -1..1) { $g.FillEllipse([System.Drawing.Brushes]::White, ($s / 2 + $i * $dw * 0.28 - $d / 2), ($dy + ($dh - $d) / 2), $d, $d) }
  }
  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  return ,$ms.ToArray()
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { ,(New-Png $s) }
$fsOut = [System.IO.File]::Create($Out); $bw = New-Object System.IO.BinaryWriter $fsOut
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $b = if ($s -ge 256) { 0 } else { $s }
  $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
# превью для глаз
[System.IO.File]::WriteAllBytes(($Out -replace '\.ico$', '-256.png'), $pngs[-1])
