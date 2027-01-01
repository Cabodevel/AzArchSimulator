# Cómo contribuir

Las incidencias y los pull requests son bienvenidos. Para un cambio grande, abre antes una incidencia. Las preguntas y las ideas van mejor en [Discussions](https://github.com/Cabodevel/AzArchSimulator/discussions).

Al participar aceptas el [código de conducta](CODE_OF_CONDUCT.md).

## Antes de enviar un cambio

```powershell
dotnet tool restore
dotnet csharpier format .
dotnet test tests/ArchSimulator.Tests
```

La CI comprueba el formato, compila sin avisos y pasa los tests.

Si tocas la interfaz, pasa también `tests/e2e/flow.js` con la web en marcha. Es una función que recibe una página de [Playwright](https://playwright.dev/) y devuelve la lista de comprobaciones. `tests/e2e/touch.js` comprueba los gestos con los dedos y necesita una página táctil de 800 x 1280 (`hasTouch`).

## Dónde está cada cosa

| Carpeta | Contenido |
|---|---|
| `src/ArchSimulator.Core` | Modelo, catálogo de servicios, reglas y trazador. Sin entrada ni salida de datos. |
| `src/ArchSimulator.Ai` | Proveedores de IA, propuestas y lectura de documentos |
| `src/ArchSimulator.Shared` | Toda la interfaz, común a web, Windows y Android |
| `src/ArchSimulator.Web`, `Web.Client` | Servidor y cliente web |
| `src/ArchSimulator` | Aplicación de Windows y Android (.NET MAUI) |

## Publicar una versión

Al subir una etiqueta `vX.Y.Z`, GitHub Actions crea un borrador con el ZIP de Windows y el APK de Android.

El APK va firmado. La clave se crea una sola vez, fuera del repositorio:

```powershell
keytool -genkeypair -storetype PKCS12 -keystore archsimulator.keystore -alias archsimulator -keyalg RSA -keysize 4096 -validity 10000
```

Guarda una copia del archivo y de su contraseña: sin ellos, Android no deja actualizar la aplicación ya instalada. Después, crea estos secretos en GitHub (Settings > Secrets and variables > Actions):

| Secreto | Valor |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | `[Convert]::ToBase64String([IO.File]::ReadAllBytes("archsimulator.keystore"))`, con la ruta completa del archivo |
| `ANDROID_KEY_ALIAS` | `archsimulator` |
| `ANDROID_KEY_PASSWORD` | La contraseña |

Para crear el APK en tu equipo, define `ANDROID_KEYSTORE` con la ruta del archivo, `ANDROID_KEY_ALIAS` y `ANDROID_KEY_PASSWORD`, y ejecuta `pwsh scripts/Publish-Android.ps1 -Version 1.7.0`.

## Principios

- El motor decide y la IA propone. Ninguna respuesta de un modelo cambia el veredicto.
- Un dato sin declarar es desconocido, nunca correcto.
- Cada regla nueva lleva enlace a la documentación oficial, qué hacer para corregirla y tests de los casos que cumple, falla y sin declarar.
- La interfaz y las reglas están en español; los servicios de Azure conservan su nombre en inglés.

Al contribuir aceptas que tu aportación se publique con la licencia del proyecto, [Sustainable Use License](LICENSE.md).
