using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Reports;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Canvas;
using ArchSimulator.Shared.Editor;
using ArchSimulator.Shared.Panels;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace ArchSimulator.Shared.Pages;

public sealed partial class Home
{
    private const long MaxImportBytes = 10_000_000;

    private static readonly (SidePanel, string)[] Tabs =
    [
        (SidePanel.Properties, "Propiedades"),
        (SidePanel.Validation, "Validación"),
        (SidePanel.Network, "Red"),
        (SidePanel.Analysis, "Análisis"),
        (SidePanel.Assistant, "Asistente"),
        (SidePanel.Rules, "Reglas"),
    ];

    public static IReadOnlyList<(SidePanel, string)> TabsFor(HostFeatures host) => host.Assistant ? Tabs : [.. Tabs.Where(t => t.Item1 != SidePanel.Assistant)];

    private readonly EditorState State = new();
    private IReadOnlyList<ProjectInfo> _projects = [];
    private ElementReference _open,
        _recover;
    private IReadOnlyList<ProjectInfo> _unsaved = [];
    private DraftKeeper _drafts = default!;
    private DotNetObjectReference<Home>? _self;
    private bool _work,
        _guarded,
        _ask;
    private IJSObjectReference? _mod;
    private bool _palette = true,
        _side = true;
    private string? _message,
        _confirm;

    protected override async Task OnInitializedAsync()
    {
        State.Changed += Refresh;
        Events.Back = GoBack;
        Events.Pause = KeepDraft;
        _drafts = new(Store, State, TimeSpan.FromSeconds(2));
        _drafts.Changed += Refresh;
        await Guard(async () => State.SetCustomRules(CustomRules.Parse(await Store.LoadRulesAsync()).Rules));
        await Guard(async () =>
        {
            if (await Updater.LoadAsync() is not { } data)
                return;
            _updatable = true;
            State.SetCatalog(data);
        });
        await Guard(LoadLists);
        _ask = _unsaved.Count > 0;
        // El primer dibujo puede haber ocurrido durante la espera.
        await AskRecover();
    }

    private async Task LoadLists()
    {
        _projects = await Store.ListAsync();
        // El del diseño abierto no está pendiente: es lo que se ve en pantalla.
        _unsaved = [.. (await Store.ListDraftsAsync()).Where(d => d.Id != State.Arch.Id)];
    }

    private async Task AskRecover()
    {
        if (!_ask || _mod is null)
            return;
        _ask = false;
        StateHasChanged();
        await _mod.InvokeVoidAsync("showDialog", _recover);
    }

    private async Task CloseRecover() => await _mod!.InvokeVoidAsync("closeDialog", _recover);

    private Task Recover(string id) =>
        Guard(async () =>
        {
            var draft = await Store.LoadDraftAsync(id) ?? throw new UserFacingException("Esos cambios ya no existen.");
            State.Recover(draft, await Store.LoadAsync(id));
            _drafts.Adopt(id);
            _message = $"Recuperados los cambios de «{draft.Name}». Aún no están guardados.";
            await CloseRecover();
            await Close();
        });

    private Task Discard(string id) =>
        Guard(async () =>
        {
            await Store.DeleteDraftAsync(id);
            await LoadLists();
            if (_unsaved.Count == 0)
                await CloseRecover();
        });

