<#
.SYNOPSIS
    Creates a Win32 resource file (.res) containing the Synode button icons for the Solid Edge add-in.
.DESCRIPTION
    ISEAddInEx.SetAddInInfoEx loads the button images by resource ID from the add-in DLL itself.
    Each resource is a horizontal strip with one square image per command, in command ID order
    (1 = Export to GLB, 2 = Login/Logout, 3 = Upload to Synode - see SynodeAddIn). Solid Edge slices
    each strip into exactly NumberOfCommands square images, so a strip must contain exactly 3 images.
    ID 101: 20x20 images (60x20 strip), ID 102: 32x32 images (96x32 strip)  - logged out (Login image)
    ID 103: 20x20 images (60x20 strip), ID 104: 32x32 images (96x32 strip)  - logged in  (Logout image)
    ID 105 / 106: single 32x32 Logout / Login images (runtime swap through OnCommandUpdateUI BitmapID).
    Login = open door with an arrow pointing into the doorway; Logout = open door with an arrow leaving it.
    32-bit with alpha (transparent background); RGB is pre-composited over white for hosts that ignore alpha.
    The bitmaps are drawn with System.Drawing and written in the standard .res format so that csc
    embeds them via <Win32Resource>.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputPath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Point([single]$x, [single]$y) {
    return New-Object System.Drawing.PointF($x, $y)
}

function New-Brush([int]$r, [int]$gr, [int]$b) {
    return New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb($r, $gr, $b))
}

function New-LabelFont([single]$s, [double]$ratio) {
    $fontSize = [single]([Math]::Max(5, $s * $ratio))
    return New-Object System.Drawing.Font('Segoe UI', $fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
}

# Image 1 - Export to GLB: isometric cube (3D model) in Synode blue with a red "GLB" band.
function Draw-GlbIcon($g, [single]$s) {
    $top = [System.Drawing.PointF[]]@((New-Point ($s * 0.5) ($s * 0.06)), (New-Point ($s * 0.92) ($s * 0.27)),
        (New-Point ($s * 0.5) ($s * 0.48)), (New-Point ($s * 0.08) ($s * 0.27)))
    $left = [System.Drawing.PointF[]]@((New-Point ($s * 0.08) ($s * 0.27)), (New-Point ($s * 0.5) ($s * 0.48)),
        (New-Point ($s * 0.5) ($s * 0.94)), (New-Point ($s * 0.08) ($s * 0.73)))
    $right = [System.Drawing.PointF[]]@((New-Point ($s * 0.92) ($s * 0.27)), (New-Point ($s * 0.92) ($s * 0.73)),
        (New-Point ($s * 0.5) ($s * 0.94)), (New-Point ($s * 0.5) ($s * 0.48)))
    $g.FillPolygon((New-Brush 110 180 245), $top)
    $g.FillPolygon((New-Brush 30 110 200), $left)
    $g.FillPolygon((New-Brush 15 75 150), $right)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(10, 40, 90), [single]([Math]::Max(1, $s / 20)))
    $g.DrawPolygon($pen, $top); $g.DrawPolygon($pen, $left); $g.DrawPolygon($pen, $right)

    $fmt = New-Object System.Drawing.StringFormat
    $fmt.Alignment = [System.Drawing.StringAlignment]::Center
    $fmt.LineAlignment = [System.Drawing.StringAlignment]::Center
    $band = New-Object System.Drawing.RectangleF(0, ($s * 0.58), $s, ($s * 0.40))
    $g.FillRectangle((New-Brush 200 35 35), $band)
    $g.DrawString('GLB', (New-LabelFont $s 0.30), [System.Drawing.Brushes]::White, $band, $fmt)
}

