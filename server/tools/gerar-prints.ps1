# Gera os prints do site em server\docs\prints com o Chrome headless.
# Antes: rode o site em Development em http://localhost:5215 (dotnet run --project src\MilaCollect.Web).
# A página é carregada num iframe do tamanho exato (o Chrome headless não aceita janela com menos de ~500 px
# e só captura a área visível; com o iframe alto e "movimento reduzido", as seções aparecem já reveladas).
param([string]$Base = 'http://localhost:5215')
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\docs\prints'
New-Item -ItemType Directory -Force $out | Out-Null
$tmp = Join-Path ([IO.Path]::GetTempPath()) 'milacollect-prints'
New-Item -ItemType Directory -Force $tmp | Out-Null
$chrome = @('C:\Program Files\Google\Chrome\Application\chrome.exe',
            'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe') | Where-Object { Test-Path $_ } | Select-Object -First 1

function Save-Print([int]$w, [int]$h, [string]$path, [string]$file) {
    # Páginas altas saem em fatias de até 1800 px (o iframe tem a altura toda; a fatia só desloca a visão) e são coladas.
    $fatia = [Math]::Min($h, 1800)
    $bmp = New-Object Drawing.Bitmap $w, $h
    $g = [Drawing.Graphics]::FromImage($bmp)
    for ($y = 0; $y -lt $h; $y += $fatia) {
        $alt = [Math]::Min($fatia, $h - $y)
        $wrap = Join-Path $tmp 'wrap.html'
        Set-Content $wrap "<html><body style='margin:0;overflow:hidden'><iframe src='$Base$path' style='border:0;width:${w}px;height:${h}px;display:block;margin-top:-${y}px'></iframe></body></html>"
        $png = Join-Path $tmp 'shot.png'
        if (Test-Path $png) { Remove-Item $png }
        $ww = [Math]::Max($w, 520)
        # Sem isolamento de sites: o iframe (http) dentro do wrapper (file://) roda no mesmo processo; isolado, o
        # Chrome captura antes de desenhar as imagens do iframe e o celular do topo sai vazio.
        & $chrome --headless=new --disable-gpu --hide-scrollbars "--user-data-dir=$tmp\perfil" --force-device-scale-factor=1 --force-prefers-reduced-motion `
            --disable-site-isolation-trials --disable-features=IsolateOrigins,site-per-process `
            "--window-size=$ww,$fatia" --virtual-time-budget=10000 "--screenshot=$png" "file:///$($wrap.Replace('\','/'))" 2>$null | Out-Null
        $img = [Drawing.Image]::FromFile($png)
        $g.DrawImage($img, (New-Object Drawing.Rectangle 0, $y, $w, $alt), (New-Object Drawing.Rectangle 0, 0, $w, $alt), [Drawing.GraphicsUnit]::Pixel)
        $img.Dispose()
    }
    $bmp.Save((Join-Path $out $file), [Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    "$file"
}
Save-Print 1440 900   '/'            'inicio-desktop-1440-topo.png'
Save-Print 390  844   '/'            'inicio-mobile-390-topo.png'
Save-Print 1440 9460 '/'            'inicio-desktop-1440-inteira.png'
Save-Print 390  13580 '/'            'inicio-mobile-390-inteira.png'
Save-Print 1440 900   '/privacidade' 'privacidade-desktop-1440.png'
Save-Print 390  844   '/termos'      'termos-mobile-390.png'
Save-Print 1440 900   '/r/exemplo'   'responder-desktop-1440.png'
Save-Print 390  844   '/entrar'      'entrar-mobile-390.png'
