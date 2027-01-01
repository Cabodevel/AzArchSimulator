# ArchSimulator en tablets Android: plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Que la aplicación actual funcione también en Android, cómoda en tablet, sin servidor y compartiendo sus diagramas con el PC.

**Architecture:** Se reutiliza el proyecto MAUI y la interfaz Blazor compartida. `HostFeatures` declara lo que ofrece cada anfitrión y `HostEvents` lleva a la interfaz los avisos del sistema (Atrás y segundo plano). La lógica táctil vive en una clase pura que `ArchCanvas` consulta.

**Tech Stack:** .NET 10, MAUI 10.0.130 Blazor Hybrid, xUnit v3, Playwright, GitHub Actions.

**Spec:** `docs/superpowers/specs/2027-01-01-android-tablet-design.md`

## Global Constraints

- Es la misma aplicación: mismo repositorio, mismo proyecto `src/ArchSimulator` y mismas bibliotecas `Core`, `Ai` y `Shared`. No se crea ningún proyecto nuevo ni se copia código. En `Platforms/Android` solo va lo que depende del sistema.
- Sin servidor, IA, compilación ni simulación en Android. Generar y compartir Bicep y Terraform sí funciona.
- El ratón, el lápiz y el teclado se comportan igual que ahora en Windows y en la web.
- El formato JSON no cambia.
- Botones de al menos 44 px con puntero táctil.
- Textos en español, con el tono actual. El código sigue CSharpier (`dotnet csharpier check .`).
- Android mínimo: API 24. `ApplicationId`: `com.archsimulator.app`; no se cambia nunca.
- Al probar la web, `DataDir` apunta siempre a una carpeta de pruebas.
- Trabajar en la rama `android-tablet`. Commits con el correo noreply de Cabodevel.
- La clave de firma y sus contraseñas no entran en el repositorio ni en los registros.

## Review Focus

- Segundo dedo a mitad de un arrastre: el elemento vuelve a su sitio y Deshacer no gana un paso (tarea 2).
- Android cierra la app justo después de un cambio: el borrador ya está escrito (tarea 5).
- Girar la tablet o conectar un teclado: no se pierde el diseño abierto (tarea 5).
- Nombre de proyecto con tildes, barras o muy largo: se comparte con un nombre de archivo válido (tarea 4).
- Cancelar el menú «Compartir»: no aparece ningún error y el diseño sigue igual (tarea 4).

## Comprobaciones en cada tarea

Tras un único `dotnet restore tests/ArchSimulator.Tests` y `dotnet restore src/ArchSimulator -p:AndroidOnly=true`, lanzar a la vez, con configuraciones distintas para no compartir salida:

- `dotnet test tests/ArchSimulator.Tests -c Release --no-restore`
- `dotnet build src/ArchSimulator -p:AndroidOnly=true -c Debug --no-restore`
- `dotnet csharpier check .`

Compilar Android tarda cerca de un minuto en este equipo (58 s la primera vez). El emulador existente `MAUI_Emulator_API_36` es un teléfono; hace de tablet con `adb shell wm size 1600x2560` y `adb shell wm density 320` (800 x 1280 dp). Al acabar, `wm size reset` y `wm density reset`.

---

### Task 1: Android arranca y oculta lo que no ofrece

**Files:**
- Create: `src/ArchSimulator.Shared/HostFeatures.cs`, `src/ArchSimulator.Core/Abstractions/NoIacRunner.cs`, `tests/ArchSimulator.Tests/HostTests.cs`
- Modify: `src/ArchSimulator/ArchSimulator.csproj`, `src/ArchSimulator/MauiProgram.cs`, `src/ArchSimulator.Web.Client/Program.cs`, `src/ArchSimulator.Shared/Pages/Home.razor`, `Home.razor.cs`, `Panels/IacExport.razor`, `.github/workflows/ci.yml`

**Interfaces:**
- Produces: `public sealed record HostFeatures(bool Assistant = true, Func<string, string, byte[], Task>? Share = null)`; los argumentos de `Share` son nombre, tipo MIME y contenido.
- Produces: `public sealed class NoIacRunner : IIacRunner`. `ToolsAsync` devuelve `null`, que ya oculta «Comprobar el código en este equipo»; los demás métodos lanzan `UserFacingException`.
- Produces: `public static IReadOnlyList<(SidePanel, string)> Home.TabsFor(HostFeatures host)`.
- Produces: la propiedad de MSBuild `AndroidOnly=true`, que deja `net10.0-android` como único destino. `IncludeMobile` sigue igual.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
[Fact]
public async Task Sin_herramientas_no_se_ofrece_compilar() => Assert.Null(await new NoIacRunner().ToolsAsync());

