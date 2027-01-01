> **Cambios respecto a este plan durante la implementación**
> - Lienzo: componente SVG propio en lugar de Z.Blazor.Diagrams, que no admite contenedores anidados con tamaño propio ni sacar nodos arrastrando.
> - Colocación automática en C# en lugar de elkjs.
> - El proyecto MAUI se llama `src/ArchSimulator`, no `.App`.
> - La interfaz se prueba con Playwright en web y Windows; no hay tests de bUnit.
> - Exportar a Bicep y Terraform se añadió en la versión 1.1.0.

# ArchSimulator: simulador y validador de arquitecturas Azure

## Context

Hoy una arquitectura Azure se dibuja en Visio o draw.io, donde nada comprueba si las redes conectan, si la identidad funciona o si faltan piezas para producción. El objetivo es un "Packet Tracer para Azure": colocar servicios, conectarlos, validar el diseño, trazar tráfico y obtener los gaps enterprise. Una IA debe poder proponer, crear y revisar arquitecturas, también a partir de un documento.

**Decidido por ti**
- **.NET MAUI Blazor Hybrid.** Se entregan Windows, Android (tablets) y web; iOS y Mac quedan preparados.
- Local primero; la versión web se despliega después en Azure.
- Validación más trazado de tráfico salto a salto. La simulación de caídas queda fuera.
- Criterios: WAF + Landing Zones, seguridad de agentes IA, marcos regulatorios y reglas propias.
- IA: suscripción de Claude, LM Studio y Foundry con MI u OBO.

**Decidido por mí (corrígeme si no encaja)**
- Marcos regulatorios: ISO 27001, ENS, NIS2 y DORA.
- .NET 10 (LTS), compilado con el SDK 11 que ya tienes, donde están instaladas las cargas de MAUI.
- Interfaz y reglas en español; nombres de servicios en inglés.
- Documentos: DOCX, PDF con texto, Markdown y TXT. Las imágenes incrustadas no se interpretan y la app lo avisa.
- Fuera de alcance: iOS, un diseño para teléfonos, leer una suscripción real, costes y coedición en tiempo real.

## Enfoque

**Un motor determinista decide; la IA propone y explica.** El motor calcula conexiones, trazas y gaps con reglas probadas, así que el resultado es repetible y funciona sin IA. Las observaciones de la IA aparecen aparte, marcadas como opinión, y no cambian el veredicto.

**Una sola interfaz y un solo motor para todas las plataformas.** Se parte de la plantilla oficial `maui-blazor-web` con interactividad WebAssembly:

```
src/ArchSimulator.Core         C# puro, sin E/S: modelo, catálogo, reglas, trazador
src/ArchSimulator.Ai           proveedores IA, propuestas, importación de documentos
src/ArchSimulator.Shared       Razor Class Library: toda la interfaz
src/ArchSimulator.App          MAUI Hybrid (Windows y Android; iOS/Mac después)
src/ArchSimulator.Web          servidor ASP.NET Core: API de IA, proyectos, auth
src/ArchSimulator.Web.Client   Blazor WebAssembly
rules/                         YAML: mapeos regulatorios y reglas propias
infra/                         Bicep de la propia app (fase 7)
tests/
```

- El motor corre dentro del cliente en ambos casos: validación instantánea, sin ida y vuelta al servidor.
- Lo que cambia por plataforma va tras interfaces: `IProjectStore`, `IAiGateway`, `IFilePicker`. Windows llama a la IA directamente; la web, a través de su servidor. Android funciona sin servidor: `HostFeatures` declara que no hay IA y `NoIacRunner` que no se puede compilar; los archivos se entregan con el menú «Compartir».

## Diseño

