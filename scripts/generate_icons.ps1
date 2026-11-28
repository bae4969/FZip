$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$extDir = Join-Path $root 'assets\icons\ext'
New-Item -ItemType Directory -Force -Path $extDir | Out-Null

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-ArchiveExtBitmap([int]$size, [string]$label, [System.Drawing.Color]$accent, [System.Drawing.Color]$textColor) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.Clear([System.Drawing.Color]::Transparent)

    # Base rounded document sheet
    $padX = [float]($size * 0.12)
    $padY = [float]($size * 0.06)
    $docW = [float]($size - $padX * 2)
    $docH = [float]($size - $padY * 2)
    $rad  = [float]($size * 0.14)

    $docPath = New-RoundedRectPath $padX $padY $docW $docH $rad
    $bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 38, 38, 42))
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 82, 82, 92), [Math]::Max(1.0, $size * 0.035))
    $g.FillPath($bgBrush, $docPath)
    $g.DrawPath($borderPen, $docPath)

    # Subtle zipper teeth stripe at top center (only when size >= 32)
    if ($size -ge 32) {
        $toothW = [float]($size * 0.085)
        $toothH = [float]($size * 0.045)
        $centerX = [float]($size * 0.5)
        $zipBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(190, $accent.R, $accent.G, $accent.B))
        for ($row = 0; $row -lt 4; $row++) {
            $ty = [float]($padY + $size * (0.10 + $row * 0.075))
            $tx = if ($row % 2 -eq 0) { $centerX - $toothW } else { $centerX }
            $g.FillRectangle($zipBrush, $tx, $ty, $toothW, $toothH)
        }
        $zipBrush.Dispose()
    }

    # Colored extension badge bar across lower half
    $barX = [float]($size * 0.05)
    $barW = [float]($size * 0.90)
    $barH = [float]($size * 0.40)
    $barY = [float]($size * 0.50)
    $barRad = [float]($size * 0.10)

    $barPath = New-RoundedRectPath $barX $barY $barW $barH $barRad
    $barBrush = New-Object System.Drawing.SolidBrush($accent)
    $g.FillPath($barBrush, $barPath)

    # Extension text centered on badge
    $scale = if ($label.Length -ge 3) { 0.25 } else { 0.29 }
    $fontSize = [float][Math]::Max(6.5, $size * $scale)
    $font = New-Object System.Drawing.Font("Segoe UI", $fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $txtBrush = New-Object System.Drawing.SolidBrush($textColor)
    $sf = New-Object System.Drawing.StringFormat
    $sf.Alignment = [System.Drawing.StringAlignment]::Center
    $sf.LineAlignment = [System.Drawing.StringAlignment]::Center
    $txtY = [float]($barY + $size * 0.015)
    $txtRect = New-Object System.Drawing.RectangleF($barX, $txtY, $barW, $barH)
    $g.DrawString($label, $font, $txtBrush, $txtRect, $sf)

    $g.Dispose(); $docPath.Dispose(); $bgBrush.Dispose(); $borderPen.Dispose()
    $barPath.Dispose(); $barBrush.Dispose(); $font.Dispose(); $txtBrush.Dispose(); $sf.Dispose()
    return $bmp
}

function Save-MultiSizeIco([string]$outPath, [string]$label, [System.Drawing.Color]$accent, [System.Drawing.Color]$textColor) {
    $sizes = @(256, 64, 48, 32, 16)
    $pngList = New-Object System.Collections.Generic.List[byte[]]
    foreach ($sz in $sizes) {
        $b = New-ArchiveExtBitmap $sz $label $accent $textColor
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngList.Add($ms.ToArray())
        $ms.Dispose(); $b.Dispose()
    }

    $fs = [System.IO.File]::Create($outPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]
        $bytes = $pngList[$i]
        $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
        $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
        $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32)
        $bw.Write([uint32]$bytes.Length)
        $bw.Write([uint32]$offset)
        $offset += $bytes.Length
    }
    foreach ($bytes in $pngList) { $bw.Write($bytes) }
    $bw.Dispose(); $fs.Dispose()
}

$darkTxt  = [System.Drawing.Color]::FromArgb(255, 18, 18, 22)
$lightTxt = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)

$specs = @(
    @{ ext='zip'; label='ZIP'; color=[System.Drawing.Color]::FromArgb(255, 196, 181, 253); txt=$darkTxt },   # Violet (FZip Accent)
    @{ ext='7z';  label='7Z';  color=[System.Drawing.Color]::FromArgb(255, 108, 203, 95);  txt=$darkTxt },   # Emerald Green
    @{ ext='rar'; label='RAR'; color=[System.Drawing.Color]::FromArgb(255, 251, 146, 60);  txt=$darkTxt },   # Warm Orange
    @{ ext='tar'; label='TAR'; color=[System.Drawing.Color]::FromArgb(255, 56, 189, 248);  txt=$darkTxt },   # Sky Blue
    @{ ext='gz';  label='GZ';  color=[System.Drawing.Color]::FromArgb(255, 45, 212, 191);  txt=$darkTxt },   # Teal
    @{ ext='tgz'; label='TGZ'; color=[System.Drawing.Color]::FromArgb(255, 34, 211, 238);  txt=$darkTxt },   # Cyan
    @{ ext='bz2'; label='BZ2'; color=[System.Drawing.Color]::FromArgb(255, 250, 204, 21);  txt=$darkTxt },   # Amber Yellow
    @{ ext='xz';  label='XZ';  color=[System.Drawing.Color]::FromArgb(255, 129, 140, 248); txt=$lightTxt },  # Indigo
    @{ ext='zst'; label='ZST'; color=[System.Drawing.Color]::FromArgb(255, 52, 211, 153);  txt=$darkTxt },   # Mint
    @{ ext='iso'; label='ISO'; color=[System.Drawing.Color]::FromArgb(255, 148, 163, 184); txt=$darkTxt },   # Slate Disc
    @{ ext='cbz'; label='CBZ'; color=[System.Drawing.Color]::FromArgb(255, 244, 114, 182); txt=$darkTxt }    # Pink
)

foreach ($s in $specs) {
    $path = Join-Path $extDir "$($s.ext).ico"
    Save-MultiSizeIco $path $s.label $s.color $s.txt
}

Get-ChildItem $extDir | Select-Object Name, Length
