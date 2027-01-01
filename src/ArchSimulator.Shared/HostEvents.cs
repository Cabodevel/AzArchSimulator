namespace ArchSimulator.Shared;

/// <summary>Avisos del sistema que atiende la interfaz.</summary>
public sealed class HostEvents
{
    /// <summary>Cierra lo primero que esté abierto. Falso si no había nada.</summary>
    public Func<Task<bool>>? Back { get; set; }

    /// <summary>La aplicación deja de verse y el sistema puede cerrarla sin avisar.</summary>
    public Func<Task>? Pause { get; set; }

    public Task<bool> GoBackAsync() => Back?.Invoke() ?? Task.FromResult(false);

    public Task PauseAsync() => Pause?.Invoke() ?? Task.CompletedTask;
}