### Lienzo (`Shared/Canvas`)
- `Z.Blazor.Diagrams` 3.x: es Blazor nativo y se mantiene. Falta confirmar los contenedores anidados (VNet > subnet > recurso) y la fluidez con unos 150 nodos; se prueba en la fase 1. Si no cumple, se hace un componente SVG propio detrás de la misma interfaz.
- Colocación automática con `elkjs` como recurso estático compartido.
- Eventos de puntero y paneles plegables, para no rehacer la interfaz en táctil.
- **Líneas limpias** (`Shared/Editor/LinkRouter`): opción de cada diagrama. A* sobre una rejilla que pasa por el centro de los iconos y por los pasillos entre ellos. Los iconos son obstáculos; girar, cruzar o compartir camino con otra línea tiene un coste. El cálculo se hace por tandas de 30 ms, así que un diagrama grande no bloquea el editor; mientras tanto se dibujan ángulos rectos simples.
- **Alinear** (`Shared/Editor/Alignment`): los iconos se alinean por el centro del dibujo, para que cuadren aunque midan distinto, y los contenedores por sus bordes. Al arrastrar, coincidir con otro elemento tiene prioridad sobre la cuadrícula.
- **Cambiar el tamaño** (`Geometry.EdgeAt`, `Geometry.Resize`): desde cualquier borde o esquina del elemento seleccionado. El borde opuesto no se mueve y el contenido de un contenedor tampoco. Hay que seleccionarlo antes: así, mover una subnet no cambia el tamaño de su VNet por error.
- **Borradores** (`Shared/Editor/DraftKeeper`): los cambios sin guardar se escriben aparte, con el id de su proyecto, dos segundos después del último cambio. Nunca pisan el proyecto. Se borran al guardar, al deshacerlo todo o al pasar a otro diseño.

### Modelo y catálogo (`Core/Model`, `Core/Catalog`)
- `Architecture`: metadatos (criticidad, RTO/RPO, clasificación de datos, regiones), nodos, contención y conexiones. Formato JSON versionado.
- Contención real: tenant > management group > suscripción > resource group; y región > VNet > subnet. Un recurso puede estar en un RG y en una subnet a la vez.
- Las conexiones tienen tipo: tráfico (protocolo, puerto, autenticación), peering, integración VNet, private endpoint, enlace DNS, asignación RBAC, diagnóstico y llamada de agente/herramienta.
- Cada servicio se declara una sola vez (propiedades, puertos, subnet exigida, private DNS zone, roles, SLA). De ahí salen el formulario, la validación y el esquema para la IA.
- Los planes y tamaños que no son una lista cerrada llevan sugerencias (`PropDef.Suggestions`), que no obligan: se admite cualquier valor.
- `RoleCatalog` ofrece los roles según el destino de la asignación: acceso a los datos, gestión del servicio y generales. Solo sugiere. Las reglas y el trazador siguen usando `DataRoles`, así que ampliar la lista no cambia un veredicto.
- `RegionCatalog` tiene las regiones públicas de Azure, leídas de Microsoft Learn. Solo sugiere: un código que no esté en la lista se admite con una nota.
- **Región de un recurso** (`ArchIndex.RegionOf`), por orden: la suya, la del contenedor más cercano que la declare, la de su resource group y la de la arquitectura. Lo que hay dentro de una VNet o de una cuenta de Foundry está en la región de esta, aunque sea de otro grupo. Validación, coste, caídas, informes y exportación leen ese único dato.
- `ModelCatalog` tiene los modelos de Foundry por versión, tipo de despliegue y región, leídos de Microsoft Learn. `FoundryAdvisor` avisa si un modelo no figura en la región de su cuenta y ordena las alternativas: primero las que no sacan los datos de su zona, después las regiones que ya usa el diseño y las globales al final. **Son avisos, no reglas**, porque estos datos caducan en semanas. Lo que no está en la lista se dice que no se conoce, nunca que no existe.
- Unos 60 servicios iniciales:
  - **Red:** VNet, subnet, NSG, UDR, Firewall, App Gateway/WAF, Front Door, Bastion, VPN/ExpressRoute, NAT, Private DNS, DNS Resolver, DDoS.
  - **Cómputo:** VM/VMSS, AKS, App Service, Functions, Container Apps, ACR.
  - **Datos e integración:** SQL, PostgreSQL, Cosmos DB, Storage, Redis, APIM, Service Bus, Event Grid, Event Hubs.
  - **IA:** cuenta, proyecto y modelo de Foundry, Agent Service, AI Search, Content Safety, servidor MCP, AI gateway.
  - **Identidad y operación:** Entra ID, managed identity, Key Vault, Monitor, Log Analytics, App Insights, Defender, Sentinel, Policy, Backup.
