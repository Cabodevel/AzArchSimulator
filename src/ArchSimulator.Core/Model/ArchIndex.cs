using System.Diagnostics.CodeAnalysis;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Model;

/// <summary>Consultas sobre una arquitectura. Se crea por evaluación; no refleja cambios posteriores.</summary>
[SuppressMessage("Performance", "CA1822", Justification = "Todas las consultas se hacen igual, a través del índice.")]
public sealed class ArchIndex
{
    /// <summary>Servicios que pueden ser el siguiente salto de una ruta.</summary>
    /// <summary>Servicios que Static Web Apps puede enlazar como API.</summary>
    public static readonly string[] StaticWebAppApis = ["functionApp", "appService", "containerApps", "apim", "aiGateway"];
    public static readonly string[] Appliances = ["azureFirewall", "vm", "vmss", "loadBalancer"];

    private readonly Dictionary<string, Node> _nodes;
    private readonly ILookup<string, Link> _links;
    private readonly Dictionary<string, uint> _ips = [];

    public Architecture Arch { get; }

    public ArchIndex(Architecture arch)
    {
        Arch = arch;
        _nodes = arch.Nodes.ToDictionary(n => n.Id);
        _links = arch
            .Links.Where(l => _nodes.ContainsKey(l.From) && _nodes.ContainsKey(l.To))
            .SelectMany(l => l.From == l.To ? [(l.From, l)] : new[] { (l.From, l), (l.To, l) })
            .ToLookup(x => x.Item1, x => x.Item2);
        AssignIps();
    }

    public Node? Node(string? id) => id is not null && _nodes.TryGetValue(id, out var n) ? n : null;

    public ServiceDefinition? Def(Node n) => ServiceCatalog.Find(n.Service);

    public IEnumerable<Node> Of(params string[] services) => Arch.Nodes.Where(n => services.Contains(n.Service));

    public bool Has(string service) => Arch.Nodes.Any(n => n.Service == service);

    public Node? Parent(Node n) => Node(n.Parent);

    public IEnumerable<Node> Ancestors(Node n)
    {
        for (var p = Parent(n); p is not null; p = Parent(p))
            yield return p;
    }

    public Node? Ancestor(Node n, string service) => Ancestors(n).FirstOrDefault(a => a.Service == service);

    public Node? Subnet(Node n) => Ancestor(n, "subnet");

    public Node? Vnet(Node n) => n.Service == "vnet" ? n : Ancestor(n, "vnet");

    /// <summary>Contenedor de gobierno: el visual o, si no lo hay, el declarado en Scope.</summary>
    public Node? Governance(Node n, string service)
    {
        if (n.Service == service)
            return n;
        if (Node(n.Scope) is { } s)
            return s.Service == service ? s : Ancestor(s, service);
        foreach (var a in Ancestors(n))
        {
            if (a.Service == service)
                return a;
            if (Node(a.Scope) is { } sc)
                return sc.Service == service ? sc : Ancestor(sc, service);
        }
        return null;
    }

    public string? Region(Node n)
    {
        foreach (var x in Ancestors(n).Prepend(n))
            if (x.Get("region") is { } r)
                return r.ToLowerInvariant();
        return Arch.Meta.PrimaryRegion?.Trim().ToLowerInvariant() is { Length: > 0 } p ? p : null;
    }

    public IEnumerable<Link> LinksOf(Node n, LinkKind? kind = null) => _links[n.Id].Where(l => kind is null || l.Kind == kind);

    public IEnumerable<Node> Linked(Node n, LinkKind kind, params string[] services) =>
        LinksOf(n, kind).Select(l => Node(l.From == n.Id ? l.To : l.From)!).Where(o => services.Length == 0 || services.Contains(o.Service)).Distinct();

    public IEnumerable<Node> Children(Node n) => Arch.Nodes.Where(c => c.Parent == n.Id);

