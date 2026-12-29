using Microsoft.Extensions.AI;

namespace ArchSimulator.Ai.Providers;

/// <summary>Marca los modelos locales, donde el razonamiento multiplica la espera sin mejorar la salida estructurada.</summary>
public sealed class LocalModelMarker;

public sealed class LocalModelClient(IChatClient inner) : DelegatingChatClient(inner)
{
    private static readonly LocalModelMarker Marker = new();

    public override object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(LocalModelMarker) ? Marker : base.GetService(serviceType, serviceKey);
}
