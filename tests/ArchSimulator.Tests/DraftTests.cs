using ArchSimulator.Ai.Local;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public sealed class DraftTests : IDisposable
{
    private readonly string _root = Path.Join(Path.GetTempPath(), "archsim-" + Guid.NewGuid().ToString("n"));
    private readonly FileProjectStore _store;
    private readonly EditorState _state = new();
    private readonly DraftKeeper _keeper;

    public DraftTests()
    {
        _store = new(_root);
        // Sin espera automática: cada test decide cuándo se escribe.
        _keeper = new(_store, _state, Timeout.InfiniteTimeSpan);
    }

    public void Dispose()
    {
        _keeper.Dispose();
        Directory.Delete(_root, true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string[]> Drafts() => [.. (await _store.ListDraftsAsync(Ct)).Select(d => d.Name)];

    [Fact]
    public async Task Abrir_una_plantilla_sin_tocarla_no_deja_borrador()
    {
        _state.Open(Templates.HubSpoke());
        await _keeper.FlushAsync();
        Assert.Empty(await Drafts());
        Assert.True(_state.Dirty);
        Assert.False(_state.HasWork);
    }

    [Fact]
    public async Task Un_cambio_deja_un_borrador_que_no_pisa_el_proyecto_guardado()
    {
        var a = Templates.HubSpoke();
        await _store.SaveAsync(a, Ct);
        _state.Open(a.Clone(), true);
        _state.Mutate(x => x.Name = "Cambiado");
        await _keeper.FlushAsync();

        Assert.Equal(["Cambiado"], await Drafts());
        Assert.Equal(a.Name, (await _store.LoadAsync(a.Id, Ct))!.Name);
        Assert.Single(await _store.ListAsync(Ct));
    }

    [Fact]
    public async Task Tras_un_cierre_inesperado_se_recupera_y_sigue_sin_guardar()
    {
        var a = Templates.HubSpoke();
        await _store.SaveAsync(a, Ct);
        _state.Open(a.Clone(), true);
        _state.Mutate(x => x.Name = "Cambiado");
        await _keeper.FlushAsync();

        var later = new EditorState();
        using var keeper = new DraftKeeper(_store, later, Timeout.InfiniteTimeSpan);
        later.Recover((await _store.LoadDraftAsync(a.Id, Ct))!, await _store.LoadAsync(a.Id, Ct));
        await keeper.FlushAsync();
        Assert.Equal("Cambiado", later.Arch.Name);
        Assert.True(later.HasWork);
        Assert.Equal(["Cambiado"], await Drafts());

        // Volver a mano a lo guardado es no tener nada pendiente.
        later.Mutate(x => x.Name = a.Name);
        await keeper.FlushAsync();
        Assert.False(later.Dirty);
        Assert.Empty(await Drafts());
    }

    [Fact]
    public async Task Guardar_o_deshacer_todo_borra_el_borrador()
    {
        _state.Open(Templates.HubSpoke());
        _state.Mutate(x => x.Name = "Uno");
        await _keeper.FlushAsync();
        Assert.Single(await Drafts());
        _state.Undo();
        await _keeper.FlushAsync();
        Assert.Empty(await Drafts());

        _state.Mutate(x => x.Name = "Dos");
        await _keeper.FlushAsync();
        _state.MarkSaved();
        await _keeper.FlushAsync();
        Assert.Empty(await Drafts());
    }

    [Fact]
    public async Task Cambiar_de_diseno_descarta_el_borrador_del_anterior_y_respeta_los_demas()
    {
        var other = Templates.HubSpoke();
        other.Name = "De otra ventana";
        await _store.SaveDraftAsync(other, Ct);
        _state.Open(Templates.HubSpoke());
        _state.Mutate(x => x.Name = "Uno");
        await _keeper.FlushAsync();
        Assert.Equal(2, (await Drafts()).Length);
        _state.Open(new());
        await _keeper.FlushAsync();
        Assert.Equal(["De otra ventana"], await Drafts());
    }

    [Fact]
    public async Task Si_falla_lo_dice_y_lo_vuelve_a_intentar()
    {
        _state.Open(Templates.HubSpoke());
        _state.Mutate(x => x.Name = "Uno");
        // Un archivo donde debería estar la carpeta impide escribir.
        Directory.Delete(Path.Join(_root, "drafts"));
        await _keeper.FlushAsync();
        Assert.True(_keeper.Failed);
        Directory.CreateDirectory(Path.Join(_root, "drafts"));
        await _keeper.FlushAsync();
        Assert.False(_keeper.Failed);
        Assert.Equal(["Uno"], await Drafts());
    }

    [Fact]
    public async Task Se_escribe_solo_tras_un_momento_sin_cambios()
    {
        using var keeper = new DraftKeeper(_store, _state, TimeSpan.FromMilliseconds(30));
        _state.Open(Templates.HubSpoke());
        _state.Mutate(x => x.Name = "Uno");
        for (var i = 0; i < 200 && (await Drafts()).Length == 0; i++)
            await Task.Delay(20, Ct);
        Assert.Equal(["Uno"], await Drafts());
    }

    [Fact]
    public async Task Un_identificador_no_puede_salir_de_la_carpeta() =>
        await Assert.ThrowsAsync<UserFacingException>(() => _store.LoadDraftAsync("../projects/x", Ct));
}
