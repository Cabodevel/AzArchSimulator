# Reúne las licencias de los paquetes incluidos en la app. Ejecutar después de restaurarla para esa plataforma.
param([Parameter(Mandatory)][string]$Output, [string]$Platform = 'Windows')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$assets = Get-Content "$root/src/ArchSimulator/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$folders = @($assets.packageFolders.Keys)
$text = [Text.StringBuilder]::new("Componentes de terceros incluidos en ArchSimulator para $Platform`n`n")
$used = [Collections.Generic.HashSet[string]]::new()
foreach ($name in $assets.libraries.Keys | Sort-Object) {
    $library = $assets.libraries[$name]
    if ($library.type -ne 'package') { continue }
    $dir = $folders | ForEach-Object { Join-Path $_ $library.path } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $dir) { throw "No se encuentra el paquete $name" }
    $meta = ([xml](Get-Content (Get-ChildItem $dir -Filter *.nuspec | Select-Object -First 1) -Raw)).package.metadata
    $license = if ($meta.license) { $meta.license.InnerText } else { $meta.licenseUrl }
    if ($meta.license.type -eq 'expression') {
        # Puede combinar varias, como «MIT OR Apache-2.0».
        $license -split '[\s()]+' | Where-Object { $_ -and $_ -notin 'AND', 'OR', 'WITH' } | ForEach-Object { [void]$used.Add($_) }
    }
    [void]$text.Append("$('=' * 70)`n$name`nAutores: $($meta.authors)`n$($meta.copyright)`nLicencia: $license`n$($meta.projectUrl)`n")
    Get-ChildItem $dir -File | Where-Object Name -Match '^(licen[sc]e|notice|third.?party)' | ForEach-Object {
        [void]$text.Append("`n--- $($_.Name)`n$(Get-Content $_ -Raw)`n")
    }
}
foreach ($id in $used | Sort-Object) {
    $body = (Invoke-WebRequest "https://raw.githubusercontent.com/spdx/license-list-data/main/text/$id.txt").Content
    [void]$text.Append("$('=' * 70)`nTexto de la licencia $id`n`n$body`n")
}
$runtime = Join-Path (Split-Path (Get-Command dotnet).Source) 'ThirdPartyNotices.txt'
if (Test-Path $runtime) { [void]$text.Append("$('=' * 70)`nAvisos de .NET`n`n$(Get-Content $runtime -Raw)`n") }
Set-Content $Output $text.ToString() -Encoding utf8
"Paquetes: $(@($assets.libraries.Values | Where-Object type -eq 'package').Count). Licencias: $($used -join ', ')"
