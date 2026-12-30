using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Core.Network;

/// <summary>Una conexión de red con su estado.</summary>
/// <param name="Link">La conexión. Null si es un servicio dentro de una subnet.</param>
/// <param name="Status">Pass: funciona. Fail: falla. Unknown: faltan datos.</param>
/// <param name="Problems">Fallos y datos pendientes de esta conexión, de más a menos grave.</param>
public sealed record NetworkConnection(Link? Link, Node From, Node To, string Label, RuleStatus Status, IReadOnlyList<Finding> Problems)
{
    public string Id => Link?.Id ?? From.Id;
}

/// <summary>Estado de cada conexión de red. No decide nada: ordena por conexión lo que ya han dicho las reglas y el trazador.</summary>
public static class NetworkValidator
{
    private static readonly LinkKind[] Kinds =
    [
        LinkKind.Traffic,
        LinkKind.VnetIntegration,
        LinkKind.PrivateEndpoint,
        LinkKind.Peering,
        LinkKind.DnsLink,
        LinkKind.Association,
    ];

    public static List<NetworkConnection> Validate(Architecture a, Report report)
    {
        var ix = new ArchIndex(a);
        var gaps = report.Gaps.Where(f => f.Rule.Id == "TRC-001" || f.Rule.Id.StartsWith("NET-", StringComparison.Ordinal)).ToList();
        var links = a.Links.Select(l => l.Id).ToHashSet();
        var rows = new List<NetworkConnection>();
        foreach (var l in a.Links.Where(l => Kinds.Contains(l.Kind)))
            if (
                ix.Node(l.From) is { } from
                && ix.Node(l.To) is { } to
                && (l.Kind != LinkKind.Association || from.Service == "subnet" || to.Service == "subnet")
            )
                rows.Add(Row(l, from, to, ServiceCatalog.Links[l.Kind].Label));
        foreach (var n in a.Nodes.Where(n => n.Service is not ("subnet" or "privateEndpoint") && ix.Host(n) == n))
            if (ix.Subnet(n) is { } s)
                rows.Add(Row(null, n, s, "Dentro de la subnet"));
        return [.. rows.OrderBy(r => Order(r.Status)).ThenBy(r => r.Link?.Kind).ThenBy(r => r.From.Name, StringComparer.CurrentCulture)];

        NetworkConnection Row(Link? l, Node from, Node to, string label)
        {
            var mine = gaps.Where(f => Concerns(f.Check.Elements, l, from, to)).ToList();
            var status =
                mine.Any(f => f.Check.Status == RuleStatus.Fail && f.Rule.Severity >= Severity.High) ? RuleStatus.Fail
                : mine.Any(f => f.Check.Status == RuleStatus.Unknown) ? RuleStatus.Unknown
                : RuleStatus.Pass;
            return new(l, from, to, label, status, mine);
        }

        // Una comprobación es de la conexión si la nombra. Si no nombra ninguna, basta con que hable de sus dos extremos.
        bool Concerns(string[] about, Link? l, Node from, Node to) =>
            about.Any(links.Contains) ? l is not null && about.Contains(l.Id) : about.Contains(from.Id) && about.Contains(to.Id);
    }

    private static int Order(RuleStatus s) =>
        s switch
        {
            RuleStatus.Fail => 0,
            RuleStatus.Unknown => 1,
            _ => 2,
        };
}
