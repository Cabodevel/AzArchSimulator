# Descarga los iconos oficiales de Azure y copia los que usa el catálogo.
# Licencia: solo para diagramas de arquitectura, formación y documentación.
# https://learn.microsoft.com/azure/architecture/icons/
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$dest = Join-Path $root 'src/ArchSimulator.Shared/wwwroot/icons'
$tmp = Join-Path ([IO.Path]::GetTempPath()) "azure-icons-$([guid]::NewGuid().ToString('n'))"
New-Item -ItemType Directory -Force $dest, $tmp | Out-Null
try {
    $page = (Invoke-WebRequest 'https://learn.microsoft.com/en-us/azure/architecture/icons/').Content
    $url = [regex]::Match($page, 'https://[^"]*Azure_Public_Service_Icons[^"]*\.zip').Value
    if (-not $url) { throw 'No se encuentra el enlace de descarga en la página de iconos.' }
    Invoke-WebRequest $url -OutFile "$tmp/i.zip"
    Expand-Archive "$tmp/i.zip" "$tmp/x"
    $svg = Get-ChildItem "$tmp/x" -Recurse -Filter *.svg
    $catalog = Get-Content (Join-Path $root 'src/ArchSimulator.Core/Catalog/ServiceCatalog.cs') -Raw
    $missing = @()
    foreach ($m in [regex]::Matches($catalog, '(?s)new\("(\w+)", "(?:(?!new\("\w+", ").)*?Icon = "(\d+)"')) {
        $id, $num = $m.Groups[1].Value, $m.Groups[2].Value
        $f = $svg | Where-Object Name -like "$num-icon-service*" | Select-Object -First 1
        if ($f) { Copy-Item $f.FullName "$dest/$id.svg" -Force } else { $missing += "$id ($num)" }
    }
    "Iconos copiados: $((Get-ChildItem $dest -Filter *.svg).Count)"
    if ($missing) { "Sin icono: $($missing -join ', ')" }
} finally { Remove-Item $tmp -Recurse -Force }
