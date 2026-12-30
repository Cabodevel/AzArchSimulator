using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Availability;

public enum OutageKind
{
    Service,
    Zone,
    Region,
}

/// <summary>Lo que se supone que cae.</summary>
/// <param name="Target">El servicio o la región. Nulo si cae una zona: el diseño no dice en cuál está cada cosa.</param>
public sealed record Outage(OutageKind Kind, string? Target = null);

public enum Effect
{
    Up,

    /// <summary>Tiene una réplica en otra región, pero hay que conmutar.</summary>
    Failover,
    Unknown,
    Down,
}

/// <summary>Qué le pasa a un elemento, y por qué.</summary>
/// <param name="Missing">Propiedad que falta para saberlo.</param>
public sealed record NodeEffect(Node Node, Effect Effect, string Why, string? Missing = null);

/// <summary>Qué le pasa a un flujo durante la caída.</summary>
/// <param name="Causes">Los elementos que lo deciden.</param>
/// <param name="Instead">El flujo que lo sustituye, si cae pero hay otro camino.</param>
public sealed record FlowEffect(Flow Flow, Effect Effect, IReadOnlyList<NodeEffect> Causes, Flow? Instead = null);

public sealed record OutageReport(Outage Outage, IReadOnlyDictionary<string, NodeEffect> Nodes, IReadOnlyList<FlowEffect> Flows)
{
    /// <summary>Se reparten entre zonas sin configurar nada, en las regiones que las tienen. Comprobado en la guía de fiabilidad de cada servicio.</summary>
    private static readonly string[] AlwaysZonal =
    [
        "keyVault",
        "privateEndpoint",
        "privateLinkService",
        "dnsResolver",
        "appConfig",
        "eventGrid",
        "dataFactory",
        "iotHub",
        "acr",
        "logAnalytics",
        "appInsights",
    ];

    public static OutageReport Simulate(Architecture a, Outage o, AvailabilityReport? known = null)
    {
        var ix = new ArchIndex(a);
        var nodes = a.Nodes.Where(n => ix.Def(n) is { IsGroup: false }).Select(n => Judge(ix, n, o)).OfType<NodeEffect>().ToDictionary(e => e.Node.Id);
        // Un flujo que ya no funciona no puede dejar de funcionar.
        var flows = (known ?? AvailabilityReport.Of(ix)).Flows.Where(f => f.Problem is null).ToList();
        var alone = flows.ToDictionary(f => f, f => Alone(f, nodes));
        return new(o, nodes, [.. flows.Select(f => WithOthers(f, alone))]);
    }

    /// <summary>Sin contar otros caminos.</summary>
    private static FlowEffect Alone(Flow f, Dictionary<string, NodeEffect> nodes)
    {
        var parts = f.Parts.Select(p => p.Node.Id).Concat(f.Stops.Select(n => n.Id)).Distinct();
        var hit = parts.Select(id => nodes.GetValueOrDefault(id)).OfType<NodeEffect>().Where(e => e.Effect != Effect.Up).ToList();
        var worst = hit.Select(e => e.Effect).DefaultIfEmpty(Effect.Up).Max();
        return new(f, worst, [.. hit.Where(e => e.Effect == worst)]);
    }

    /// <summary>Un proxy con otro destino equivalente que siga en pie mantiene el servicio.</summary>
    private static FlowEffect WithOthers(Flow f, Dictionary<Flow, FlowEffect> alone)
    {
        var own = alone[f];
        if (own.Effect == Effect.Up)
            return own;
        var other = alone.Values.FirstOrDefault(x => x.Effect == Effect.Up && Equivalent(f, x.Flow));
        return other is null ? own : own with { Effect = Effect.Up, Instead = other.Flow };
    }

    private static bool Equivalent(Flow a, Flow b)
    {
        if (a == b || a.Stops[0] != b.Stops[0] || a.Stops.Count != b.Stops.Count || a.Stops[^1].Service != b.Stops[^1].Service)
            return false;
        var split = a.Stops.Zip(b.Stops).TakeWhile(x => x.First == x.Second).Count();
        // Solo reparte quien está hecho para ello: una aplicación con dos bases de datos necesita las dos.
        return split < a.Stops.Count
            && (ServiceCatalog.Find(a.Stops[split - 1].Service)?.IsL7Proxy == true || a.Stops[split - 1].Service is "trafficManager" or "loadBalancer")
            && a.Stops.Zip(b.Stops).All(x => x.First.Service == x.Second.Service);
    }