- Iconos oficiales de Azure, descargados con un script. Su licencia los limita a diagramas, formación y documentación: no se usan como marca de la app.

### Validación (`Core/Rules`)
- Cada regla devuelve **cumple, falla, desconocido o no aplica**. Un dato sin declarar es "desconocido", nunca "cumple".
- Cada hallazgo incluye severidad, pilar, elementos afectados, motivo, remediación, enlace a Microsoft Learn y controles regulatorios. Cuando el arreglo es inequívoco hay botón "Aplicar".
- Unas 80 reglas iniciales:
  - **Red:** CIDR solapados, tamaño y nombre de subnets reservadas, delegaciones, peering no transitivo, private endpoint sin zona DNS enlazada, salida a Internet sin control, puertos de gestión expuestos.
  - **Fiabilidad y seguridad:** zonas y SKU, backup y DR frente a RTO/RPO, secretos en lugar de MI, acceso público en PaaS, RBAC excesivo, WAF ausente.
  - **Plataforma:** hub-spoke, separación de suscripciones, Policy, logs centralizados, Defender.
  - **Agentes IA:** identidad propia del agente, MCP sin autenticación, herramientas con privilegios excesivos, RAG sin filtrado por permisos, falta de content safety, límites de tokens, evaluación, trazas o aprobación humana.
- Veredicto: "No apta" con cualquier fallo crítico; "Incompleta" si hay desconocidos críticos; en otro caso, puntuación por pilar.
- Las excepciones exigen justificación, responsable y caducidad, y constan en el informe (Markdown y HTML imprimible).
- `Core/Rules/Guidance` ordena lo que dicen las reglas, sin decidir nada: los tres grupos de gaps que más acercan a "Apta" (si una traza falla, primero el fallo de red que la causa), los datos sin declarar que se pueden rellenar y el efecto de un cambio en el veredicto y las puntuaciones.
- **El arreglo conjunto solo incluye fallos.** "Declarar que cumple" afirma un hecho, así que se decide uno a uno. Se ve antes como propuesta, con los gaps que cerraría y los que abriría.
- Las reglas propias son YAML con condiciones declarativas (nombre, región permitida, SKU vetado, conexión obligatoria). No ejecutan código.

### Red por servicio y plan (`Core/Catalog/NetworkProfiles.cs`)
Una tabla dice qué modos de red admite cada servicio (dentro de una subnet, integración con VNet o private endpoint), en qué planes y qué exige a la subnet: delegación, tamaño y con quién se comparte. Cada fila enlaza su página de Microsoft Learn.

