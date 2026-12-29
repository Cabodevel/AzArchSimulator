# Ejecutable autocontenido: el equipo de destino no necesita .NET (sí WebView2, incluido en Windows 11).
$root = Split-Path $PSScriptRoot
dotnet publish "$root/src/ArchSimulator" -f net10.0-windows10.0.19041.0 -c Release -r win-x64 --self-contained -p:WindowsAppSDKSelfContained=true -o "$root/artifacts/windows"
exit $LASTEXITCODE