[Fact]
public void Sin_asistente_no_hay_pestana()
{
    Assert.DoesNotContain(Home.TabsFor(new(Assistant: false)), t => t.Item1 == SidePanel.Assistant);
    Assert.Equal(6, Home.TabsFor(new()).Count);
}
```

- [ ] **Step 2: Ejecutarlas.** `dotnet test tests/ArchSimulator.Tests --filter HostTests`. Esperado: no compila porque faltan los tipos.
- [ ] **Step 3: Implementar.** `Home` usa `TabsFor` en las pestañas y en el buscador, y solo crea `AssistantPanel` si `Assistant` es verdadero. La web y Windows registran `new HostFeatures()`. En Android (`#if ANDROID`) se registran `new HostFeatures(Assistant: false)` y `NoIacRunner`, y no se registra nada de IA ni `LocalIacRunner`.
- [ ] **Step 4: Nota en «Exportar».** Cuando `Assistant` es falso, bajo el código generado: «En la tablet no se puede compilar ni simular el código, ni usar el asistente. Comparte el proyecto y ábrelo en el PC.»
- [ ] **Step 5: Job `android` en la CI.** `ubuntu-latest`, los mismos pasos fijados por hash que `windows`, `dotnet workload install maui-android` y `dotnet build src/ArchSimulator -p:AndroidOnly=true -c Release`.
- [ ] **Step 6: Comprobar.** Las tres comprobaciones pasan. En el emulador, la app abre, carga «Web zonal», valida y traza con el modo avión activado. Guardar, cerrar y reabrir conserva el proyecto.
- [ ] **Step 7: Commit:** `Arrancar en Android sin IA ni compilación`

### Task 2: Zoom con dos dedos sin estropear un arrastre

**Files:**
- Create: `src/ArchSimulator.Shared/Editor/TouchPoints.cs`, `tests/ArchSimulator.Tests/TouchTests.cs`
- Modify: `src/ArchSimulator.Shared/Canvas/ArchCanvas.Gestures.cs`, `ArchCanvas.razor.cs`, `Editor/EditorState.cs`

**Interfaces:**
- Produces: `public sealed class TouchPoints` con `int Count`, `void Down(long id, double x, double y)`, `void Up(long id)`, `void Clear()` y `Pinch? Move(long id, double x, double y)`.
- Produces: `public readonly record struct Pinch(double Factor, double X, double Y, double Dx, double Dy)`: cambio desde el movimiento anterior, con el centro actual en píxeles de pantalla. `Move` devuelve `null` si no hay exactamente dos dedos.
- Produces: `public void EditorState.Revert()`: restaura el último `Snapshot()`, lo quita de Deshacer, no añade nada a Rehacer y reevalúa.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
[Fact]
public void Separar_los_dedos_amplia_por_su_centro()
{
    var t = new TouchPoints();
    t.Down(1, 0, 0);
    Assert.Null(t.Move(1, 0, 0));
    t.Down(2, 100, 0);
    Assert.Equal(new Pinch(2, 100, 0, 50, 0), t.Move(2, 200, 0));
}

[Fact]
public void Dos_dedos_en_el_mismo_punto_no_dan_un_zoom_infinito()
{
    var t = new TouchPoints();
    t.Down(1, 5, 5);
    t.Down(2, 5, 5);
    Assert.True(double.IsFinite(t.Move(2, 50, 5)!.Value.Factor));
}

