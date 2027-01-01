# APK firmado para instalar en una tablet Android.
# La clave se lee del entorno: ANDROID_KEYSTORE (ruta), ANDROID_KEY_ALIAS y ANDROID_KEY_PASSWORD.
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot

if ($Version -notmatch '^(\d+)\.(\d{1,2})\.(\d{1,2})$') { throw "La versión debe ser como 1.7.0, con el segundo y el tercer número por debajo de 100: $Version" }
# Android solo instala encima si este número crece.
$code = [int]$Matches[1] * 10000 + [int]$Matches[2] * 100 + [int]$Matches[3]
foreach ($name in 'ANDROID_KEYSTORE', 'ANDROID_KEY_ALIAS', 'ANDROID_KEY_PASSWORD') {
    if (-not [Environment]::GetEnvironmentVariable($name)) { throw "Falta la variable $name. CONTRIBUTING.md explica cómo crear la clave de firma." }
}
if (-not (Test-Path $env:ANDROID_KEYSTORE -PathType Leaf)) { throw "No se encuentra la clave de firma: $env:ANDROID_KEYSTORE" }

$out = "$root/artifacts/android"
$build = "$out/publish"
if (Test-Path $build) { Remove-Item $build -Recurse -Force }
New-Item -ItemType Directory -Force $build | Out-Null
dotnet restore "$root/src/ArchSimulator" -p:AndroidOnly=true
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& "$PSScriptRoot/Get-ThirdPartyNotices.ps1" -Output "$out/LICENCIAS-DE-TERCEROS.txt" -Platform Android
# La contraseña no va en la orden: se vería en la lista de procesos y en los registros.
dotnet publish "$root/src/ArchSimulator" -f net10.0-android -c Release -o $build `
    -p:AndroidOnly=true -p:AndroidPackageFormat=apk `
    -p:ApplicationDisplayVersion=$Version -p:ApplicationVersion=$code `
    "-p:ThirdPartyNotices=$out/LICENCIAS-DE-TERCEROS.txt" `
    -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$((Resolve-Path $env:ANDROID_KEYSTORE).Path)" "-p:AndroidSigningKeyAlias=$env:ANDROID_KEY_ALIAS" `
    -p:AndroidSigningKeyPass=env:ANDROID_KEY_PASSWORD -p:AndroidSigningStorePass=env:ANDROID_KEY_PASSWORD
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$apk = "$out/ArchSimulator-v$Version-android.apk"
Copy-Item "$build/com.archsimulator.app-Signed.apk" $apk -Force
"APK: $apk"
