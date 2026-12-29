# ArchSimulator

Simulador de arquitecturas de Azure: colocas servicios, los conectas, trazas tráfico salto a salto y obtienes los gaps que faltan para producción. Una IA puede proponer cambios, crear el diseño desde un documento y revisarlo.

Un motor de reglas decide el veredicto. La IA solo propone y nada se aplica sin tu aprobación. Valida el diseño declarado, no un despliegue real, y no sustituye una auditoría.

## Preparar

Necesitas el SDK de .NET 10 o posterior y, para la app de Windows, `dotnet workload install maui-windows`. Descarga una vez los iconos oficiales (su licencia solo permite usarlos en diagramas, formación y documentación):

```powershell
pwsh scripts/Get-AzureIcons.ps1
```

## Usar

| Versión | Comando |
|---|---|
| Web local | `dotnet run --project src/ArchSimulator.Web` y abre http://localhost:5166 |
| Windows | `dotnet run --project src/ArchSimulator -f net10.0-windows10.0.19041.0` |
| Ejecutable de Windows | `pwsh scripts/Publish-Windows.ps1` deja la app en `artifacts/windows` |

Las dos comparten los proyectos de `%LOCALAPPDATA%\ArchSimulator`.

- **Colocar:** elige un servicio y haz clic en el lienzo. Arrástralo dentro o fuera de una VNet o subnet.
- **Conectar:** selecciona un icono y arrastra su punto lateral hasta otro. Desde un contenedor, arrastra con Mayús.
- **Cambiar el tamaño:** selecciona un icono o contenedor y arrastra su esquina inferior derecha.
- **Formato del texto:** en «Propiedades», con un icono, un contenedor o una línea de tráfico seleccionados. Puedes copiarlo a todos los de su clase.
- **Guardar como:** crea otra versión con nombre propio; la original no cambia.
- **Modificar una línea:** selecciónala y arrastra sus extremos (por el borde o a otro elemento) o los puntos pequeños para curvarla. Doble clic quita un punto de curva. En «Propiedades» eliges forma y lados.
- **Anotaciones:** textos, notas, cuadros, globos, formas, flechas, marcos y números de paso, en el primer grupo de la paleta. Doble clic para escribir. Suelta la punta sobre un icono y lo seguirá. No se validan; la IA lee sus textos como contexto.
- **Texto en una línea:** en «Propiedades» de cualquier conexión. En el dibujo sustituye al puerto.
- **Exportar:** imagen PNG, con fondo blanco o transparente, o archivo JSON del proyecto.
- **Trazo discontinuo:** falta un dato. Nunca cuenta como correcto.

## Modelos de IA

| Modelo | Requisito |
|---|---|
| Claude | Claude Code instalado y con sesión iniciada. Usa tu suscripción, solo para ti: no sirvas a otras personas con ella. |
| LM Studio | Servidor local en marcha. Carga el modelo con 32 000 tokens de contexto o más para documentos largos. |
| Foundry | Endpoint y nombre del despliegue en «Asistente > Configurar modelos», y rol Cognitive Services User. En local usa tu sesión de Entra. |

La web desplegada en Azure solo ofrece Foundry.

## Reglas

Las incluidas están en `src/ArchSimulator.Core/Rules/BuiltInRules.cs` y su relación con ISO 27001, ENS, NIS2 y DORA en `rules/frameworks.yaml` (orientativa). Las tuyas se escriben en YAML en la pestaña «Reglas»; hay un ejemplo en `rules/ejemplo-reglas-propias.yaml`.

## Desplegar la web en Azure

`infra/main.bicep` crea Container Apps, Storage privado, registro de contenedores, logs, el registro en Entra sin secretos y su credencial federada. Aún no se ha desplegado nunca: revísalo con `what-if` antes.

1. Requisitos: permisos de Owner en el resource group, y permiso en Entra para crear aplicaciones y conceder consentimiento de administrador. Asignar un grupo requiere Entra ID P1.
2. Primer despliegue, sin imagen:
   `az deployment group create -g <rg> -f infra/main.bicep -p foundryEndpoint=<url> foundryDeployment=<nombre> allowedGroupId=<objectId>`
3. Construye la imagen: `az acr build -r <registryName> -t archsim:1 .`
4. Repite el despliegue añadiendo `image=<registro>.azurecr.io/archsim:1`.
5. Da el rol Cognitive Services User sobre Foundry al grupo (`foundryAuth=User`) o a la managed identity (`foundryAuth=ManagedIdentity`).

Con `User`, cada persona llama a Foundry con sus propios permisos. Hay una sola réplica porque los tokens de usuario se guardan en memoria.

## Pruebas

`dotnet test tests/ArchSimulator.Tests`. El recorrido de interfaz está en `tests/e2e/flow.js` (Playwright) y sirve para la web y para Windows.

## Móvil

La interfaz y el motor ya son compartidos. `-p:IncludeMobile=true` activa Android, iOS y Mac, sin probar. Falta que la app móvil llame a la IA y a los proyectos a través del servidor web.
