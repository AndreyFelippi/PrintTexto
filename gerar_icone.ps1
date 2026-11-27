# Gera PrintTexto.ico (16, 20, 24, 32, 48, 256 px) - quadrado azul com "T" branco e cantos de selecao
Add-Type -AssemblyName System.Drawing
$tamanhos = 16, 20, 24, 32, 48, 256
$pngs = foreach ($t in $tamanhos) {
    $b = New-Object System.Drawing.Bitmap $t, $t
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $r = [Math]::Max(2, $t * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2; $w = $t - 1
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($w - $d, 0, $d, $d, 270, 90)
    $path.AddArc($w - $d, $w - $d, $d, $d, 0, 90); $path.AddArc(0, $w - $d, $d, $d, 90, 90); $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0, 120, 215))), $path)
    if ($t -ge 24) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(200, 255, 255, 255)), ([Math]::Max(1.5, $t / 16))
        $m = $t * 0.16; $c = $t * 0.2; $f = $t - $m
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF $m, ($m + $c)), (New-Object System.Drawing.PointF $m, $m), (New-Object System.Drawing.PointF ($m + $c), $m)))
        $g.DrawLines($pen, [System.Drawing.PointF[]]@((New-Object System.Drawing.PointF $f, ($f - $c)), (New-Object System.Drawing.PointF $f, $f), (New-Object System.Drawing.PointF ($f - $c), $f)))
    }
    $fonte = New-Object System.Drawing.Font 'Segoe UI', ($t * 0.62), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString('T', $fonte, [System.Drawing.Brushes]::White, (New-Object System.Drawing.RectangleF 0, ($t * 0.03), $t, $t), $sf)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$tamanhos.Count)
$offset = 6 + 16 * $tamanhos.Count
for ($i = 0; $i -lt $tamanhos.Count; $i++) {
    $t = $tamanhos[$i]; $dim = if ($t -ge 256) { 0 } else { $t }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'PrintTexto.ico'), $out.ToArray())
