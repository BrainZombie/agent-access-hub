$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$dest=Join-Path $PSScriptRoot 'hub.ico'
$imgs=@()
foreach($size in @(16,24,32,48,64,128,256)){
    $b=[Drawing.Bitmap]::new($size,$size)
    $g=[Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode='AntiAlias'
    $g.ScaleTransform(($size/64.0),($size/64.0))
    $path=[Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc(1,1,28,28,180,90); $path.AddArc(35,1,28,28,270,90)
    $path.AddArc(35,35,28,28,0,90); $path.AddArc(1,35,28,28,90,90); $path.CloseFigure()
    $bg=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#153F42'))
    $g.FillPath($bg,$path)
    $path.Dispose();$bg.Dispose()
    foreach($s in @(@(0,'#54E2B9'),@(13,'#A0F8DB'),@(26,'#FFFFFF'))){
        $fill=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($s[1]))
        $g.TranslateTransform(0,[float]$s[0])
        $g.FillPolygon($fill,[Drawing.PointF[]]@([Drawing.PointF]::new(13,19),[Drawing.PointF]::new(32,10),[Drawing.PointF]::new(51,19),[Drawing.PointF]::new(51,26),[Drawing.PointF]::new(32,17),[Drawing.PointF]::new(13,26)))
        $g.TranslateTransform(0,-[float]$s[0]);$fill.Dispose()
    }
    $mem=[IO.MemoryStream]::new()
    $b.Save($mem,[Drawing.Imaging.ImageFormat]::Png)
    $imgs+=,[PSCustomObject]@{Size=$size;Data=$mem.ToArray()};$mem.Dispose();$g.Dispose();$b.Dispose()
}
$w=[IO.BinaryWriter]::new([IO.File]::Open($dest,[IO.FileMode]::CreateNew))
try{
    $w.Write([int16]0);$w.Write([int16]1);$w.Write([int16]$imgs.Count)
    $offset=6+16*$imgs.Count
    foreach($img in $imgs){
        $w.Write([byte]($img.Size%256));$w.Write([byte]($img.Size%256));$w.Write([int16]0)
        $w.Write([int16]1);$w.Write([int16]32);$w.Write([int]$img.Data.Length);$w.Write([int]$offset);$offset+=$img.Data.Length
    }
    foreach($img in $imgs){ $w.Write([byte[]]$img.Data) }
}finally{$w.Dispose()}