- `NetworkSupport.Resolve` responde **admitido, no admitido o sin declarar**. Es la única fuente: la usan las reglas, el trazador, la exportación, las recomendaciones y el catálogo de la IA.
- Lo que Learn no limita no se restringe. Un plan que falta o no se reconoce es "sin declarar".
- `Core/Network/NetworkValidator` ordena por conexión lo que ya dicen las reglas y el trazador. No decide nada por su cuenta.
- `Core/Proposals/NetworkAdvisor` compara cada servicio con el patrón recomendado y prepara lo que falta como propuesta revisable. Nunca cambia el plan, porque cambia el coste, ni cierra un acceso público del que dependa tráfico que hoy funciona.
- **Reglas** (`Core/Net/RuleSheet`): se guardan como texto, una por línea, y el editor solo cambia las líneas que toca; notas y errores se conservan. Un NSG se ordena por prioridad, y mover una regla intercambia dos prioridades. En un firewall se miran antes las de red.
- **Orígenes y destinos** (`Core/Network/RuleNames`): un elemento del diagrama se guarda por su identificador y se enseña por su nombre. Al exportar pasa a ser su prefijo o su IP; sin IP declarada se usa el rango de su subnet y se dice. Lo que no se puede traducir no se genera: Azure lo rechazaría.
- **Reglas a partir del diagrama** (`Core/Proposals/RuleAdvisor`): traza lo dibujado y lo exigido como si el resto estuviera cerrado, y añade los permisos que faltan. Cada salto que corta un NSG o un firewall lleva la regla que lo abriría (`Hop.Needs`). No borra ni reordena nada, y una denegación propia manda.
- **Antes de cerrar un NSG** conserva la entrada que Azure necesita (`Core/Catalog/InboundNeeds`, con sus enlaces a Learn). Si no se sabe qué necesita un servicio, no se cierra y se explica. La salida no se toca.
- **Un Load Balancer o un gateway conserva la dirección del cliente**, así que la regla abre a quien envía, no al balanceador.
- **Al conectar o colocar** (`Core/Proposals/ConnectAdvisor`) se completa solo lo que tiene una única respuesta: la zona DNS de un endpoint con su registro y su enlace, el rango libre de una VNet o subnet nueva y la delegación de una subnet vacía. `Obvious` es esa frontera. Lo que cuesta dinero, cierra accesos o admite varias opciones se ofrece como pista.
- **No se cambia ningún valor ya declarado**, no se mueve nada de lo dibujado y todo entra en el mismo paso de deshacer.
- **Preparar la red** (`Core/Proposals/NetworkPlanner`) encadena esos mismos pasos sobre una copia y devuelve la diferencia como una sola propuesta. Crea la VNet si no hay, da subnet a lo suelto y cierra el acceso público al final, solo si ninguna conexión empeora. El botón y el asistente usan el mismo motor. Aplicarlo dos veces no añade nada, y lo que no se puede deducir queda como pregunta.
- **Varias regiones.** `NetworkPlanner` crea una VNet por cada región con servicios que necesitan una subnet, no por cada región dibujada, porque Azure exige que estén en la misma. Un private endpoint va a la VNet de quien llama, aunque el servicio esté en otra región: por eso Foundry sin agentes en red no crea ninguna. Dos VNets se conectan si algo dibujado pasa de una a otra, y las zonas DNS se enlazan también a la VNet que las consulta. El NSG, la tabla de rutas y el NAT Gateway se crean en la región de su VNet.
- Fuera de alcance: App Service Environment como recurso propio y los entornos de Container Apps "solo consumo".

### Trazador (`Core/Trace`)
Eliges origen, destino, protocolo y puerto. Para cada salto muestra la regla que decidió, y el lienzo anima el recorrido hasta el punto de fallo:

`DNS -> ruta efectiva -> NSG de salida -> peering/firewall/gateway -> NSG de entrada -> private endpoint o firewall del PaaS -> TLS/protocolo -> identidad y rol -> retorno`

- Rutas: prefijo más largo y, en empate, UDR > BGP > sistema, con las excepciones documentadas de peering y service endpoints.
- Private endpoints: respeta la ruta /32 y las network policies, causa habitual de que el tráfico evite el firewall.
- Si falta un dato, la traza termina en "indeterminado" e indica cuál.

### Líneas de ángulos rectos (`LinkPath.Slide`)
- El punto de un tramo mueve el tramo entero y los vecinos se estiran. Nunca se añade un pico.
- Si el tramo queda alineado con el de al lado o con el centro del icono, el ángulo desaparece.
- Al mover o redimensionar un icono, el tramo que sale de él lo acompaña (`LinkPath.Follow`) y el resto se queda donde lo pusiste. Al soltar se quitan los tramos que vuelven sobre sí mismos (`LinkPath.Tidy`).
- Las formas «Recta» y «Curva» se siguen doblando por el punto que se arrastra.