    /// <summary>Se llama una vez en cada dibujo, y deja anotado si hay que avisar al cerrar.</summary>
    private string SaveState()
    {
        (var dirty, _work) = State.Unsaved();
        return State.IsEmpty ? ""
            : _drafts.Failed ? "No se ha podido guardar el borrador"
            : dirty ? "Sin guardar"
            : "Guardado";
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _mod = await Js.InvokeAsync<IJSObjectReference>("import", "./_content/ArchSimulator.Shared/arch.js");
            _self = DotNetObjectReference.Create(this);
            await _mod.InvokeVoidAsync("shortcuts", _self);
            await _mod.InvokeVoidAsync("watchWidth", _self);
            if (Host.Share is not null)
                await _mod.InvokeVoidAsync("shareWith", _self);
            await AskRecover();
        }
        if (_mod is not null && _work != _guarded)
        {
            _guarded = !_guarded;
            await _mod.InvokeVoidAsync("guardClose", _guarded);
        }
    }

    private void Refresh()
    {
        // La paleta taparía el sitio donde colocarlo.
        if (_narrow && State.IsArmed)
            _palette = false;
        InvokeAsync(StateHasChanged);
    }

    private ArchCanvas? _canvas;

    /// <summary>No caben los paneles junto al diagrama: se abren encima, de uno en uno.</summary>
    private bool _narrow;
    private bool _more;

    [JSInvokable]
    public void Narrow(bool narrow)
    {
        // La primera vez manda el diagrama. Al girar la tablet se queda lo que se estaba usando.
        if (narrow && _sized)
            _palette &= !_side;
        else if (narrow)
            _palette = _side = false;
        _sized = true;
        _narrow = narrow;
        StateHasChanged();
    }

    private bool _sized;

    private void ShowPalette(bool on)
    {
        _palette = on;
        _side &= !(_narrow && on);
    }

    private void ShowSide(bool on)
    {
        _side = on;
        _palette &= !(_narrow && on);
    }

    private async Task FromMore(Func<Task> action)
    {
        _more = false;
        await action();
    }

    private Task KeepDraft() =>
        InvokeAsync(async () =>
        {
            await _drafts.FlushAsync();
            // Lo que se está escribiendo llega al diseño al salir del campo. En el PC no: se cambia de ventana a menudo.
            if (_mod is null || !OperatingSystem.IsAndroid())
                return;
            await _mod.InvokeVoidAsync("leaveField");
            await _drafts.FlushAsync();
        });

    private async Task<bool> GoBack()
    {
        var closed = false;
        await InvokeAsync(async () =>
        {
            closed = await CloseFirst();
            StateHasChanged();
        });
        return closed;
    }

    /// <summary>De lo que está más encima a lo que está más abajo.</summary>
    private async Task<bool> CloseFirst()
    {
        if (_mod is not null && await _mod.InvokeAsync<bool>("closeTopDialog"))
            return true;
        if (_more)
            _more = false;
        else if (_canvas?.CloseFloating() == true)
            return true;
        else if (_narrow && (_palette || _side))
            _palette = _side = false;
        else if (State.Comparison is not null)
            State.CloseComparison();
        else if (State.Preview is not null)
            State.DiscardProposal();
        else if (State.Tracing)
            State.CloseTrace();
        else
            return false;
        return true;
    }

    public void Dispose()
    {
        // Si Android ya ha creado otra pantalla, los avisos son para ella.
        if (Events.Back == GoBack)
            Events.Back = null;
        if (Events.Pause == KeepDraft)
            Events.Pause = null;
        State.Changed -= Refresh;
        _drafts.Changed -= Refresh;
        _drafts.Dispose();
        _self?.Dispose();
    }

    private CatalogUpdate? _update;
    private bool _updatable;

    private Task ShowUpdate() => _update?.Show() ?? Task.CompletedTask;

    private FinderDialog Finder { get; set; } = default!;
    private ElementReference _help;

    [JSInvokable]
    public Task FindShortcut() => Finder.Show();

    [JSInvokable]
    public Task HelpShortcut() => ShowHelp();

    private async Task ShowHelp() => await _mod!.InvokeVoidAsync("showDialog", _help);

    private async Task CloseHelp() => await _mod!.InvokeVoidAsync("closeDialog", _help);

    /// <summary>Lo mismo que hacen los botones, y solo lo que ahora se puede hacer.</summary>
    private IEnumerable<FinderItem> Actions()
    {
        FinderItem Item(string label, Func<Task> run, string shortcut = "", string words = "") =>
            new(
                FinderKind.Actions,
                label,
                shortcut,
                async () =>
                {
                    await run();
                    StateHasChanged();
                },
                words
            );
        FinderItem Do(string label, Action run, string shortcut = "", string words = "") =>
            Item(
                label,
                () =>
                {
                    run();
                    return Task.CompletedTask;
                },
                shortcut,
                words
            );
        bool filled = !State.IsEmpty,
            editable = State.Preview is null;
        if (filled)
            yield return Item("Guardar", Save, "Ctrl+S");
        if (filled && editable)
        {
            yield return Item("Guardar como", ShowSaveAs, words: "copia versión duplicar");
            yield return Item("Comparar", ShowCompare, words: "versiones diferencias cambios");
            yield return Item("Exportar", ShowExport, words: "imagen PNG Bicep Terraform JSON documento de diseño PDF Markdown descargar");
        }
        yield return Item("Abrir", ShowOpen, words: "plantilla importar archivo proyecto");
        yield return Item("Nueva", New, words: "arquitectura vacía empezar");
        if (State.CanUndo)
            yield return Do("Deshacer", State.Undo, "Ctrl+Z");
        if (State.CanRedo)
            yield return Do("Rehacer", State.Redo, "Ctrl+Y");
        if (State.Comparison is not null)
            yield return Do("Cerrar comparación", State.CloseComparison);
        else
        {
            yield return Do(State.Tracing ? "Cerrar la traza" : "Trazar tráfico", ToggleTrace, words: "conexión ruta camino");
            foreach (var (panel, label) in TabsFor(Host))
                yield return Do(
                    label,
                    () => Show(panel),
                    words: panel == SidePanel.Analysis ? "disponibilidad SLA SLO caída zona región simular coste precio euros" : "ver panel pestaña"
                );
        }
        if (filled)
            yield return Do("Ajustar a la ventana", State.FitView, words: "zoom ver todo centrar");
        if (filled && editable)
        {
            yield return Do(
                "Preparar la red",
                () =>
                {
                    State.Preparing = true;
                    Show(SidePanel.Network);
                },
                words: "vnet subnet private endpoint dns nsg reglas asistente"
            );
            yield return Do("Ordenar", () => State.Mutate(a => AutoLayout.Arrange(a)), words: "recolocar distribuir");
            yield return Do(
                State.Arch.CleanLines ? "Quitar las líneas limpias" : "Líneas limpias",
                () => State.Mutate(a => a.CleanLines = !a.CleanLines),
                words: "ángulos rectos conexiones"
            );
        }
        yield return Do(
            State.Grid ? "Ocultar la cuadrícula" : "Mostrar la cuadrícula",
            () =>
            {
                State.Grid = !State.Grid;
                State.Notify();
            },
            words: "rejilla ajustar"
        );
        if (_updatable)
            yield return Item("Actualizar datos de Azure", ShowUpdate, words: "roles planes tamaños iconos novedades versión");
        yield return Item("Atajos de teclado", ShowHelp, "?", "ayuda teclas");
    }

    [JSInvokable]
    public async Task SaveShortcut()
    {
        if (State.IsEmpty)
            return;
        await Save();
        StateHasChanged();
    }

    private void Show(SidePanel p)
    {
        State.Panel = p;
        ShowSide(true);
        State.Notify();
    }

    private void ToggleTrace()
    {
        if (State.Tracing)
            State.CloseTrace();
        else
            State.OpenTrace();
    }

    private async Task New()
    {
        if (State.Dirty && !await Js.InvokeAsync<bool>("confirm", "Se perderán los cambios sin guardar. ¿Empezar una arquitectura nueva?"))
            return;
        State.Open(new());
    }

    private Task Save() =>
        Guard(async () =>
        {
            await Store.SaveAsync(State.Arch);
            State.MarkSaved();
            await _drafts.FlushAsync();
            _message = $"«{State.Arch.Name}» guardada.";
        });

    private async Task ShowOpen()
    {
        if (State.Dirty && !await Js.InvokeAsync<bool>("confirm", "Hay cambios sin guardar. ¿Abrir otra arquitectura y perderlos?"))
            return;
        _confirm = null;
        await Guard(LoadLists);
        await _mod!.InvokeVoidAsync("showDialog", _open);
    }

    private async Task Close() => await _mod!.InvokeVoidAsync("closeDialog", _open);

    private Task Open(string id) =>
        Guard(async () =>
        {
            State.Open(await Store.LoadAsync(id) ?? throw new UserFacingException("La arquitectura ya no existe."), true);
            await Close();
        });

    private Task Delete(string id) =>
        Guard(async () =>
        {
            await Store.DeleteAsync(id);
            await Store.DeleteDraftAsync(id);
            await LoadLists();
        });

    private Task Import(InputFileChangeEventArgs e) =>
        Guard(async () =>
        {
            var a = await Read(e);
            if (a.Id.Length is 0 or > 64 || !a.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                a.Id = Guid.NewGuid().ToString("n");
            State.Open(a);
            await Close();
        });

    private static async Task<Architecture> Read(InputFileChangeEventArgs e)
    {
        if (e.File.Size > MaxImportBytes)
            throw new UserFacingException("El archivo supera los 10 MB.");
        using var r = new StreamReader(e.File.OpenReadStream(MaxImportBytes));
        return ArchJson.Deserialize(await r.ReadToEndAsync());
    }

    private ElementReference _compare;
    private string? _compareError;

    private async Task ShowCompare()
    {
        _compareError = await Try(async () => _projects = await Store.ListAsync());
        StateHasChanged();
        await _mod!.InvokeVoidAsync("showDialog", _compare);
    }

    private async Task CloseCompare() => await _mod!.InvokeVoidAsync("closeDialog", _compare);

    private Task CompareWith(string id) =>
        Compare(
            async () => await Store.LoadAsync(id) ?? throw new UserFacingException("La arquitectura ya no existe."),
            id == State.Arch.Id ? "Lo último que guardaste" : null
        );

    private Task CompareFile(InputFileChangeEventArgs e) => Compare(() => Read(e), e.File.Name);

    private async Task Compare(Func<Task<Architecture>> load, string? name)
    {
        _compareError = await Try(async () =>
        {
            State.Compare(await load(), name);
            ShowSide(true);
        });
        if (_compareError is null)
            await CloseCompare();
    }

    private async Task Guard(Func<Task> f) => _message = await Try(f) ?? _message;

    /// <summary>Ejecuta la operación y devuelve el error que hay que mostrar, o null si ha ido bien.</summary>
    private static async Task<string?> Try(Func<Task> f)
    {
        try
        {
            await f();
            return null;
        }
        catch (UserFacingException e)
        {
            return e.Message;
        }
        catch (JsonException e)
        {
            return $"El archivo no es una arquitectura válida. {e.Message}";
        }
        catch (HttpRequestException)
        {
            return "No hay conexión con el servidor de la aplicación.";
        }
    }

    private ElementReference _export;
    private bool _transparent,
        _marks,
        _exporting,
        _iac;

    /// <summary>La cambia el desplegable de resolución.</summary>
    private int Scale { get; set; } = 2;
    private string? _exportError,
        _documentError;
    private string FileStem => string.Concat(State.Arch.Name.Select(c => char.IsLetterOrDigit(c) ? c : '-'));

    private async Task ShowExport()
    {
        _exportError = _documentError = null;
        _iac = true;
        await _mod!.InvokeVoidAsync("showDialog", _export);
    }

    private async Task CloseExport() => await _mod!.InvokeVoidAsync("closeDialog", _export);

    /// <summary>Entrega un archivo al sistema. Si falla, lo cuenta donde se vea.</summary>
    [JSInvokable]
    public async Task<bool> ShareFile(string name, string type, byte[] data)
    {
        var problem = await Try(() => Host.Share!(FileNames.Safe(name), type, data));
        _message = problem ?? "Archivo listo para compartir.";
        if (problem is not null)
            await CloseExport();
        StateHasChanged();
        return problem is null;
    }

    private async Task ExportFile()
    {
        await _mod!.InvokeAsync<bool>("download", $"{FileStem}.json", "application/json", ArchJson.Serialize(State.Arch));
        await CloseExport();
    }

    private async Task ExportImage()
    {
        _exporting = true;
        _exportError = null;
        try
        {
            var size = await _mod!.InvokeAsync<int[]>("exportPng", $"{FileStem}.png", _transparent, _marks, Scale);
            if (Host.Share is null)
                _message = $"Imagen descargada: {size[0]} x {size[1]} píxeles.";
            await CloseExport();
        }
        catch (JSException)
        {
            _exportError = "No se ha podido crear la imagen. Prueba con una resolución menor.";
        }
        finally
        {
            _exporting = false;
        }
    }

    private async Task ExportDocument(bool html)
    {
        _exporting = true;
        _documentError = null;
        try
        {
            byte[]? image = null;
            try
            {
                image = await _mod!.InvokeAsync<byte[]>("diagramPng");
            }
            catch (JSException)
            {
                // El documento sirve sin la imagen, y lo dice.
            }
            var today = DateOnly.FromDateTime(DateTime.Now);
            var delivered = html
                ? await _mod!.InvokeAsync<bool>(
                    "download",
                    $"{FileStem}-diseno.html",
                    "text/html",
                    DesignDocument.Html(State.Arch, State.Report, today, image, State.Cost)
                )
                : await _mod!.InvokeAsync<bool>(
                    "download",
                    $"{FileStem}-diseno.zip",
                    "application/zip",
                    DesignDocument.MarkdownZip(State.Arch, State.Report, today, image, State.Cost)
                );
            if (image is null && delivered)
                _message = $"Documento {(Host.Share is null ? "descargado" : "listo")}, sin la imagen del diagrama: no se ha podido crear.";
            else if (Host.Share is null)
                _message = "Documento de diseño descargado.";
            await CloseExport();
        }
        catch (JSException)
        {
            _documentError = "No se ha podido descargar el documento.";
        }
        finally
        {
            _exporting = false;
        }
    }

    private ElementReference _saveAs;
    private string _copyName = "";
    private string? _copyError;

    private async Task ShowSaveAs()
    {
        _copyError = null;
        // Sin la lista solo se pierde el aviso de nombre repetido.
        if (await Try(async () => _projects = await Store.ListAsync()) is not null)
            _projects = [];
        _copyName = NextName(State.Arch.Name, _projects.Select(p => p.Name));
        StateHasChanged();
        await _mod!.InvokeVoidAsync("showDialog", _saveAs);
    }

    private async Task CloseSaveAs() => await _mod!.InvokeVoidAsync("closeDialog", _saveAs);

    private async Task SaveAs()
    {
        var name = _copyName.Trim();
        if (name.Length == 0)
        {
            _copyError = "Escribe un nombre.";
            return;
        }
        if (_projects.Any(p => Same(p.Name, name)) || Same(State.Arch.Name, name))
        {
            _copyError = $"Ya existe «{name}». Elige otro nombre.";
            return;
        }
        var copy = State.Arch.Clone();
        copy.Id = Guid.NewGuid().ToString("n");
        copy.Name = name;
        _copyError = await Try(() => Store.SaveAsync(copy));
        if (_copyError is not null)
            return;
        State.BecomeCopy(copy);
        _message = $"«{name}» guardada como nueva versión.";
        await CloseSaveAs();
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(.*\S) v([0-9]{1,4})$")]
    private static partial Regex VersionedName();

    /// <summary>«Portal» pasa a «Portal v2», y «Portal v2» a «Portal v3», saltando los nombres en uso.</summary>
    public static string NextName(string name, IEnumerable<string> used)
    {
        var m = VersionedName().Match(name);
        var (stem, n) = m.Success ? (m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : (name.Trim(), 1);
        var taken = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        do n++;
        while (taken.Contains($"{stem} v{n}"));
        return $"{stem} v{n}";
    }
}
