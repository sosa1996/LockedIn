# Original vector artwork for LockedIn. Rerun to regenerate the multi-size icon.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$asset = Join-Path (Split-Path -Parent $PSScriptRoot) 'src/Assets'
[IO.Directory]::CreateDirectory($asset) | Out-Null
function New-LockedInRoundRectangle([float]$x,[float]$y,[float]$w,[float]$h,[float]$radius) {
    $p=[Drawing.Drawing2D.GraphicsPath]::new()
    $d=2*$radius
    $p.AddArc($x,$y,$d,$d,180,90)
    $p.AddArc($x+$w-$d,$y,$d,$d,270,90)
    $p.AddArc($x+$w-$d,$y+$h-$d,$d,$d,0,90)
    $p.AddArc($x,$y+$h-$d,$d,$d,90,90)
    $p.CloseFigure()
    return $p
}
function New-LockedInGradient([string]$from, [string]$to,[float]$angle=55) {
    return [Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,256,256),[Drawing.ColorTranslator]::FromHtml($from),[Drawing.ColorTranslator]::FromHtml($to),$angle)
}
$sizes = @(16,20,24,32,40,48,64,96,128,256)
$ico = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $asset 'LockedIn.ico')))
$ico.Write([uint16]0)
$ico.Write([uint16]1)
$ico.Write([uint16]$sizes.Count)
$images = @()
$offset=6+16*$sizes.Count
foreach ($size in $sizes) {
    $bitmap=[Drawing.Bitmap]::new(1024,1024)
    $g=[Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode='AntiAlias'
    $g.ScaleTransform(4,4)
    $body=New-LockedInRoundRectangle 8 40 230 176 36
    $back=New-LockedInGradient '#3ac3ff' '#0b4ebe' 65
    $g.FillPath($back,$body)
    $g.SetClip($body)
    $base=New-LockedInGradient '#287cf6' '#193794' 50
    $g.FillPolygon($base,[Drawing.Point[]]@([Drawing.Point]::new(4,60),[Drawing.Point]::new(123,142),[Drawing.Point]::new(242,60),[Drawing.Point]::new(242,230),[Drawing.Point]::new(4,230)))
    $flap=New-LockedInGradient '#5be2ff' '#1472e8' 40
    $g.FillPolygon($flap,[Drawing.Point[]]@([Drawing.Point]::new(0,38),[Drawing.Point]::new(245,38),[Drawing.Point]::new(245,63),[Drawing.Point]::new(123,144),[Drawing.Point]::new(0,63)))
    $white=[Drawing.Pen]::new([Drawing.Color]::White,13)
    $white.LineJoin='Round'
    $g.DrawLines($white,[Drawing.Point[]]@([Drawing.Point]::new(2,57),[Drawing.Point]::new(123,139),[Drawing.Point]::new(246,57)))
    $g.ResetClip()
    $lock=New-LockedInRoundRectangle 137 117 114 116 35
    $seal=New-LockedInGradient '#20f1cc' '#008994' 85
    $g.FillPath($seal,$lock)
    $g.DrawArc($white,174,142,40,48,180,180)
    $g.DrawLine($white,174,166,174,178)
    $g.DrawLine($white,214,166,214,178)
    $slot=New-LockedInRoundRectangle 161 167 66 43 9
    $g.FillPath([Drawing.Brushes]::White,$slot)
    $g.FillEllipse($seal,187,180,14,16)
    $out=[Drawing.Bitmap]::new($size,$size)
    $draw=[Drawing.Graphics]::FromImage($out)
    $draw.InterpolationMode='HighQualityBicubic'
    $draw.PixelOffsetMode='HighQuality'
    $draw.DrawImage($bitmap,0,0,$size,$size)
    $stream=[IO.MemoryStream]::new()
    $out.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
    $bytes=$stream.ToArray()
    $images+=, $bytes
    if ($size -eq 256) {[IO.File]::WriteAllBytes((Join-Path $asset 'LockedIn.png'),$bytes)}
    $ico.Write([byte]($size%256))
    $ico.Write([byte]($size%256))
    $ico.Write([uint16]0)
    $ico.Write([uint16]1)
    $ico.Write([uint16]32)
    $ico.Write([uint32]$bytes.Length)
    $ico.Write([uint32]$offset)
    $offset+=$bytes.Length
    foreach ($object in @($g,$draw,$bitmap,$out,$body,$back,$base,$flap,$white,$seal,$slot,$lock,$stream)) { $object.Dispose() }
}
foreach ($bytes in $images) { $ico.Write([byte[]]$bytes) }
$ico.Dispose()
