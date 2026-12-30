using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Shared.Editor;

/// <summary>Guarda aparte los cambios que aún no están en el proyecto, para recuperarlos si la aplicación se cierra.</summary>
public sealed class DraftKeeper : IDisposable
{
    private readonly IProjectStore _store;
    private readonly EditorState _state;
    private readonly TimeSpan _delay;
    private readonly SemaphoreSlim _turn = new(1);
    private CancellationTokenSource? _wait;
    private string? _id;
    private string _written = "";

    /// <summary>El último intento de escribir el borrador ha fallado.</summary>
    public bool Failed { get; private set; }

    /// <summary>Ha cambiado <see cref="Failed"/>.</summary>
    public event Action? Changed;

    public DraftKeeper(IProjectStore store, EditorState state, TimeSpan delay)
    {
        (_store, _state, _delay) = (store, state, delay);
        _state.Changed += Touch;
    }

    public void Dispose()
    {
        _state.Changed -= Touch;
        _wait?.Cancel();
        _wait?.Dispose();
        _wait = null;
    }

    private void Touch() => _ = Later(_delay);

    private async Task Later(TimeSpan delay)
    {
        _wait?.Cancel();
        _wait?.Dispose();
        var wait = _wait = new();
        try
        {
            await Task.Delay(delay, wait.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await FlushAsync();
        if (Failed && _wait == wait)
            await Later(delay * 5);
    }

    /// <summary>Deja el borrador al día: lo escribe si hay cambios y lo borra si ya no hacen falta.</summary>
    public async Task FlushAsync()
    {
        await _turn.WaitAsync();
        var before = Failed;
        try
        {
            var arch = _state.Arch;
            // Se ha pasado a otro diseño: lo anterior se guardó o se descartó.
            if (_id is not null && _id != arch.Id)
                await Forget(_id);
            if (!_state.HasWork)
            {
                if (_id is not null)
                    await Forget(_id);
            }
            else if (ArchJson.Serialize(arch) is var json && (_id is null || json != _written))
            {
                _id = arch.Id;
                await _store.SaveDraftAsync(ArchJson.Deserialize(json));
                _written = json;
            }
            Failed = false;
        }
        catch (Exception e) when (e is UserFacingException or HttpRequestException)
        {
            _written = "";
            Failed = true;
        }
        finally
        {
            _turn.Release();
        }
        if (before != Failed)
            Changed?.Invoke();
    }

    /// <summary>El diseño abierto procede de este borrador.</summary>
    public void Adopt(string id) => (_id, _written) = (id, "");

    private async Task Forget(string id)
    {
        await _store.DeleteDraftAsync(id);
        (_id, _written) = (null, "");
    }
}
