using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Editor;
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
        (SidePanel.Assistant, "Asistente"),
        (SidePanel.Rules, "Reglas"),
    ];
    private readonly EditorState State = new();
    private IReadOnlyList<ProjectInfo> _projects = [];
    private ElementReference _open;
    private IJSObjectReference? _mod;
    private bool _palette = true,
        _side = true;
    private string? _message,
        _confirm;

    protected override async Task OnInitializedAsync()
    {
        State.Changed += Refresh;
        await Guard(async () => State.SetCustomRules(CustomRules.Parse(await Store.LoadRulesAsync()).Rules));
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
            _mod = await Js.InvokeAsync<IJSObjectReference>("import", "./_content/ArchSimulator.Shared/arch.js");
    }

    private void Refresh() => InvokeAsync(StateHasChanged);

    public void Dispose() => State.Changed -= Refresh;

    private void Show(SidePanel p)
    {
        State.Panel = p;
        _side = true;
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
            _message = $"«{State.Arch.Name}» guardada.";
        });

    private async Task ShowOpen()
    {
        if (State.Dirty && !await Js.InvokeAsync<bool>("confirm", "Hay cambios sin guardar. ¿Abrir otra arquitectura y perderlos?"))
            return;
        _confirm = null;
        await Guard(async () => _projects = await Store.ListAsync());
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
            _projects = await Store.ListAsync();
        });

    private Task Import(InputFileChangeEventArgs e) =>
        Guard(async () =>
        {
            if (e.File.Size > MaxImportBytes)
                throw new UserFacingException("El archivo supera los 10 MB.");
            using var r = new StreamReader(e.File.OpenReadStream(MaxImportBytes));
            var a = ArchJson.Deserialize(await r.ReadToEndAsync());
            if (a.Id.Length is 0 or > 64 || !a.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                a.Id = Guid.NewGuid().ToString("n");
            State.Open(a);
            await Close();
        });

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
    private int _scale = 2;
    private string? _exportError;
    private string FileStem => string.Concat(State.Arch.Name.Select(c => char.IsLetterOrDigit(c) ? c : '-'));

    private async Task ShowExport()
    {
        _exportError = null;
        _iac = true;
        await _mod!.InvokeVoidAsync("showDialog", _export);
    }

    private async Task CloseExport() => await _mod!.InvokeVoidAsync("closeDialog", _export);

    private async Task ExportFile()
    {
        await _mod!.InvokeVoidAsync("download", $"{FileStem}.json", "application/json", ArchJson.Serialize(State.Arch));
        await CloseExport();
    }

    private async Task ExportImage()
    {
        _exporting = true;
        _exportError = null;
        try
        {
            var size = await _mod!.InvokeAsync<int[]>("exportPng", $"{FileStem}.png", _transparent, _marks, _scale);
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
