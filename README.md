# ArchSimulator

[![CI](https://github.com/Cabodevel/AzArchSimulator/actions/workflows/ci.yml/badge.svg)](https://github.com/Cabodevel/AzArchSimulator/actions/workflows/ci.yml)
[![Seguridad](https://github.com/Cabodevel/AzArchSimulator/actions/workflows/security.yml/badge.svg)](https://github.com/Cabodevel/AzArchSimulator/actions/workflows/security.yml)
[![Licencia: Sustainable Use](https://img.shields.io/badge/licencia-Sustainable%20Use-blue)](LICENSE.md)

Un «Packet Tracer» para Azure: dibujas una arquitectura, trazas el tráfico salto a salto y ves qué le falta para estar lista para producción. Funciona en Windows, en tablets Android y en el navegador.

*English: an Azure architecture simulator with traffic tracing and enterprise-readiness checks. The interface is in Spanish.*

![Traza de una App Service a una base de datos SQL por private endpoint](docs/img/traza.png)

## Qué hace

- **Dibuja** con 81 elementos de Azure, incluidos sus contenedores: suscripción, resource group, VNet, subnet y hub de Virtual WAN. Dentro de AKS y de Container Apps puedes colocar los pods y las aplicaciones que ejecutan.
- **Traza el tráfico** entre dos elementos: DNS, NSG, rutas, peering, firewall, private endpoint, puerto, cifrado, identidad y retorno. Si no llega, dice en qué salto se corta y por qué.
- **Valida el diseño** con reglas de seguridad, fiabilidad, operación, rendimiento y coste, basadas en Well-Architected y Landing Zones, incluida la seguridad de agentes de IA. Muchos fallos se arreglan con un clic.
- **Relaciona los gaps** con ISO 27001, ENS, NIS2 y DORA, de forma orientativa, y descarga un informe.
- **Admite tus reglas**, escritas en YAML.
- **Exporta a Bicep o Terraform** todo lo que se puede desplegar, con una lista de lo que falta por decidir.
- **Usa IA si quieres** para proponer cambios, crear el diseño desde un documento (DOCX, PDF, Markdown o TXT) o revisarlo.
- **Presenta** con notas, globos, formas y pasos numerados, y exporta a PNG, con o sin fondo.

Un motor de reglas decide el veredicto. La IA solo propone y nada se aplica sin tu aprobación. Se evalúa el diseño que declaras, no un despliegue real: no sustituye una auditoría.

![Validación con un fallo crítico y su arreglo](docs/img/validacion.png)

## Instalar

### Descargar para Windows

Descarga el ZIP de la última versión en [Releases](https://github.com/Cabodevel/AzArchSimulator/releases), descomprímelo entero y abre `ArchSimulator.exe`. No necesita .NET; sí WebView2, incluido en Windows 11. El ejecutable no está firmado, así que Windows puede mostrar un aviso la primera vez.

### Instalar en una tablet Android

Descarga el APK de la última versión en [Releases](https://github.com/Cabodevel/AzArchSimulator/releases) y ábrelo en la tablet. Android pedirá permiso para instalar aplicaciones de ese origen. Necesita Android 7 o posterior y un procesador de 64 bits. Está pensada para tablets: en un teléfono se instala, pero la pantalla se queda pequeña.

Es la misma aplicación y funciona sin conexión. En la tablet no están el asistente de IA ni la compilación y simulación de Bicep y Terraform; el código sí se puede generar y compartir.

Los proyectos se guardan en la tablet. Para seguir en el PC, pulsa **Exportar**, **Compartir archivo JSON** y envíatelo; en el PC, **Abrir** y «Desde un archivo». Al revés funciona igual.

### Compilar desde el código

Necesitas [Git](https://git-scm.com/), el [SDK de .NET 10](https://dotnet.microsoft.com/download) o posterior y [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell).

```powershell
git clone https://github.com/Cabodevel/AzArchSimulator.git
cd AzArchSimulator
pwsh scripts/Get-AzureIcons.ps1
```

El último comando descarga los iconos oficiales de Azure, que no se guardan en este repositorio: son de Microsoft y solo se pueden usar en diagramas, formación y documentación. Sin ellos la aplicación funciona, pero no muestra los iconos.

#### Web local

```powershell
dotnet run --project src/ArchSimulator.Web
```

Abre <http://localhost:5166>. Solo se puede acceder desde tu equipo.

#### Aplicación de Windows

```powershell
dotnet workload install maui-windows
pwsh scripts/Publish-Windows.ps1
```

El ejecutable queda en `artifacts/windows/ArchSimulator.exe`. Necesita WebView2, incluido en Windows 11.

#### Aplicación de Android

```powershell
dotnet workload install maui-android
dotnet build src/ArchSimulator -p:AndroidOnly=true -t:Run
```

Instala la aplicación en el dispositivo o emulador conectado. Para crear el APK firmado, consulta [CONTRIBUTING.md](CONTRIBUTING.md#publicar-una-versión).

En Windows, las dos versiones comparten los proyectos, guardados en `%LOCALAPPDATA%\ArchSimulator`.

## Usar

### Primeros pasos

1. Elige una de las plantillas de la pantalla inicial, por ejemplo «Web zonal con PaaS privado».
2. Pulsa **Trazar tráfico** y elige origen y destino. Desmarca «Comprobar identidad» para ver solo la red.
3. Abre **Validación**. «Qué hacer ahora» propone los tres pasos que más acercan a «Apta»; debajo están todos los gaps, con su explicación y la documentación.
4. Abre **Red** para ver el estado de cada conexión y el patrón de red que recomienda Microsoft para cada servicio. «Ver propuesta» enseña los cambios antes de aplicarlos.
5. En la misma pestaña, añade **requisitos**: qué tráfico debe llegar y cuál no, como «Internet no debe llegar a la base de datos». Se comprueban con cada cambio.
6. Cambia algo, como permitir el acceso público de la base de datos, y observa el veredicto.

### Con los dedos

| Para | Haz esto |
|---|---|
| Moverte y ampliar | Un dedo sobre el fondo mueve la vista. Dos dedos amplían. |
| Abrir el menú | Mantén el dedo sobre un elemento. |
| Conectar | Toca un elemento y arrastra desde su punto azul. |
| Elegir varios | Pulsa **Elegir varios** y toca los elementos, o rodéalos con un recuadro. |

### Editar

| Para | Haz esto |
|---|---|
| Encontrar algo | `Ctrl+K`: busca en el diagrama, en los servicios y en las acciones, sin importar tildes ni mayúsculas. |
| Colocar un servicio | Elígelo en la paleta y haz clic en el lienzo. Arrástralo dentro o fuera de una VNet o subnet. |
| Conectar | Selecciona un icono y arrastra su punto lateral hasta otro. Desde un contenedor, arrastra con Mayús. El sentido da igual: si se guarda al revés, la app le da la vuelta. Al conectar un private endpoint se crea su DNS privado; un solo «Deshacer» lo quita. |
| Preparar toda la red | Panel «Red» o Ctrl+K: «Preparar la red» usa lo recomendado y «Elegir paso a paso» hace cinco preguntas. Las dos enseñan la propuesta antes de aplicarla. |
| Saber qué le falta de red a un elemento | Selecciónalo: «Propiedades» empieza por lo que falta, con su botón. |
| Ver qué ejecuta AKS o Container Apps | Suelta un pod o una container app encima, o usa «Añadir» en «Propiedades». Vacíos, se pueden mostrar como icono. |
| Cambiar el tamaño | Selecciona el elemento y arrastra cualquiera de sus bordes o esquinas. «Usar este tamaño en todos los iconos» los iguala. |
| Elegir un rol o un plan | Despliega la lista del cuadro: primero lo propio del servicio y después lo general. También puedes escribir cualquier otro valor. |
| Elegir la región | En las propiedades de cada recurso o de su grupo, por código o por nombre: «suecia» encuentra Sweden Central. Un recurso sin región usa la de su VNet, su grupo o la arquitectura, y el campo dice de cuál le viene. |
| Saber si un modelo está en tu región | En un despliegue de modelo, el campo «Modelo y versión» ofrece primero los de la región de Foundry. Si el elegido no figura, dice dónde está y propone alternativas. También dice dónde se procesan y se guardan los datos. |
| Tener Foundry en otra región | «Preparar la red» crea una VNet en la región de Foundry solo si hay agentes con red propia, y la conecta con la principal. Para llamar a un modelo basta un private endpoint en tu VNet. La plantilla «Agente con Foundry en otra región» es un ejemplo completo. |
| Crear reglas de red | En «Propiedades» de un NSG, un firewall o una tabla de rutas: elige origen, destino y servicio entre lo que hay en el diagrama. La app pone el puerto y la prioridad, y avisa de las reglas que no actúan. «Ver como texto» permite pegar muchas. |
| Crear las reglas de lo dibujado | «Crear reglas según las conexiones», en un NSG o un firewall: propone las que faltan y, en el NSG, cierra el resto de la entrada. Si la traza se corta en uno, «Permitir este tráfico» propone la regla. Se ve antes de aplicarlo. |
| Tener los últimos roles, planes, iconos, regiones y modelos | «Actualizar datos de Azure», bajo la paleta: los lee de Microsoft y enseña qué cambia antes de aplicarlo. Los diseños y su validación no cambian. Los servicios nuevos llegan con cada versión de la app. No está en la web desplegada en Azure. |
| Limpiar las líneas | «Líneas limpias», bajo el lienzo: van en ángulos rectos y rodean los iconos. Las que hayas trazado a mano no cambian. |
| Seleccionar varios | `Ctrl`+clic, o arrastra con `Ctrl` para dibujar un recuadro. En «Propiedades» puedes alinearlos, repartirlos e igualar su tamaño. |
| Alinear al mover | Al arrastrar, un elemento encaja con los que tiene cerca. «Cuadrícula» la muestra y ajusta a ella. Con `Alt` no se ajusta. |
| Modificar una línea | Selecciónala y arrastra sus extremos o los puntos pequeños para curvarla. Doble clic quita una curva. Si va en ángulos rectos, el punto mueve el tramo entero. |
| Cambiar el color de un contenedor | En «Propiedades», «Color del contenedor»: fondo y borde de cualquier contenedor. Puedes copiarlo a todos los de su tipo. |
| Dar formato al texto | En «Propiedades», para iconos, contenedores y líneas. Puedes copiarlo a todos los de su clase. |
| Anotar | Primer grupo de la paleta. Doble clic para escribir. La punta de un globo o flecha sigue al icono donde la sueltes. |
| Ordenar, copiar o eliminar | Botón derecho sobre el elemento: traer al frente, enviar al fondo, copiar, pegar y eliminar. |
| Arreglar varios gaps | «Ver los arreglos juntos», en «Validación»: enseña los cambios y su efecto en el veredicto antes de aplicarlos. Se deshacen de una vez. |
| Completar el diseño | «Rellenar datos», en «Validación»: reúne lo que las reglas necesitan y no has declarado. |
| Exigir o prohibir tráfico | «Requisitos», en la pestaña «Red», o los botones «Exigir…» de una traza. Lo prohibido se comprueba solo con la red: que falte un rol no aísla. |
| Hacer otra versión | «Guardar como». La original no cambia. |
| Ver qué ha cambiado | «Comparar», con otro diseño guardado, con lo último que guardaste o con un archivo. Marca en el lienzo lo añadido, lo cambiado y lo quitado, y dice cómo afecta a la validación. |
| No perder cambios | Se guarda un borrador a los pocos segundos. Si la aplicación se cierra, al volver a abrirla puedes recuperarlo. El proyecto solo cambia cuando pulsas «Guardar» o `Ctrl+S`. |
| Estimar la disponibilidad | Pestaña «Análisis»: el techo teórico de cada flujo según los SLA de Microsoft, comparado con tu objetivo. Si falta un dato, lo dice en lugar de dar una cifra. |
| Simular una caída | «Qué cae», en «Análisis»: un servicio, una zona o una región. Marca en el lienzo lo que cae y dice qué flujos se cortan y cuáles siguen. |
| Estimar el coste | «Estimar coste», en «Análisis»: precio de lista de Azure en euros al mes, por elemento. Pide las cantidades que no están en el diseño, como los GB, y dice qué parte queda sin incluir. |
| Registrar una decisión | «Nueva decisión», en «Propiedades»: contexto, alternativas, decisión y consecuencias. Con un elemento seleccionado, queda ligada a él. |
| Presentar el diseño | «Documento de diseño», en «Exportar»: diagrama, inventario, direcciones, flujos, requisitos, disponibilidad, coste, decisiones, riesgos y pendientes. En HTML, que se imprime a PDF, o en Markdown. |
| Exportar | Imagen PNG, código Bicep o Terraform, o archivo JSON del proyecto. |

`Ctrl+K` busca, `?` muestra todos los atajos y `Ctrl+S` guarda, desde cualquier parte. Atajos sobre el lienzo: `Ctrl+Z` deshace, `Ctrl+Y` rehace, `Ctrl+C` y `Ctrl+V` copian y pegan un elemento con su contenido, `Ctrl+D` duplica una anotación, `Supr` elimina, las flechas mueven y `Esc` cancela.

Al seleccionar un elemento, las líneas que no son suyas se atenúan.

Un trazo discontinuo en un servicio significa que falta un dato, y un dato sin declarar nunca cuenta como correcto.

### Capas

Las casillas bajo el lienzo muestran u ocultan relaciones. No cambian la validación.

| Casilla | Muestra |
|---|---|
| Tráfico | Conexiones de aplicación y llamadas de agentes a herramientas |
| Red | Peering, integración con VNet y private endpoints |
| DNS | Zonas privadas enlazadas a VNets y private endpoints |
| NSG y rutas | NSG y tablas de rutas asociados a cada subnet |
| Roles | Asignaciones RBAC |
| Logs | Envío de diagnósticos |
| Anotaciones | Notas y formas |

### Reglas

Las incluidas están en `src/ArchSimulator.Core/Rules` y su relación con las normas, en `rules/frameworks.yaml`. Las tuyas se escriben en la pestaña «Reglas»; hay un ejemplo en `rules/ejemplo-reglas-propias.yaml`.

## Exportar a Bicep o Terraform

En **Exportar** eliges el formato y descargas un ZIP con el proyecto. Bicep trae un módulo por resource group; Terraform usa el proveedor AzureRM, con un archivo por familia de servicios.

- **No se inventa nada.** Lo que Azure exige y el diagrama no tiene es un parámetro obligatorio, y las contraseñas nunca se escriben en un archivo.
- **`PENDIENTE.md` lista lo que falta:** datos por rellenar, elementos que no se generan y por qué, nombres que cambian y fallos del diseño, que el código reproduce tal cual.
- **Quedan fuera** Internet, la red on-premises, Entra ID, los management groups, los agentes de Foundry y los permisos internos de las bases de datos.

En la aplicación de Windows y en la web local también puedes comprobar el código:

| Comprobación | Necesita | Qué hace |
|---|---|---|
| Compilar | [Bicep](https://learn.microsoft.com/azure/azure-resource-manager/bicep/install) o [Terraform](https://developer.hashicorp.com/terraform/install) | Busca errores en el código. No usa tu cuenta de Azure. |
| Simular el despliegue | Lo anterior, [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) con `az login` hecho y un resource group que ya exista | Ejecuta `what-if` o `terraform plan` dentro de ese grupo. Antes ves la cuenta y la suscripción. |

La aplicación nunca despliega. Que compile no garantiza que Azure lo acepte: las cuotas, los nombres ocupados y los permisos solo se ven allí.

## Modelos de IA

Son opcionales. Se eligen en la pestaña «Asistente», que indica a quién se envían los datos.

| Modelo | Requisito |
|---|---|
| Claude | [Claude Code](https://code.claude.com/docs) instalado y autenticado con tu propia cuenta. Si tienes `ANTHROPIC_API_KEY` en el entorno, se factura a la API. |
| LM Studio | Servidor local en marcha. Para documentos largos, carga el modelo con 32 000 tokens de contexto o más. |
| Microsoft Foundry | Endpoint, nombre del despliegue y rol Cognitive Services User. En local usa tu sesión de Entra. |

ArchSimulator ejecuta tu Claude Code sin modificarlo y no lee ni guarda tus credenciales. Es para uso propio: no des servicio a otras personas con tu cuenta. Consulta las [condiciones de Anthropic](https://code.claude.com/docs/en/legal-and-compliance).

## Desplegar la web en Azure

La web desplegada solo ofrece Foundry como modelo.

`infra/main.bicep` crea Container Apps, Storage privado, registro de contenedores, logs, el registro en Entra sin secretos y su credencial federada. Aún no se ha desplegado nunca: revísalo con `what-if` antes.

1. Requisitos: permisos de Owner en el resource group, y permiso en Entra para crear aplicaciones y conceder consentimiento de administrador. Asignar un grupo requiere Entra ID P1.
2. Primer despliegue, sin imagen:
   `az deployment group create -g <rg> -f infra/main.bicep -p foundryEndpoint=<url> foundryDeployment=<nombre> allowedGroupId=<objectId>`
3. Construye la imagen: `az acr build -r <registryName> -t archsim:1 .`
4. Repite el despliegue añadiendo `image=<registro>.azurecr.io/archsim:1`.
5. Da el rol Cognitive Services User sobre Foundry al grupo (`foundryAuth=User`) o a la managed identity (`foundryAuth=ManagedIdentity`).

Con `User`, cada persona llama a Foundry con sus propios permisos. Hay una sola réplica porque los tokens de usuario se guardan en memoria.

## Estado

Se han probado la web local, la aplicación de Windows, Claude y LM Studio. En cada cambio, la CI compila con Bicep y Terraform las plantillas y un diseño con todo el catálogo. **No se han probado** la simulación del código contra una suscripción real, el despliegue en Azure, Foundry ni las versiones de iOS y Mac, que se activan con `-p:IncludeMobile=true`. La de Android se ha probado en un emulador con pantalla de tablet.

## Contribuir

Lee [CONTRIBUTING.md](CONTRIBUTING.md) y el [código de conducta](CODE_OF_CONDUCT.md). Para preguntas e ideas están las [Discussions](https://github.com/Cabodevel/AzArchSimulator/discussions). Las vulnerabilidades se comunican en privado, como indica [SECURITY.md](SECURITY.md).

## Licencia

[Sustainable Use License 1.0](LICENSE.md). En resumen:

- **Puedes** usarlo y modificarlo para ti o para el trabajo interno de tu empresa.
- **Puedes** compartir copias y variantes gratis y sin fines comerciales, con esta misma licencia, conservando los avisos de **Cabodevel** e indicando que lo has modificado.
- **No puedes** venderlo ni cobrar por distribuirlo.

[NOTICE.md](NOTICE.md) incluye un texto de atribución que puedes copiar y las licencias de terceros. Es código disponible, no «open source» según la definición de la OSI.

Proyecto personal, sin relación con Microsoft ni Anthropic.
