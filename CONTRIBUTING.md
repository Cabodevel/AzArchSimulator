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

Si tocas la interfaz, pasa también `tests/e2e/flow.js` con la web en marcha. Es una función que recibe una página de [Playwright](https://playwright.dev/) y devuelve la lista de comprobaciones.

## Dónde está cada cosa

| Carpeta | Contenido |
|---|---|
| `src/ArchSimulator.Core` | Modelo, catálogo de servicios, reglas y trazador. Sin entrada ni salida de datos. |
| `src/ArchSimulator.Ai` | Proveedores de IA, propuestas y lectura de documentos |
| `src/ArchSimulator.Shared` | Toda la interfaz, común a web y Windows |
| `src/ArchSimulator.Web`, `Web.Client` | Servidor y cliente web |
| `src/ArchSimulator` | Aplicación de Windows (.NET MAUI) |

## Principios

- El motor decide y la IA propone. Ninguna respuesta de un modelo cambia el veredicto.
- Un dato sin declarar es desconocido, nunca correcto.
- Cada regla nueva lleva enlace a la documentación oficial, qué hacer para corregirla y tests de los casos que cumple, falla y sin declarar.
- La interfaz y las reglas están en español; los servicios de Azure conservan su nombre en inglés.

Al contribuir aceptas que tu aportación se publique con la licencia del proyecto, [Sustainable Use License](LICENSE.md).