[Fact]
public void Revertir_devuelve_el_elemento_y_no_deja_rastro()
{
    var st = new EditorState();
    st.Open(Templates.All[0].Create());
    var id = st.Arch.Nodes[0].Id;
    var x = st.Arch.Nodes[0].X;
    st.Snapshot();
    st.Arch.Nodes[0].X += 300;
    st.Revert();
    Assert.Equal(x, st.Arch.Find(id)!.X);
    Assert.False(st.CanUndo);
    Assert.False(st.CanRedo);
}
```

- [ ] **Step 2: Ejecutarlas** con `--filter TouchTests`. Esperado: no compila.
- [ ] **Step 3: Implementar las dos clases.** Distancia mínima entre dedos para calcular el factor: 10 px.
- [ ] **Step 4: Conectar el lienzo.** Solo con `PointerType == "touch"`. Al bajar el segundo dedo: si `_snapped`, `State.Revert()`; después `Cancel`, y se vacían `_dragged`, `_moving` y `_carried`, que apuntan al diseño anterior. Cada `Pinch` desplaza `_tx` y `_ty` y llama a `ZoomAt`. Tras un gesto de dos dedos, el dedo que queda no hace nada hasta levantarlo. `pointercancel` también retira su dedo.
- [ ] **Step 5: Comprobar.** Las tres comprobaciones pasan. En Playwright con `hasTouch`, enviando eventos de puntero táctiles: ampliar cambia la escala; un arrastre interrumpido deja el elemento en su posición inicial. `tests/e2e/flow.js` sigue pasando con ratón.
- [ ] **Step 6: Commit:** `Ampliar con dos dedos`

### Task 3: Menú, selección múltiple y tiradores para el dedo

**Files:**
- Modify: `ArchCanvas.Gestures.cs`, `ArchCanvas.Menu.cs`, `ArchCanvas.razor`, `ArchCanvas.razor.cs`, `Editor/AnnotationDrag.cs`, `Editor/Geometry.cs`, `wwwroot/app.css`
- Test: `tests/ArchSimulator.Tests/TouchTests.cs`

**Interfaces:**
- Consumes: `TouchPoints.Count` (tarea 2).
- Produces: `public static double Geometry.Reach(string pointerType)`: 2,2 para `"touch"` y 1 para lo demás. Multiplica los radios de pulsación de puertos, extremos, curvas, conexiones y anotaciones, y el `unit` de `EdgeAt`. `AnnotationDrag.OnHandle` y `OnBody` reciben `double reach = 1`.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
[Theory]
[InlineData("touch", 2.2)]
[InlineData("mouse", 1)]
[InlineData("pen", 1)]
public void Solo_el_dedo_necesita_mas_sitio(string pointer, double reach) => Assert.Equal(reach, Geometry.Reach(pointer));

[Fact]
public void El_centro_de_un_icono_pequeno_se_puede_mover_con_el_dedo()
{
    var n = new Node { Service = "sqlDatabase", X = 0, Y = 0, W = 60, H = 60 };
    Assert.Equal(Edge.None, Geometry.EdgeAt(n, 30, 30, Geometry.Reach("touch")));
}
```

- [ ] **Step 2: Ejecutarlas** con `--filter TouchTests`. Esperado: no compila.
- [ ] **Step 3: Implementar `Reach`** y usarlo en `Down`, `HitHandle`, `HitLink` y `AnnotationDrag`.
- [ ] **Step 4: Pulsación larga.** 500 ms con un solo dedo y sin moverse 4 px abre el mismo menú que el botón derecho. Se usa un temporizador propio y se ignora el `contextmenu` que envía Android para ese mismo toque, de modo que el menú se abre una vez. Levantar el dedo no lo cierra. Con un servicio de la paleta elegido, la pulsación larga no hace nada.
- [ ] **Step 5: Botón «Elegir varios»** en `canvas-tools`, con `aria-pressed`. Mientras está activo, `Down` sigue la rama actual de `Ctrl`. Se desactiva al pulsarlo otra vez, al abrir otro diseño o con Escape. Con varios elegidos, el menú ofrece «Eliminar N elementos», como ahora.
- [ ] **Step 6: Tiradores visibles.** Con `@media (pointer: coarse)` crecen los puertos y los puntos de las conexiones. Los `kbd` se ocultan. Los textos «Haz clic» pasan a «Toca o haz clic».
- [ ] **Step 7: Comprobar.** Las tres comprobaciones y `flow.js` pasan. En el emulador: conectar dos elementos desde el puerto, redimensionar una VNet, elegir tres elementos y moverlos juntos, abrir el menú y editar una nota con doble toque.
- [ ] **Step 8: Commit:** `Editar con el dedo`

### Task 4: Compartir con el PC e importar

**Files:**
- Create: `src/ArchSimulator/Platforms/Android/FileSharer.cs`, `src/ArchSimulator.Shared/Editor/FileNames.cs`
- Modify: `src/ArchSimulator.Shared/wwwroot/arch.js`, `Home.razor`, `Home.razor.cs`, `Panels/IacExport.razor`, `Panels/ValidationPanel.razor`, `MauiProgram.cs`
- Test: `tests/ArchSimulator.Tests/HostTests.cs`