### Buscador (`Shared/Editor/Finder`)
- Reúne el diagrama, el catálogo y las acciones. El grupo con la mejor coincidencia va primero, para que Intro elija lo más parecido.
- Solo ofrece las acciones que se pueden hacer en ese momento. Llaman a lo mismo que los botones.
- `Reveal` selecciona un elemento, muestra su capa y lo lleva a la vista. Lo usan también los botones «Ver en el diagrama».

### Comparar versiones (`ArchDiff`)
- Los elementos se emparejan por id, que «Guardar como» conserva. El mismo id con otro servicio es otro elemento.
- Lo que solo cambia el dibujo (sitio, tamaño, formato, trazado y anotaciones) va aparte: no cambia la arquitectura.
- Usa la vista previa de solo lectura de las propuestas. `Merged` es el diseño de después con lo quitado añadido: solo sirve para dibujar y nunca se valida ni se guarda.
- Cada versión se valida por separado, con las mismas reglas y la misma fecha.

### Decisiones y documento de diseño (`Core/Reports`)
`Architecture.Decisions` guarda las decisiones en el formato habitual de ADR. `DesignDocument` reúne el diseño en diez secciones y lo escribe en HTML autónomo o en Markdown con su imagen.

- **Una sola estructura y dos salidas.** Los datos salen del mismo informe que ve la pantalla: el documento no puede contradecir el veredicto.
- **Lo que falta se dice.** Una sección vacía explica qué dato no se ha declarado; ni se rellena ni se oculta.
- **Nada se ejecuta.** El texto se escapa, solo se enlazan direcciones `http` y `https`, y la página lleva una CSP sin código.
- Al borrar un elemento, sus decisiones se conservan: siguen explicando el diseño.

### Disponibilidad y caídas (`Core/Availability`)
- `SlaCatalog` recoge las cifras del documento oficial de SLA, con su edición. Lo que el documento no dice queda «sin dato». Al salir una edición nueva se revisan ahí.
- La cifra es por flujo, no por diseño: el producto de los SLA de los servicios por los que pasa la traza. Si falta alguna, no se da resultado.
- Se presenta como techo teórico. Microsoft desaconseja usar el SLA compuesto como previsión, porque supone fallos independientes.
- `OutageReport` decide qué cae según lo declarado: `zoneRedundant`, zonas, instancias, redundancia del almacenamiento y región. Solo un proxy o un balanceador con otro destino equivalente sustituye a un flujo que cae.
- No añade reglas: el veredicto de los diseños existentes no cambia.

