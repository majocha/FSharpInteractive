<#
.SYNOPSIS
  Draws the extension icon (128x128 PNG) to src\FSharp.Interactive.Vsix\Resources\icon.png.
  Run with Windows PowerShell 5.1 (powershell.exe): it uses System.Drawing.
#>
[CmdletBinding()]
param(
    [string] $Path,
    [int] $Size = 128
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $Path) {
    $Path = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\FSharp.Interactive.Vsix\Resources\icon.png'
}
Add-Type -AssemblyName System.Drawing

$s = $Size / 128.0
$bitmap = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bitmap)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$g.Clear([System.Drawing.Color]::Transparent)

function New-RoundedRect([single] $x, [single] $y, [single] $w, [single] $h, [single] $r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

# Background: rounded square, F# blue (top left) to violet (bottom right).
$margin = 4 * $s
$rect = New-RoundedRect $margin $margin ($Size - 2 * $margin) ($Size - 2 * $margin) (24 * $s)
$blue = [System.Drawing.Color]::FromArgb(255, 0x37, 0x8B, 0xBA)
$violet = [System.Drawing.Color]::FromArgb(255, 0x7C, 0x4D, 0xE8)
$gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush (
    (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $Size, $Size), $blue, $violet)
$g.FillPath($gradient, $rect)

# A soft highlight on the upper half, for depth.
$highlight = New-Object System.Drawing.Drawing2D.LinearGradientBrush (
    (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, ($Size + 1)),
    [System.Drawing.Color]::FromArgb(36, 255, 255, 255), [System.Drawing.Color]::FromArgb(0, 255, 255, 255))
$g.FillPath($highlight, $rect)

# Prompt chevron at the left, as a thick stroked path with round ends.
$white = [System.Drawing.Color]::White
$pen = New-Object System.Drawing.Pen $white, (13 * $s)
$pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
$chevron = [System.Drawing.PointF[]]@(
    (New-Object System.Drawing.PointF (20 * $s), (42 * $s)),
    (New-Object System.Drawing.PointF (42 * $s), (64 * $s)),
    (New-Object System.Drawing.PointF (20 * $s), (86 * $s)))
$g.DrawLines($pen, $chevron)

# "F#" in bold white at the right.
$font = New-Object System.Drawing.Font 'Segoe UI', (44 * $s), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
$format = New-Object System.Drawing.StringFormat
$format.Alignment = [System.Drawing.StringAlignment]::Center
$format.LineAlignment = [System.Drawing.StringAlignment]::Center
$format.FormatFlags = [System.Drawing.StringFormatFlags]::NoWrap
$textBox = New-Object System.Drawing.RectangleF (46 * $s), (28 * $s), (80 * $s), (72 * $s)
$brush = New-Object System.Drawing.SolidBrush $white
$g.DrawString('F#', $font, $brush, $textBox, $format)

$g.Dispose()
$bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
$bitmap.Dispose()
Write-Host "Wrote $Path"