**Interfaces:**
- Consumes: `HostFeatures.Share` (tarea 1).
- Produces: `public static string FileNames.Safe(string name)`: solo letras, dígitos, punto, guion y guion bajo; lo demás pasa a `-`. Máximo 100 caracteres conservando la extensión.
- Produces: en `arch.js`, `export function shareWith(net)` y `download(name, type, data)` asíncrona. Con anfitrión registrado llama a `[JSInvokable] Task Home.ShareFile(string name, string type, byte[] data)`; sin él, descarga como ahora. `exportPng` la espera.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
[Theory]
[InlineData("Portal: pedidos/2027.json", "Portal--pedidos-2027.json")]
[InlineData("Diseño.png", "Diseño.png")]
public void El_nombre_del_archivo_es_valido(string name, string safe) => Assert.Equal(safe, FileNames.Safe(name));

[Fact]
public void Un_nombre_largo_conserva_la_extension()
{
    var safe = FileNames.Safe(new string('a', 300) + ".json");
    Assert.Equal(100, safe.Length);
    Assert.EndsWith(".json", safe);
}

[Fact]
public void Todas_las_plantillas_vuelven_iguales_de_un_archivo() =>
    Assert.All(Templates.All, t =>
    {
        var json = ArchJson.Serialize(t.Create());
        Assert.Equal(json, ArchJson.Serialize(ArchJson.Deserialize(json)));
    });
```

- [ ] **Step 2: Ejecutarlas** con `--filter HostTests`. Esperado: no compila.
- [ ] **Step 3: Implementar.** `FileSharer.ShareAsync(string name, string type, byte[] data)` vacía `CacheDirectory/compartir`, escribe ahí el archivo y abre `Share.Default.RequestAsync(new ShareFileRequest(...))`. Un `IOException` se convierte en `UserFacingException("No se ha podido preparar el archivo. Comprueba el espacio libre.")`. Cancelar no es un error.
- [ ] **Step 4: Textos.** Con `Share` asignado, los botones dicen «Compartir» en lugar de «Descargar», y los avisos, «Archivo listo para compartir.» Junto al JSON: «Envíalo al PC y ábrelo allí con Abrir > Desde un archivo.» En el documento HTML se omite la frase sobre imprimir desde el navegador.
- [ ] **Step 5: Importar.** `accept=".json,application/json"` en los dos selectores. Comprobar en el emulador que un JSON guardado en Descargas se puede elegir; si Android lo muestra desactivado, quitar `accept` solo cuando `Share` está asignado. `ArchJson` ya valida el contenido.
- [ ] **Step 6: Comprobar.** Las tres comprobaciones y `flow.js` pasan. En el emulador se comparten JSON, PNG a x4, documento, informe y ZIP. El JSON de la tablet se abre en la web local y el de la web, en la tablet. Cancelar no muestra ningún error.
- [ ] **Step 7: Commit:** `Compartir los archivos desde Android`

### Task 5: Pantalla de tablet y ciclo de vida

**Files:**
- Create: `src/ArchSimulator.Shared/HostEvents.cs`
- Modify: `wwwroot/app.css`, `wwwroot/arch.js`, `Home.razor`, `Home.razor.cs`, `src/ArchSimulator/App.xaml.cs`, `MainPage.xaml.cs`, `MauiProgram.cs`, `src/ArchSimulator.Web.Client/Program.cs`, `src/ArchSimulator/wwwroot/app.css`, `Platforms/Android/MainActivity.cs`
- Test: `tests/ArchSimulator.Tests/HostTests.cs`

**Interfaces:**
- Produces: `public sealed class HostEvents` con `Func<Task<bool>>? Back`, `Func<Task>? Pause`, `Task<bool> GoBackAsync()` (falso si nadie atiende) y `Task PauseAsync()`. `Home` los asigna al iniciarse y los quita en `Dispose`. Se registra en todos los anfitriones.

- [ ] **Step 1: Escribir las pruebas que fallan**

```csharp
[Fact]
public async Task Atras_solo_se_atiende_si_hay_algo_que_cerrar()
{
    var host = new HostEvents();
    Assert.False(await host.GoBackAsync());
    host.Back = () => Task.FromResult(true);
    Assert.True(await host.GoBackAsync());
}

