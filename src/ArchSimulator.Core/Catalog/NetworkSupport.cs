using System.Text.RegularExpressions;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Catalog;

public enum NetState
{
    Supported,

    /// <summary>El servicio lo admite, pero no en el plan declarado; o no lo admite en ninguno.</summary>
    Unsupported,

    /// <summary>Depende del plan y no se ha declarado, o no se reconoce.</summary>
    Unknown,
}

/// <summary>Respuesta a si un recurso admite un modo de red.</summary>
/// <param name="Mode">Requisitos aplicables. Null si no se admite o si dependen de un plan sin declarar.</param>
/// <param name="Allowed">Planes que lo admiten. Vacío si no depende del plan.</param>
public sealed record NetAnswer(NetState State, NetMode? Mode, string[] Allowed);

/// <summary>¿Admite este recurso, con su plan, un modo de red?</summary>
public static partial class NetworkSupport
{
    private static readonly string[] SearchTiers = ["Free", "Basic", "S1", "S2", "S3", "L1", "L2", "Serverless"];

    public static NetAnswer Resolve(Node n, NetKind kind)
    {
        var modes = NetworkProfiles.Of(n.Service, kind).ToList();
        if (modes.Count == 0)
            return new(Always(n.Service, kind) ? NetState.Supported : NetState.Unsupported, null, []);
        if (modes.FirstOrDefault(m => m.Skus is null) is { } free)
            return new(NetState.Supported, free, []);
        var allowed = modes.SelectMany(m => m.Skus!).Distinct().ToArray();
        if (Tier(n.Service, n.Get("sku")) is not { } tier)
            return new(NetState.Unknown, null, allowed);
        var mode = modes.FirstOrDefault(m => m.Skus!.Contains(tier));
        return new(mode is null ? NetState.Unsupported : NetState.Supported, mode, allowed);
    }

    /// <summary>Servicios sin fila en la matriz que admiten el modo en cualquier plan.</summary>
    private static bool Always(string service, NetKind kind) =>
        kind switch
        {
            NetKind.PrivateEndpoint => service == "privateLinkService" || ServiceCatalog.Find(service) is { PrivateDnsZones.Length: > 0 },
            NetKind.Injection => ServiceCatalog.Find(service)?.Placement == Placement.Injected,
            _ => false,
        };

    public static string Label(NetKind kind) =>
        kind switch
        {
            NetKind.Injection => "desplegarse dentro de una subnet",
            NetKind.Integration => "integrarse con una VNet",
            _ => "tener private endpoint",
        };

    /// <summary>Por qué no se admite, o qué falta para saberlo. Nombra los planes que sí valen.</summary>
    public static string Explain(Node n, NetKind kind, NetAnswer a)
    {
        var service = ServiceCatalog.Find(n.Service)?.Name ?? n.Service;
        var valid = a.Allowed.Length == 0 ? "" : $" Lo admiten: {string.Join(", ", a.Allowed)}.";
        return a.State switch
        {
            NetState.Unsupported when a.Allowed.Length == 0 => $"{n.Name}: {service} no puede {Label(kind)}.",
            NetState.Unsupported => $"{n.Name}: {service} no puede {Label(kind)} en el plan {n.Get("sku")}.{valid}",
            NetState.Unknown when n.Get("sku") is { } sku => $"{n.Name}: no se reconoce el plan «{sku}» y de él depende que pueda {Label(kind)}.{valid}",
            NetState.Unknown => $"{n.Name}: falta declarar el plan, del que depende que pueda {Label(kind)}.{valid}",
            _ => "",
        };
    }

    /// <summary>Plan con el nombre de la matriz. Null si falta o no se reconoce.</summary>
    public static string? Tier(string service, string? sku)
    {
        if (string.IsNullOrWhiteSpace(sku))
            return null;
        var s = sku.Trim();
        if (service == "appService")
            return AppServiceTier(s.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant());
        if (service == "aiSearch")
            return SearchTiers.FirstOrDefault(t => t.Equals(SearchTier(s), StringComparison.OrdinalIgnoreCase));
        return ServiceCatalog.Find(service)?.Prop("sku")?.Options?.FirstOrDefault(o => o.Equals(s, StringComparison.OrdinalIgnoreCase));
    }

    private static string SearchTier(string s) =>
        s.ToLowerInvariant() switch
        {
            "standard" or "standard1" => "S1",
            "standard2" => "S2",
            "standard3" => "S3",
            "storage_optimized_l1" => "L1",
            "storage_optimized_l2" => "L2",
            var x => x,
        };

    private static string? AppServiceTier(string s) =>
        s switch
        {
            "F1" or "FREE" => "Free",
            "D1" or "SHARED" => "Shared",
            "BASIC" => "Basic",
            "STANDARD" => "Standard",
            _ when Sku().Match(s) is { Success: true } m => (m.Groups["family"].Value, m.Groups["version"].Value) switch
            {
                ("B", "") => "Basic",
                ("S", "") => "Standard",
                ("EP", "") => "ElasticPremium",
                ("I", "V2") => "IsolatedV2",
                ("P", "") => "Premium",
                ("P", var v) => "Premium" + v,
                _ => null,
            },
            _ => null,
        };

    /// <summary>B1, S2, EP1, I1V2, P0V3, P1MV4…</summary>
    [GeneratedRegex(@"^(?<family>EP|B|S|I|P)\d(?:M(?=V))?(?<version>V[234])?$")]
    private static partial Regex Sku();
}
