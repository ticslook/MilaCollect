param([string]$In, [string]$OutSvg, [string]$OutRazor)
# Gera o mapa do Brasil (pontos) a partir da malha do IBGE e as rotas curvas dos pontos de coleta.
$inv = [Globalization.CultureInfo]::InvariantCulture
$g = Get-Content $In -Raw | ConvertFrom-Json
$lon0 = -74.2; $lat0 = 5.5; $k = 20.0; $cx = [Math]::Cos(15 * [Math]::PI / 180)
function X($lon) { ($lon - $lon0) * $k * $cx }
function Y($lat) { ($lat0 - $lat) * $k }
function F($v) { ([Math]::Round($v, 1)).ToString($inv) }
$W = [Math]::Ceiling((X -34.6)) + 4; $H = [Math]::Ceiling((Y -33.9)) + 4

function RingPath($ring) {
    $sb = New-Object Text.StringBuilder
    $first = $true; $lastX = $null; $lastY = $null
    foreach ($pt in $ring) {
        $x = ([Math]::Round((X $pt[0]))).ToString($inv); $y = ([Math]::Round((Y $pt[1]))).ToString($inv)
        if ($x -eq $lastX -and $y -eq $lastY) { continue }
        [void]$sb.Append($(if ($first) { 'M' } else { 'L' })).Append($x).Append(',').Append($y)
        $first = $false; $lastX = $x; $lastY = $y
    }
    [void]$sb.Append('Z'); $sb.ToString()
}
$north = '11','12','13','14','15','16','17'
$paths = @{ rest = New-Object Text.StringBuilder; north = New-Object Text.StringBuilder; ro = New-Object Text.StringBuilder }
foreach ($f in $g.features) {
    $code = [string]$f.properties.codarea
    # foreach explícito: o pipeline do PowerShell "desenrola" arrays de 1 elemento e embaralha os níveis.
    $polys = New-Object System.Collections.ArrayList
    if ($f.geometry.type -eq 'Polygon') { [void]$polys.Add($f.geometry.coordinates) }
    else { foreach ($pl in $f.geometry.coordinates) { [void]$polys.Add($pl) } }
    $sbD = New-Object Text.StringBuilder
    foreach ($pl in $polys) { foreach ($ring in $pl) { [void]$sbD.Append((RingPath $ring)) } }
    $d = $sbD.ToString()
    $bucket = if ($code -eq '11') { 'ro' } elseif ($north -contains $code) { 'north' } else { 'rest' }
    [void]$paths[$bucket].Append($d)
}
$svg = @"
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 $W $H" role="img" aria-label="Mapa do Brasil em pontos, com destaque para a região Norte e Rondônia">
<defs>
<pattern id="a" width="9" height="9" patternUnits="userSpaceOnUse"><circle cx="4.5" cy="4.5" r="1.9" fill="#8EB69B" fill-opacity=".42"/></pattern>
<pattern id="b" width="9" height="9" patternUnits="userSpaceOnUse"><circle cx="4.5" cy="4.5" r="2" fill="#8EB69B" fill-opacity=".7"/></pattern>
<pattern id="c" width="9" height="9" patternUnits="userSpaceOnUse"><circle cx="4.5" cy="4.5" r="2.3" fill="#DAF1DE"/></pattern>
</defs>
<path fill="url(#a)" d="$($paths.rest)"/>
<path fill="url(#b)" d="$($paths.north)"/>
<path fill="#DAF1DE" fill-opacity=".06" d="$($paths.ro)"/>
<path fill="url(#c)" d="$($paths.ro)"/>
</svg>
"@
[IO.File]::WriteAllText($OutSvg, $svg, (New-Object Text.UTF8Encoding($false)))

# Pontos de coleta (ilustrativos) e rotas a partir de São Felipe D'Oeste/RO.
$hub = @{ n = "São Felipe D'Oeste"; lat = -11.90; lon = -61.50 }
$pts = @(
  @{ n='Porto Velho'; lat=-8.76; lon=-63.90 }, @{ n='Ji-Paraná'; lat=-10.88; lon=-61.95 },
  @{ n='Vilhena'; lat=-12.74; lon=-60.15 }, @{ n='Ariquemes'; lat=-9.91; lon=-63.04 },
  @{ n='Rio Branco'; lat=-9.97; lon=-67.81 }, @{ n='Manaus'; lat=-3.12; lon=-60.02 },
  @{ n='Altamira'; lat=-3.20; lon=-52.21 }, @{ n='Belém'; lat=-1.46; lon=-48.49 },
  @{ n='Cuiabá'; lat=-15.60; lon=-56.10 }, @{ n='Brasília'; lat=-15.79; lon=-47.88 },
  @{ n='Ilhéus'; lat=-14.79; lon=-39.05 }, @{ n='Fortaleza'; lat=-3.73; lon=-38.52 },
  @{ n='São Paulo'; lat=-23.55; lon=-46.63 }, @{ n='Porto Alegre'; lat=-30.03; lon=-51.23 }
)
$hx = X $hub.lon; $hy = Y $hub.lat
$sb = New-Object Text.StringBuilder
[void]$sb.AppendLine("<svg class=`"rotas`" viewBox=`"0 0 $W $H`" aria-hidden=`"true`" focusable=`"false`">")
$i = 0
foreach ($p in $pts) {
    $px = X $p.lon; $py = Y $p.lat
    $dx = $px - $hx; $dy = $py - $hy; $len = [Math]::Sqrt($dx*$dx + $dy*$dy)
    $bend = [Math]::Min(0.35 * $len, 120); $sign = if ($i % 2) { 1 } else { -1 }
    $mx = ($hx + $px) / 2 - $dy / $len * $bend * $sign; $my = ($hy + $py) / 2 + $dx / $len * $bend * $sign
    $delay = ([Math]::Round(0.25 * $i, 2)).ToString($inv)
    [void]$sb.AppendLine("  <path class=`"rota`" style=`"--d:${delay}s`" d=`"M$(F $hx),$(F $hy) Q$(F $mx),$(F $my) $(F $px),$(F $py)`"/>")
    [void]$sb.AppendLine("  <circle class=`"ponto`" style=`"--d:${delay}s`" cx=`"$(F $px)`" cy=`"$(F $py)`" r=`"5`"/>")
    $i++
}
[void]$sb.AppendLine("  <circle class=`"pulso`" cx=`"$(F $hx)`" cy=`"$(F $hy)`" r=`"9`"/>")
[void]$sb.AppendLine("  <circle class=`"base`" cx=`"$(F $hx)`" cy=`"$(F $hy)`" r=`"7`"/>")
[void]$sb.AppendLine("</svg>")
$razor = "@* Gerado por server\tools\gerar-mapa.ps1 a partir da malha do IBGE. Rotas e pontos são ilustrativos. *@`r`n" + $sb.ToString()
[IO.File]::WriteAllText($OutRazor, $razor, (New-Object Text.UTF8Encoding($false)))
"svg $((Get-Item $OutSvg).Length) bytes, viewBox $W x $H"
