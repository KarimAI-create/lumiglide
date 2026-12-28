param($out)
Add-Type -AssemblyName System.Drawing
$pngs=@(); $sizes=16,24,32,48,64,128,256
foreach($s in $sizes){ $b=New-Object Drawing.Bitmap $s,$s; $g=[Drawing.Graphics]::FromImage($b); $g.SmoothingMode='AntiAlias'
 $k=$s/256.0; $p=New-Object Drawing.Drawing2D.GraphicsPath; $r=112*$k
 $p.AddArc(0,0,$r,$r,180,90);$p.AddArc($s-$r-1,0,$r,$r,270,90);$p.AddArc($s-$r-1,$s-$r-1,$r,$r,0,90);$p.AddArc(0,$s-$r-1,$r,$r,90,90);$p.CloseFigure()
 $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(23,27,31))),$p)
 $i=0; foreach($a in 70,130,255){ $x=(52+$i*34)*$k; $pts=@((New-Object Drawing.PointF $x,(66*$k)),(New-Object Drawing.PointF ($x+88*$k),(128*$k)),(New-Object Drawing.PointF $x,(190*$k)))
  $g.FillPolygon((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb($a,255,180,84))),[Drawing.PointF[]]$pts); $i++ }
 $m=New-Object IO.MemoryStream; $b.Save($m,[Drawing.Imaging.ImageFormat]::Png); $pngs+=,$m.ToArray() }
$f=New-Object IO.BinaryWriter ([IO.File]::Create($out)); $f.Write([uint16]0);$f.Write([uint16]1);$f.Write([uint16]$sizes.Count); $o=6+16*$sizes.Count
for($i=0;$i -lt $sizes.Count;$i++){ $z=[byte]($sizes[$i]%256); $f.Write($z);$f.Write($z);$f.Write([uint16]0);$f.Write([uint16]1);$f.Write([uint16]32);$f.Write([uint32]$pngs[$i].Length);$f.Write([uint32]$o); $o+=$pngs[$i].Length }
foreach($p in $pngs){$f.Write([byte[]]$p)}; $f.Close()
