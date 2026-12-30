using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Trace;

public enum HopStatus
{
    Pass,
    Info,
    Unknown,
    Fail,
}

public enum TraceOutcome
{
    Allowed,
    Blocked,
    Indeterminate,
}

/// <summary>Una comprobación del recorrido, como el DNS o un NSG.</summary>
/// <param name="Elements">Nodos o enlaces implicados, en orden de recorrido.</param>
/// <param name="Missing">Dato que falta, como "elemento.propiedad".</param>
public sealed record Hop(string Stage, HopStatus Status, string Title, string Detail, string[] Elements, string? Missing = null)
{
    /// <summary>Un defecto del diseño o una suposición: no demuestra que el tráfico esté aislado ni que llegue.</summary>
    public bool Uncertain { get; init; }

    /// <summary>La regla que dejaría pasar el tráfico que corta un NSG o un firewall. Null si no se sabe escribir.</summary>
    public RuleFields? Needs { get; init; }
}

public sealed record TraceRequest(string From, string To, string Protocol = "Tcp", int Port = 443, bool CheckIdentity = true);

public sealed class TraceResult
{
    public required TraceRequest Request { get; init; }
    public List<Hop> Hops { get; init; } = [];

    /// <summary>Nodos atravesados, para animar el recorrido.</summary>
    public List<string> Path { get; init; } = [];
    public TraceOutcome Outcome =>
        Hops.Any(h => h.Status == HopStatus.Fail) ? TraceOutcome.Blocked
        : Hops.Any(h => h.Status == HopStatus.Unknown) ? TraceOutcome.Indeterminate
        : TraceOutcome.Allowed;
}
