using System.Globalization;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Core.Availability;

/// <summary>Un servicio que el flujo necesita, con su SLA.</summary>
public sealed record FlowPart(Node Node, Sla Sla);

/// <summary>Un recorrido completo, desde quien lo inicia hasta el último servicio del que depende.</summary>
/// <param name="Links">Conexiones de tráfico, en orden.</param>
/// <param name="Problem">Por qué no funciona según la traza. Nulo si llega.</param>
public sealed record Flow(IReadOnlyList<Node> Stops, IReadOnlyList<Link> Links, IReadOnlyList<FlowPart> Parts, string? Problem)
{
    public string Id => string.Join('>', Links.Select(l => l.Id));
    public string Name => $"{Stops[0].Name} → {Stops[^1].Name}";

    /// <summary>Lo que hay en medio, para distinguir dos flujos con los mismos extremos.</summary>
    public string Via => string.Join(", ", Stops.Skip(1).SkipLast(1).Select(n => n.Name));

    /// <summary>Servicios sin una cifra que multiplicar.</summary>
    public IEnumerable<FlowPart> Unknown => Parts.Where(p => p.Sla.Percent is null);

    /// <summary>Techo teórico. Nulo si el flujo no funciona o si falta la cifra de algún servicio: sin ella, el producto engañaría.</summary>
    public double? Ceiling =>
        Problem is not null || Parts.Count == 0 || Unknown.Any() ? null : AvailabilityReport.Composite(Parts.Select(p => p.Sla.Percent!.Value));
}

/// <summary>Disponibilidad por flujo: un diseño no tiene una sola cifra, porque cada recorrido depende de servicios distintos.</summary>
/// <param name="Truncated">Hay más flujos de los que se calculan.</param>
public sealed record AvailabilityReport(IReadOnlyList<Flow> Flows, bool Truncated)
{
    public const int MaxFlows = 60;
    public const string Caution =
        "Es un techo teórico, no una previsión. Multiplica los SLA de los servicios por los que pasa cada flujo, como si fallaran por separado. No cuenta tu código, los despliegues, el DNS ni la identidad.";

    public static double Composite(IEnumerable<double> percents) => percents.Aggregate(1d, (all, p) => all * p / 100) * 100;

    /// <summary>Se corta, no se redondea: 99,9996 no es 100.</summary>
    public static string Percent(double p) => (Math.Floor(p * 1000 + 1e-6) / 1000).ToString("0.###", CultureInfo.InvariantCulture).Replace('.', ',') + " %";

    /// <summary>Tiempo caído que ese porcentaje admite en un mes de 30 días.</summary>
    public static string Downtime(double percent)
    {
        var minutes = (100 - percent) / 100 * 30 * 24 * 60;
        static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',');
        return minutes >= 120 ? $"{N(minutes / 60)} horas al mes"
            : minutes >= 1 ? $"{N(minutes)} minutos al mes"
            : $"{N(minutes * 60)} segundos al mes";
    }

    public static AvailabilityReport Of(Architecture a) => Of(new ArchIndex(a));

    public static AvailabilityReport Of(ArchIndex ix)
    {
        var next = ix
            .Arch.Links.Where(l => l.Kind == LinkKind.Traffic && l.From != l.To && ix.Node(l.From) is not null && ix.Node(l.To) is not null)
            .ToLookup(l => l.From);
        var targets = next.SelectMany(g => g).Select(l => l.To).ToHashSet();
        var starts = next.Select(g => ix.Node(g.Key)!).Where(n => n.Service is "internet" or "onPremises" || !targets.Contains(n.Id)).ToList();
        // Un ciclo cerrado no tiene principio: se empieza por cualquiera.
        if (starts.Count == 0)
            starts = [.. next.Take(1).Select(g => ix.Node(g.Key)!)];
        var engine = new TraceEngine(ix);
        var traced = new Dictionary<string, TraceResult>();
        var flows = new List<Flow>();
        var truncated = false;
        foreach (var s in starts)
            Walk(s, [], [s.Id]);
        return new(flows, truncated);

        void Walk(Node at, List<Link> path, HashSet<string> seen)
        {
            if (truncated)
                return;
            var go = next[at.Id].Where(l => !seen.Contains(l.To)).ToList();
            foreach (var l in go)
                Walk(ix.Node(l.To)!, [.. path, l], [.. seen, l.To]);
            if (go.Count > 0 || path.Count == 0)
                return;
            if (flows.Count == MaxFlows)
            {
                truncated = true;
                return;
            }
            flows.Add(Build(path));
        }

        Flow Build(List<Link> path)
        {
            var elements = new List<Node>();
            string? problem = null;
            foreach (var l in path)
            {
                if (!traced.TryGetValue(l.Id, out var t))
                    traced[l.Id] = t = engine.Trace(new(l.From, l.To, l.Get("protocol") ?? "Tcp", engine.PortOf(l, 443)));
                if (problem is null && t.Outcome != TraceOutcome.Allowed)
                {
                    var stop = t.Hops.First(h => h.Status == (t.Outcome == TraceOutcome.Blocked ? HopStatus.Fail : HopStatus.Unknown));
                    problem = $"De {ix.Node(l.From)!.Name} a {ix.Node(l.To)!.Name}: {stop.Title}.";
                }
                elements.AddRange(t.Path.Select(ix.Node).OfType<Node>());
            }
            return new([ix.Node(path[0].From)!, .. path.Select(l => ix.Node(l.To)!)], path, Parts(ix, elements), problem);
        }
    }

    private static List<FlowPart> Parts(ArchIndex ix, List<Node> elements)
    {
        // Una aplicación de un entorno, o un pod, tiene el SLA de lo que la ejecuta.
        var own = elements.Select(n => n.Service is "pod" or "containerApp" ? ix.Host(n) : n).Distinct().ToList();
        // Un modelo o un agente ya incluye la cuenta en la que está.
        var hosts = own.Select(ix.Host).Where(h => h.Service == "foundryAccount").ToHashSet();
        return
        [
            .. own.Where(n => n.Service is not ("internet" or "onPremises") && !(hosts.Contains(n) && own.Any(o => o != n && ix.Host(o) == n)))
                .Select(n => new FlowPart(n, SlaCatalog.Of(ix, n))),
        ];
    }
}