    private static NodeEffect? Judge(ArchIndex ix, Node n, Outage o)
    {
        var def = ix.Def(n)!;
        if (def.Category == Category.Externo)
            return new(n, o.Kind == OutageKind.Service && o.Target == n.Id ? Effect.Down : Effect.Up, "No depende de Azure.");
        var host = ix.Host(n);
        return o.Kind switch
        {
            OutageKind.Service => o.Target == n.Id || o.Target == host.Id
                ? new(n, Effect.Down, o.Target == n.Id ? "Es lo que cae." : $"Se ejecuta en {host.Name}.")
                : new(n, Effect.Up, ""),
            _ when ServiceCatalog.Worldwide.Contains(n.Service) => new(n, Effect.Up, "No depende de una zona ni de una región."),
            OutageKind.Zone => Zone(ix, n, host),
            _ => Region(ix, n, host, o.Target),
        };
    }

    private static NodeEffect Zone(ArchIndex ix, Node n, Node host)
    {
        if (host != n)
            return Zone(ix, host, host) with { Node = n };
        var def = ix.Def(n)!;
        NodeEffect Undeclared(string key) => new(n, Effect.Unknown, $"Falta un dato: {def.Prop(key)?.Label ?? key}.", key);
        if (AlwaysZonal.Contains(n.Service) || n.Service is "logicApp" && n.Get("sku") == "Consumption")
            return new(n, Effect.Up, "Se reparte entre zonas por sí solo, en las regiones que las tienen.");
        if (n.Service is "vpnGateway" or "expressRouteGateway" && ix.Parent(n)?.Service == "virtualHub")
            return new(n, Effect.Up, "Virtual WAN lo reparte entre zonas, en las regiones que las tienen.");
        if (n.Service is "storage" or "azureFiles")
            return n.Get("sku") switch
            {
                null => Undeclared("sku"),
                "ZRS" or "GZRS" or "RA-GZRS" => new(n, Effect.Up, "Guarda los datos en tres zonas."),
                var s => new(n, Effect.Down, $"Con {s}, los datos de la región están en una sola zona."),
            };
        if (n.Service == "aiSearch")
            return SlaCatalog.Count(n, "instances") switch
            {
                null => Undeclared("instances"),
                1 => new(n, Effect.Down, "Tiene una sola réplica."),
                _ => new(n, Effect.Up, "Reparte sus réplicas entre zonas, en las regiones que las tienen."),
            };
        if (def.Prop("zones") is not null)
        {
            if (SlaCatalog.Count(n, "zones") is not { } zones)
                return Undeclared("zones");
            if (zones < 2)
                return new(n, Effect.Down, "Está en una sola zona.");
            return def.Prop("instances") is null
                ? new(n, Effect.Up, $"Usa {zones} zonas.")
                : SlaCatalog.Count(n, "instances") switch
                {
                    null => Undeclared("instances"),
                    1 => new(n, Effect.Down, "Tiene una sola instancia."),
                    _ => new(n, Effect.Up, $"Usa {zones} zonas."),
                };
        }
        if (def.Prop("zoneRedundant") is not null)
            return SlaCatalog.Zones(n) switch
            {
                true => new(n, Effect.Up, "Tiene redundancia de zona."),
                false => new(n, Effect.Down, "No tiene redundancia de zona."),
                _ => Undeclared("zoneRedundant"),
            };
        return new(n, Effect.Unknown, "El diseño no recoge cómo se reparte entre zonas.");
    }

    private static NodeEffect Region(ArchIndex ix, Node n, Node host, string? region)
    {
        if (ix.Region(n) is not { } own)
            return new(n, Effect.Unknown, "No se ha declarado su región.", "region");
        if (!own.Equals(region, StringComparison.OrdinalIgnoreCase))
            return new(n, Effect.Up, $"Está en {own}.");
        if (host != n)
            return new(n, Effect.Down, $"Se ejecuta en {host.Name}, en {own}.");
        if (n.Service == "keyVault")
            return new(n, Effect.Unknown, "Solo se recupera en regiones con pareja: lo decide Microsoft, puede tardar horas y queda en solo lectura.");
        return n.Get("geoReplication") == "true" || n.Get("sku") is "GRS" or "GZRS" or "RA-GZRS" or "RA-GRS"
            ? new(n, Effect.Failover, "Tiene una réplica en otra región: hay que conmutar.")
            : new(n, Effect.Down, $"Solo está en {own}.");
    }

    /// <summary>Regiones con algo dentro.</summary>
    public static IReadOnlyList<string> Regions(Architecture a)
    {
        var ix = new ArchIndex(a);
        return
        [
            .. a
                .Nodes.Where(n => ix.Def(n) is { IsGroup: false } d && !ServiceCatalog.Worldwide.Contains(n.Service) && d.Category != Category.Externo)
                .Select(ix.Region)
                .OfType<string>()
                .Distinct()
                .Order(StringComparer.Ordinal),
        ];
    }
}