# Open door shared by the Login / Logout images: frame + light doorway + light-blue door leaf swung open.
# $frameLeft is the left edge of the 0.42-wide frame (unit coordinates); the leaf hangs on the hinge side.
function Draw-OpenDoor($g, [single]$s, [single]$frameLeft, [bool]$hingeLeft) {
    $fl = $s * $frameLeft
    $fr = $s * ($frameLeft + 0.42)
    $top = $s * 0.08
    $bottom = $s * 0.92
    $g.FillRectangle((New-Brush 225 238 252), $fl, $top, ($fr - $fl), ($bottom - $top))
    if ($hingeLeft) {
        $leaf = [System.Drawing.PointF[]]@((New-Point $fl $top), (New-Point ($fl + $s * 0.20) ($top + $s * 0.08)),
            (New-Point ($fl + $s * 0.20) ($bottom + $s * 0.04)), (New-Point $fl $bottom))
    }
    else {
        $leaf = [System.Drawing.PointF[]]@((New-Point $fr $top), (New-Point ($fr - $s * 0.20) ($top + $s * 0.08)),
            (New-Point ($fr - $s * 0.20) ($bottom + $s * 0.04)), (New-Point $fr $bottom))
    }
    $g.FillPolygon((New-Brush 110 180 245), $leaf)
    $outline = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(15, 75, 150), [single]([Math]::Max(1, $s / 16)))
    $g.DrawPolygon($outline, $leaf)
    $frame = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(15, 75, 150), [single]([Math]::Max(1.5, $s / 11)))
    $g.DrawRectangle($frame, $fl, $top, ($fr - $fl), ($bottom - $top))
}

# Horizontal arrow pointing right from unit x $x0 to the tip $x1 (Synode blue, dark outline like the Upload arrow).
function Draw-RightArrow($g, [single]$s, [single]$x0, [single]$x1) {
    $y = $s * 0.5
    $half = $s * 0.09
    $head = $s * 0.20
    $neck = $s * ($x1 - 0.22)
    $arrow = [System.Drawing.PointF[]]@((New-Point ($s * $x0) ($y - $half)), (New-Point $neck ($y - $half)),
        (New-Point $neck ($y - $head)), (New-Point ($s * $x1) $y), (New-Point $neck ($y + $head)),
        (New-Point $neck ($y + $half)), (New-Point ($s * $x0) ($y + $half)))
    $g.FillPolygon((New-Brush 30 110 200), $arrow)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(10, 40, 90), [single]([Math]::Max(1, $s / 20)))
    $g.DrawPolygon($pen, $arrow)
}

# Image 2 - Login to Synode: open door on the right, arrow coming from the left pointing into the doorway.
function Draw-LoginIcon($g, [single]$s) {
    Draw-OpenDoor $g $s 0.54 $true
    Draw-RightArrow $g $s 0.04 0.74
}

# Image 3 - Upload to Synode: blue cloud with a white up arrow.
function Draw-UploadIcon($g, [single]$s) {
    $blue = New-Brush 30 110 200
    $g.FillEllipse($blue, ($s * 0.04), ($s * 0.40), ($s * 0.40), ($s * 0.40))
    $g.FillEllipse($blue, ($s * 0.24), ($s * 0.18), ($s * 0.50), ($s * 0.50))
    $g.FillEllipse($blue, ($s * 0.56), ($s * 0.38), ($s * 0.40), ($s * 0.42))
    $g.FillRectangle($blue, ($s * 0.24), ($s * 0.56), ($s * 0.52), ($s * 0.24))
    $arrow = [System.Drawing.PointF[]]@((New-Point ($s * 0.50) ($s * 0.30)), (New-Point ($s * 0.70) ($s * 0.54)),
        (New-Point ($s * 0.58) ($s * 0.54)), (New-Point ($s * 0.58) ($s * 0.92)), (New-Point ($s * 0.42) ($s * 0.92)),
        (New-Point ($s * 0.42) ($s * 0.54)), (New-Point ($s * 0.30) ($s * 0.54)))
    $g.FillPolygon([System.Drawing.Brushes]::White, $arrow)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(10, 40, 90), [single]([Math]::Max(1, $s / 20)))
    $g.DrawPolygon($pen, $arrow)
}

# Image 2 (alternate strips 103/104) - Logout from Synode: open door on the left, arrow leaving the
# doorway and pointing away to the right.
function Draw-LogoutIcon($g, [single]$s) {
    Draw-OpenDoor $g $s 0.04 $true
    Draw-RightArrow $g $s 0.30 0.96
}