    public IEnumerable<Node> Descendants(Node n) => Arch.Nodes.Where(c => Ancestors(c).Any(a => a.Id == n.Id));

    /// <summary>Recurso que expone el endpoint de red: los modelos, proyectos y agentes usan el de su cuenta.</summary>
    public Node Host(Node n) => n.Service is "foundryProject" or "foundryModel" or "agentService" && Parent(n) is { Service: "foundryAccount" } a ? a : n;

    public Node? IntegrationSubnet(Node n) =>
        Linked(n, LinkKind.VnetIntegration, "subnet").FirstOrDefault()
        ?? (Host(n) is var h && h != n ? Linked(h, LinkKind.VnetIntegration, "subnet").FirstOrDefault() : null);

    public IEnumerable<Node> PrivateEndpointsOf(Node paas) => Linked(paas, LinkKind.PrivateEndpoint, "privateEndpoint");

    public Node? PrivateEndpointTarget(Node pe) => Linked(pe, LinkKind.PrivateEndpoint).FirstOrDefault(n => n.Service != "privateEndpoint");

    public Node? Associated(Node subnet, string service) => Linked(subnet, LinkKind.Association, service).FirstOrDefault();

    public List<Cidr> AddressSpace(Node vnet) => Cidr.TryParseList(vnet.Get("addressSpace"), out var l) ? l : [];

    public Cidr? Prefix(Node subnet) => Cidr.TryParse(subnet.Get("prefix"), out var c) ? c : null;

    public uint? IpOf(Node n) => _ips.TryGetValue(n.Id, out var ip) ? ip : null;

    public IEnumerable<(Node Vnet, Link Link)> Peers(Node vnet) =>
        LinksOf(vnet, LinkKind.Peering).Select(l => (Node(l.From == vnet.Id ? l.To : l.From)!, l)).Where(x => x.Item1.Service == "vnet" && x.Item1 != vnet);

    /// <summary>Nombres de zona del servicio, con la región sustituida.</summary>
    public string[] ZonesFor(Node paas) => Def(paas)?.PrivateDnsZones.Select(z => z.Replace("{region}", Region(paas) ?? "{region}")).ToArray() ?? [];

    /// <summary>¿Es una zona del servicio? En Static Web Apps, la partición es un número que solo se conoce al crearla.</summary>
    public bool IsZoneOf(Node paas, string? zone) =>
        zone is not null
        && ZonesFor(paas)
            .Any(z =>
                z.Split("{partitionId}") is [var start, var end]
                    ? zone.Length > start.Length + end.Length
                        && zone.StartsWith(start, StringComparison.OrdinalIgnoreCase)
                        && zone.EndsWith(end, StringComparison.OrdinalIgnoreCase)
                        && zone[start.Length..^end.Length].All(char.IsAsciiDigit)
                    : zone.Equals(z, StringComparison.OrdinalIgnoreCase)
            );

    /// <summary>Azure reserva las cuatro primeras direcciones y la última de cada subnet.</summary>
    private void AssignIps()
    {
        foreach (var subnet in Of("subnet"))
        {
            if (Prefix(subnet) is not { } p)
                continue;
            var kids = Arch
                .Nodes.Where(n => n.Service != "subnet" && Subnet(n) == subnet && Def(n) is { } d && (d.Placement == Placement.Injected || d.CanInject))
                .ToList();
            var used = new HashSet<uint>();
            foreach (var k in kids)
                if (Cidr.TryIp(k.Get("ip"), out var ip))
                {
                    _ips[k.Id] = ip;
                    used.Add(ip);
                }
            var next = p.Base + 4L;
            foreach (var k in kids.Where(k => !_ips.ContainsKey(k.Id)))
            {
                while (used.Contains((uint)next))
                    next++;
                if (next >= p.Base + p.Size - 1)
                    break;
                _ips[k.Id] = (uint)next;
                used.Add((uint)next);
            }
        }
    }
}