### Coste mensual (`Core/Cost`, `Ai/Prices`)
- La fuente es la [lista pública de precios de Azure](https://learn.microsoft.com/rest/api/cost-management/retail-prices/azure-retail-prices), sin autenticación. Se consulta al pulsar «Estimar coste», desde el servidor o la app de Windows, nunca desde el navegador.
- `ICostEstimator` recibe consultas (servicio, región y tamaño de máquina), no la arquitectura: el diseño no puede salir por ahí. El servidor vuelve a comprobar cada consulta.
- `CostCatalog` relaciona el catálogo con los medidores. En SQL, la licencia es un medidor aparte del cómputo.
- La API admite unas diez consultas por minuto. Se agrupan por región y cada respuesta se guarda un día en disco. Sin conexión se usan los precios guardados, con su fecha.
- Lo que no se sabe no suma y se dice: dato sin declarar, cantidad sin indicar, servicio aún sin estimar o dos medidores que encajan con precios distintos.
- Las cantidades se guardan en `Node.Usage`, aparte de las propiedades: no describen el diseño ni cambian el veredicto.

### Actualizar datos de Azure (`Core/Catalog/CatalogData`, `Ai/Updates`)
- Los roles, las regiones y los modelos de Foundry salen de las páginas de Learn, los planes de la lista pública de precios y los iconos del ZIP oficial. No hace falta iniciar sesión.
- **Actualizar nunca cambia un veredicto.** Los datos nuevos solo sirven para sugerir, dibujar y exportar; ninguna regla los lee. Por eso los roles de datos conservan en las listas el nombre que conocen las reglas, y al exportar sale el actual.
- Un rol nuevo se asigna a un servicio por el proveedor de sus permisos. Si toca varios, no se adivina: se puede escribir a mano.
- Los planes solo se añaden: que uno falte en los precios de una región no quiere decir que ya no exista. Los tamaños de máquina son los de la región principal.
- Buscar no aplica nada. Cada fuente falla por separado y conserva lo anterior, y una respuesta sospechosa, como una con menos de 300 roles, se rechaza.
- Solo se conecta por HTTPS a tres sitios fijos de Microsoft, sin seguir redirecciones, con topes de tamaño. Los SVG se muestran como imagen, donde no ejecutan código. Del diseño solo sale el código de región.
- Lo descargado va con la huella de los datos de la app. Una versión que traiga otros lo descarta.
- Solo existe en Windows y en la web local (`ICatalogUpdater.LoadAsync` devuelve nulo en Azure).

### Requisitos de tráfico
`Architecture.Requirements` dice qué debe llegar y qué no, esté o no dibujada la conexión. Los comprueban dos reglas críticas, `REQ-001` y `REQ-002`, con `TraceEngine.Check`. Sin requisitos no aplican: un diseño anterior mantiene su veredicto.

- **Lo exigido** necesita un camino que funcione, con identidad. **Lo prohibido** exige descartarlos todos: conexión directa, proxies dibujados y dirección de cada private endpoint, en todos los puertos del servicio.
- **Lo prohibido se evalúa solo con la red.** No aíslan la falta de un rol, un DNS sin configurar ni que nadie escuche en el puerto.
- **Un fallo no siempre es aislamiento.** `Hop.Uncertain` marca los defectos del diseño (una VM sin subnet) y las suposiciones (una NVA de reglas desconocidas): el requisito queda "sin declarar".
- `AllowProxy` admite que llegue por un proxy, para exigir que Front Door sea la única entrada.

### IA (`ArchSimulator.Ai`)
Todos los proveedores implementan `IChatClient` de `Microsoft.Extensions.AI`. No hace falta Agent Framework: son llamadas con salida estructurada, no agentes autónomos.

| Proveedor | Conexión | Windows | Web local | Web en Azure |
|---|---|---|---|---|
| Claude | Proceso `claude -p` con tu sesión: `--json-schema`, `--tools ""`, `--safe-mode`, `--strict-mcp-config` | Sí | Sí | No |
| LM Studio | Cliente OpenAI contra `http://localhost:1234/v1` | Sí | Sí | No |
| Foundry | Cliente OpenAI contra `/openai/v1/`, scope `https://ai.azure.com/.default` | Tu login de Entra | Tu login de Entra | MI u OBO |

MI no existe en un escritorio. En Windows la app usa directamente tu token de usuario: el mismo efecto que OBO, con tus permisos.

- **La IA devuelve operaciones** (añadir, conectar, configurar), no el diagrama completo. El código las valida, ejecuta el motor y devuelve los errores al modelo, con un máximo de dos rondas.
- El código, no el modelo, asigna los CIDR y coloca los elementos.
- Verás un diff y nada se aplica sin tu aprobación. Se puede deshacer.
- Generación en dos pasos, topología y luego propiedades, para que quepa en modelos locales.
- Acciones: proponer desde requisitos, modificar por chat, explicar un gap y revisar el diseño.

### Importar documentos
`DocumentFormat.OpenXml` y `PdfPig` extraen el texto -> hechos con cita del fragmento -> preguntas y supuestos -> propuesta como diff. Lo que el documento no diga queda "desconocido" y aparece como gap. El documento se trata como datos no confiables: el modelo no tiene herramientas y su salida solo puede ser una propuesta.

### Seguridad de la app
- La web local escucha solo en `127.0.0.1` y comprueba `Host` y `Origin`, para que otra web no pueda gastar tu suscripción.
- A `claude` se le pasan argumentos como lista y el texto por stdin, sin shell.
- La interfaz indica qué proveedor recibirá los datos antes de enviar un documento. La app no registra tokens.
- El modo Azure no registra Claude ni LM Studio y exige login de Entra.

## Fases (cada una deja algo utilizable en Windows y web)

1. **Base y pruebas de riesgo.** `git init`, guardar este diseño en `docs/`, crear la solución y arrancarla en ambas plataformas. Pruebas cortas: contenedores anidados en el lienzo, y salida estructurada con Claude Pro y `qwen4-35b-a3b`.
2. **Lienzo.** Modelo, catálogo, paleta, propiedades, deshacer, guardado y cuatro plantillas: hub-spoke, web zonal con PaaS privado, agente IA con RAG y agente con Foundry en otra región.
3. **Validación.** Motor, 80 reglas, panel de gaps, excepciones e informe.
4. **Trazador** con animación en el lienzo.
5. **IA.** Tres proveedores, chat, diff y revisión.
6. **Documentos, marcos regulatorios y reglas propias.**
7. **Entrega.** Ejecutable de Windows autocontenido. Web en Container Apps con login de Entra, proyectos en Blob Storage aislados por usuario y Foundry con MI u OBO (`Microsoft.Identity.Web`, managed identity como credencial federada, sin secretos). Se entrega el Bicep; desplegar requiere tu visto bueno.

Archivos que fijan el resto: `Core/Model/Architecture.cs`, `Core/Catalog/ServiceDefinition.cs`, `Core/Rules/IRule.cs`, `Core/Trace/TraceEngine.cs` y `Ai/IAiGateway.cs`.

## Limitaciones y riesgos

- **No garantiza que un despliegue sea enterprise grade.** Valida el diseño declarado contra reglas conocidas; no ve la configuración real, la operación ni las cuotas.
- **Lienzo en Blazor.** Es el mayor riesgo técnico: el ecosistema de diagramas es más limitado que en JavaScript. Por eso se prueba antes que nada.
- **Suscripción de Claude.** Anthropic prohíbe dar servicio a terceros con credenciales de un plan. Su documentación no trata expresamente una app personal que solo usas tú, aunque su ayuda indica que `claude -p` consume los límites del plan. Si repartes la app, cada persona debe usar su propio Claude Code o una API key. Con Pro, los documentos largos pueden agotar el límite.
- **Marcos regulatorios.** El mapeo es orientativo y no sustituye una auditoría.
- **Azure cambia.** Cada regla guarda su fuente y fecha de revisión, y se contrasta con Microsoft Learn al escribirla.

## Verificación

- **Motor (xUnit):** cada regla con casos de cumple, falla y desconocido. El trazador se prueba con tablas de casos: peering no transitivo, /32 frente a UDR, NSG por prioridad, DNS sin enlazar.
- **Referencia:** las plantillas no tienen fallos críticos; variantes rotas a propósito producen exactamente los gaps esperados.
- **Interfaz (bUnit y Playwright):** crear un hub-spoke, romper el DNS de un private endpoint, ver el gap y la traza fallida, aplicar el arreglo y ver ambos en verde. Mismo recorrido en web y en la app de Windows, conectando Playwright a su WebView2. Un proyecto guardado en una debe abrirse en la otra.
- **IA:** tests con proveedor simulado y prueba real con Claude y LM Studio usando el mismo documento de ejemplo; se compara con los servicios esperados y se comprueba que cada hecho tiene cita. Incluye un documento con instrucciones maliciosas.
- **Foundry:** necesito tu endpoint y el nombre del despliegue, con el rol Cognitive Services User. Hasta entonces se prueba simulado y constará como no verificado.
- **MI y OBO:** solo se verifican de verdad con un despliegue en Azure; dos usuarios con permisos distintos deben obtener resultados distintos con OBO.