function New-IconStripBytes([int]$Size, [string]$AuthPainter, [switch]$Single) {
    $painters = @('Draw-GlbIcon', $AuthPainter, 'Draw-UploadIcon')
    if ($Single) { $painters = @($AuthPainter) }
    $bmp = New-Object System.Drawing.Bitmap(($Size * $painters.Count), $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $g.Clear([System.Drawing.Color]::Transparent)
        for ($i = 0; $i -lt $painters.Count; $i++) {
            $state = $g.Save()
            $g.SetClip((New-Object System.Drawing.Rectangle(($i * $Size), 0, $Size, $Size)))
            $g.TranslateTransform([single]($i * $Size), [single]0)
            & $painters[$i] $g ([single]$Size)
            $g.Restore($state)
        }
    }
    finally {
        $g.Dispose()
    }
    # GDI+ Bitmap.Save(Bmp) drops the alpha channel, so the 32-bit DIB (BITMAPINFOHEADER + bottom-up BGRA
    # rows, BI_RGB) is written manually. RGB is the colour composited over white and alpha is kept, so the
    # image looks correct whether Solid Edge honours the alpha channel or ignores it (white background).
    $w = $bmp.Width; $h = $bmp.Height
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $src = New-Object byte[] ($data.Stride * $h)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $src, 0, $src.Length)
    $stride = $data.Stride
    $bmp.UnlockBits($data)
    $bmp.Dispose()

    $out = New-Object byte[] (40 + $w * $h * 4)
    $hdr = New-Object System.IO.BinaryWriter((New-Object System.IO.MemoryStream($out, 0, 40)))
    $hdr.Write([int32]40); $hdr.Write([int32]$w); $hdr.Write([int32]$h)    # positive height = bottom-up
    $hdr.Write([uint16]1); $hdr.Write([uint16]32); $hdr.Write([int32]0)    # planes, bit count, BI_RGB
    $hdr.Write([int32]($w * $h * 4)); $hdr.Write([int32]0); $hdr.Write([int32]0)
    $hdr.Write([int32]0); $hdr.Write([int32]0)
    $hdr.Dispose()
    $o = 40
    for ($y = $h - 1; $y -ge 0; $y--) {
        $row = $y * $stride
        for ($x = 0; $x -lt $w; $x++) {
            $p = $row + $x * 4
            $a = [int]$src[$p + 3]
            $white = 255 - $a
            $out[$o] = [byte][Math]::Round(($src[$p] * $a + 255 * $white) / 255)
            $out[$o + 1] = [byte][Math]::Round(($src[$p + 1] * $a + 255 * $white) / 255)
            $out[$o + 2] = [byte][Math]::Round(($src[$p + 2] * $a + 255 * $white) / 255)
            $out[$o + 3] = [byte]$a
            $o += 4
        }
    }
    # An RT_BITMAP resource is a packed DIB (a BMP file without its BITMAPFILEHEADER).
    return ,$out
}

function Write-ResEntry([System.IO.BinaryWriter]$w, [int]$type, [int]$id, [byte[]]$data, [int]$memoryFlags, [int]$language) {
    $w.Write([uint32]$data.Length)  # DataSize
    $w.Write([uint32]32)            # HeaderSize
    $w.Write([uint16]0xFFFF); $w.Write([uint16]$type)
    $w.Write([uint16]0xFFFF); $w.Write([uint16]$id)
    $w.Write([uint32]0)             # DataVersion
    $w.Write([uint16]$memoryFlags)
    $w.Write([uint16]$language)
    $w.Write([uint32]0)             # Version
    $w.Write([uint32]0)             # Characteristics
    if ($data.Length -gt 0) { $w.Write($data) }
    $pad = (4 - ($data.Length % 4)) % 4
    for ($i = 0; $i -lt $pad; $i++) { $w.Write([byte]0) }
}

$dir = Split-Path -Parent ([System.IO.Path]::GetFullPath($OutputPath))
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }

$stream = [System.IO.File]::Create($OutputPath)
$writer = New-Object System.IO.BinaryWriter($stream)
try {
    Write-ResEntry $writer 0 0 ([byte[]]@()) 0 0          # mandatory empty entry at the start of a .res file
    Write-ResEntry $writer 2 101 (New-IconStripBytes 20 'Draw-LoginIcon') 0x1030 0x0409
    Write-ResEntry $writer 2 102 (New-IconStripBytes 32 'Draw-LoginIcon') 0x1030 0x0409
    Write-ResEntry $writer 2 103 (New-IconStripBytes 20 'Draw-LogoutIcon') 0x1030 0x0409
    Write-ResEntry $writer 2 104 (New-IconStripBytes 32 'Draw-LogoutIcon') 0x1030 0x0409
    # Single 32x32 images returned as BitmapID by OnCommandUpdateUI to swap the Login/Logout image at runtime.
    Write-ResEntry $writer 2 105 (New-IconStripBytes 32 'Draw-LogoutIcon' -Single) 0x1030 0x0409
    Write-ResEntry $writer 2 106 (New-IconStripBytes 32 'Draw-LoginIcon' -Single) 0x1030 0x0409
}
finally {
    $writer.Dispose()
}
Write-Host "Icon resource created: $OutputPath"
