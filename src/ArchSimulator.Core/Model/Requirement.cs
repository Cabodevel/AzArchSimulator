using System.Text.Json.Serialization;

namespace ArchSimulator.Core.Model;

public enum RequirementKind
{
    MustReach,
    MustNotReach,
}

/// <summary>Lo que el diseño tiene que garantizar entre dos elementos, esté o no dibujada la conexión.</summary>
public sealed class Requirement
{
    public const int MaxCount = 200,
        MaxReason = 500;
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public RequirementKind Kind { get; set; }
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Protocol { get; set; } = "Tcp";

    /// <summary>Nulo: el del servicio de destino. En lo prohibido, todos los suyos.</summary>
    public int? Port { get; set; }
    public string? Reason { get; set; }

    /// <summary>Solo en lo prohibido: se admite que llegue a través de un proxy como Front Door.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowProxy { get; set; }

    internal Requirement Copy() => (Requirement)MemberwiseClone();

    public bool Same(Requirement r) =>
        Kind == r.Kind && From == r.From && To == r.To && Port == r.Port && (Port is null || Protocol == r.Protocol) && AllowProxy == r.AllowProxy;

    /// <summary>Corrige lo que venga mal de un archivo. Falso si no se puede aprovechar.</summary>
    internal bool Clean(Func<string, bool> exists)
    {
        if (From is null || To is null || From == To || !exists(From) || !exists(To) || !Enum.IsDefined(Kind) || Port is < 1 or > 65535)
            return false;
        Protocol = "Udp".Equals(Protocol, StringComparison.OrdinalIgnoreCase) ? "Udp" : "Tcp";
        Reason = string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim();
        if (Reason?.Length > MaxReason)
            Reason = Reason[..MaxReason];
        return true;
    }
}
