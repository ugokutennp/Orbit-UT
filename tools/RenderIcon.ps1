#requires -Version 7.2
# Export the original vector drawing in tools/Orbit.svg. Inkscape is needed
# only to regenerate assets. The application and normal builds use the ICO/PNG.
[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '..\src\Orbit\Assets'),
    [string] $Inkscape = (Join-Path $env:ProgramFiles 'Inkscape\bin\inkscape.com')
)

$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $Inkscape -PathType Leaf)) {
    throw 'Point -Inkscape at the installed Inkscape console executable (inkscape.com).'
}
Add-Type -AssemblyName System.Drawing
$null = [IO.Directory]::CreateDirectory($OutputDirectory)
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path

function Get-OrbitImageBytes([Drawing.Bitmap] $Bitmap) {
    $size = $Bitmap.Width
    $stream = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($stream)
    try {
        if ($size -ge 128) {
            $Bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        } else {
            # Classic bottom-up 32-bit DIB plus an AND mask for small shell icons.
            $writer.Write([int]40)
            $writer.Write([int]$size)
            $writer.Write([int](2 * $size))
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([byte[]]::new(24))
            $stride = [int]([Math]::Ceiling($size / 32.0) * 4)
            $mask = [byte[]]::new($stride * $size)
            for ($row = 0; $row -lt $size; ++$row) {
                for ($x = 0; $x -lt $size; ++$x) {
                    $pixel = $Bitmap.GetPixel($x, $size - 1 - $row)
                    $writer.Write($pixel.ToArgb())
                    if ($pixel.A -eq 0) {
                        $index = $row * $stride + ($x -shr 3)
                        $mask[$index] = $mask[$index] -bor (128 -shr ($x % 8))
                    }
                }
            }
            $writer.Write($mask)
        }
        return ,$stream.ToArray()
    } finally { $writer.Dispose(); $stream.Dispose() }
}

# Windows 11 tray, taskbar and Start sizes at 100% through 400% display scale.
$sizes = 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256
# Render the vector master once at 4x the largest output. Do not resize
# an already reduced icon when generating a smaller frame.
$svg = Join-Path $PSScriptRoot 'Orbit.svg'
$temp = Join-Path ([IO.Path]::GetTempPath()) ("Orbit-" + [Guid]::NewGuid().ToString('N') + ".png")
try {
    & $Inkscape $svg --export-area-page --export-type=png --export-background-opacity=0 --export-width=1024 --export-height=1024 "--export-filename=$temp"
    if ($LASTEXITCODE -ne 0) { throw "Inkscape exited with code $LASTEXITCODE" }
    $master = [Drawing.Bitmap]::new($temp)
    try {
        if ($master.Width -ne 1024 -or $master.Height -ne 1024) { throw "Unexpected SVG export dimensions." }
        $images = foreach ($size in $sizes) {
            $bitmap = [Drawing.Bitmap]::new($size, $size)
            try {
                $g = [Drawing.Graphics]::FromImage($bitmap)
                try {
                    $g.InterpolationMode = 'HighQualityBicubic'
                    $g.PixelOffsetMode = 'HighQuality'
                    $g.CompositingMode = 'SourceCopy'
                    $g.DrawImage($master, 0, 0, $size, $size)
                } finally { $g.Dispose() }
                Get-OrbitImageBytes $bitmap
            } finally { $bitmap.Dispose() }
        }
    } finally { $master.Dispose() }
} finally {
    if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp }
}
[IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'Orbit.png'), $images[-1])
$stream = [IO.File]::Create((Join-Path $OutputDirectory 'Orbit.ico'))
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; ++$i) {
        $edge = [byte]($sizes[$i] % 256)
        $writer.Write($edge)
        $writer.Write($edge)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$images[$i].Length)
        $writer.Write([int]$offset)
        $offset += $images[$i].Length
    }
    foreach ($entry in $images) { $writer.Write([byte[]]$entry) }
} finally { $writer.Dispose(); $stream.Dispose() }

# SteamVR supplies the button margins. Keep the artwork at full bleed.
$vr = Join-Path $PSScriptRoot 'OrbitDashboard.svg'
$thumbnail = Join-Path $OutputDirectory 'OrbitDashboard.png'
& $Inkscape $vr --export-area-page --export-type=png --export-background-opacity=0 --export-width=512 --export-height=512 "--export-filename=$thumbnail"
if ($LASTEXITCODE -ne 0) { throw "Inkscape exited with code $LASTEXITCODE" }
