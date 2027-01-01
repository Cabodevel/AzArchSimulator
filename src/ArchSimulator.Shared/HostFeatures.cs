namespace ArchSimulator.Shared;

/// <summary>Lo que ofrece la plataforma donde se ejecuta la interfaz.</summary>
/// <param name="Assistant">Hay modelos de IA a los que llamar.</param>
/// <param name="Share">Entrega un archivo (nombre, tipo MIME y contenido) al sistema. Nulo: se descarga con el navegador.</param>
public sealed record HostFeatures(bool Assistant = true, Func<string, string, byte[], Task>? Share = null)
{
    /// <summary>Lo que hace el botón de exportar.</summary>
    public string Deliver => Share is null ? "Descargar" : "Compartir";
}