[Fact]
public async Task Pausar_sin_interfaz_no_falla() => await new HostEvents().PauseAsync();
```

- [ ] **Step 2: Ejecutarlas** con `--filter HostTests`. Esperado: no compila.
- [ ] **Step 3: Ciclo de vida.** `Home` asigna `Pause` a `_drafts.FlushAsync`. `App` lo llama en `Window.Stopped`. `MainActivity` añade `Keyboard`, `KeyboardHidden` y `Navigation` a `ConfigurationChanges`.
- [ ] **Step 4: Botón Atrás.** Cierra lo primero que esté abierto, en este orden: diálogo, menú o selector del lienzo, panel superpuesto, traza. Si no hay nada, la app pasa a segundo plano sin destruirse. Verificar que `OnBackButtonPressed` llega con el gesto de Atrás de Android 16; si no llega, usar un `OnBackPressedCallback` en `MainActivity`.
- [ ] **Step 5: Paneles.** A 900 px o menos, la paleta y el panel empiezan cerrados y abrir uno cierra el otro. Cada uno lleva un botón «Cerrar» visible. Elegir un servicio cierra la paleta para poder colocarlo. Por encima de 900 px todo sigue igual.
- [ ] **Step 6: Barra.** Con `pointer: coarse`, los botones miden al menos 44 px. A 1300 px o menos, Nueva, Abrir, Guardar como y Comparar pasan a un menú «Más»; Guardar, Exportar, Deshacer, Rehacer, Trazar y el veredicto quedan siempre visibles, sin desplazamiento lateral a 800 px. Se respetan las zonas seguras y el teclado en pantalla no tapa el campo activo. `flow.js` abre «Más» cuando haga falta.
- [ ] **Step 7: Comprobar.** Las tres comprobaciones y `flow.js` pasan. Capturas a 1280 x 800 y 800 x 1280 en el emulador. Mover un elemento, pulsar Inicio y ejecutar antes de dos segundos `adb shell am force-stop com.archsimulator.app`: al reabrir ofrece recuperar el cambio. Girar la pantalla conserva el diseño y lo que esté abierto.
- [ ] **Step 8: Commit:** `Adaptar la interfaz a tablets`

### Task 6: APK firmado y documentación

**Files:**
- Create: `scripts/Publish-Android.ps1`
- Modify: `.github/workflows/release.yml`, `README.md`, `CONTRIBUTING.md`, `docs/diseno.md`, `.gitignore`

**Interfaces:**
- Consumes: `AndroidOnly` (tarea 1).
- Produces: `Publish-Android.ps1 -Version 1.7.0`, que deja `artifacts/android/ArchSimulator-v1.7.0-android.apk`. `ApplicationVersion` = mayor * 10000 + menor * 100 + parche.

- [ ] **Step 1: Script.** Lee `ANDROID_KEYSTORE`, `ANDROID_KEY_ALIAS` y `ANDROID_KEY_PASSWORD` del entorno y pasa las contraseñas como `env:ANDROID_KEY_PASSWORD`, no por la línea de órdenes. Publica en Release con `AndroidPackageFormat=apk`. Sin clave, termina con un error claro. Falla si la versión no tiene tres números o si el menor o el parche pasan de 99. `.gitignore` excluye `*.keystore` y `*.jks`.
- [ ] **Step 2: La clave, a cargo del usuario.** Darle la orden de `keytool` para crearla fuera del repositorio y los tres secretos que debe añadir en GitHub (el archivo, en Base64). Avisar de que guarde una copia: sin ella no se pueden actualizar las instalaciones.
- [ ] **Step 3: Release.** Un job `android` en paralelo con `windows` genera el APK y lo pasa como artefacto. La creación del borrador se mueve a un job final que depende de ambos, y `SHA256SUMS.txt` incluye los dos archivos. Solo ese job tiene `contents: write`. El APK lleva las licencias de terceros.
- [ ] **Step 4: Documentación.** README: cómo instalar el APK, qué no incluye la tablet, cómo pasar diagramas al PC y los gestos. Corregir la frase sobre las versiones móviles no probadas y las menciones al servidor para móvil en `docs/diseno.md`.
- [ ] **Step 5: Comprobar.** `apksigner verify --print-certs` valida el APK. Se instala en el emulador en Release, arranca, y todo lo de las tareas 1 a 5 sigue funcionando: el recorte de código de Release puede romper lo que en Debug funciona. Instalar encima una versión superior conserva los proyectos.
- [ ] **Step 6: Commit:** `Publicar el APK de Android`
- [ ] **Step 7: Prueba del usuario** en su tablet real antes de publicar la versión.
