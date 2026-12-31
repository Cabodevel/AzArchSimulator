using System.Diagnostics.CodeAnalysis;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Model;

/// <summary>Consultas sobre una arquitectura. Se crea por evaluación; no refleja cambios posteriores.</summary>
[SuppressMessage("Performance", "CA1822", Justification = "Todas las consultas se hacen igual, a través del índice.")]
public sealed class ArchIndex
{
    /// <summary>Servicios que Static Web Apps puede enlazar como API.</summary>
    public static readonly string[] StaticWebAppApis = ["functionApp", "appService", "containerApps", "containerApp", "apim", "aiGateway"];

    /// <summary>Servicios que pueden ser el siguiente salto de una ruta.</summary>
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

    public string? Region(Node n) => RegionOf(n)?.Code;

    /// <summary>Región de un elemento y quién la declara. Sin <c>From</c>, es la de la arquitectura.</summary>
    public (string Code, Node? From)? RegionOf(Node n)
    {
        var place = n;
        foreach (var x in Ancestors(n).Prepend(n))
        {
            if (RegionCatalog.Code(x.Get("region")) is { } own)
                return (own, x);
            // Lo que hay en una VNet o en una cuenta de Foundry está en su región, aunque sea de otro grupo.
            if (x.Service == "vnet" || Def(x)?.IsHost == true)
                place = x;
        }
        if (Governance(place, "resourceGroup") is { } group)
            foreach (var x in Ancestors(group).Prepend(group))
                if (RegionCatalog.Code(x.Get("region")) is { } r)
                    return (r, x);
        return RegionCatalog.Code(Arch.Meta.PrimaryRegion) is { } p ? (p, null) : null;
    }

    public IEnumerable<Link> LinksOf(Node n, LinkKind? kind = null) => _links[n.Id].Where(l => kind is null || l.Kind == kind);

    public IEnumerable<Node> Linked(Node n, LinkKind kind, params string[] services) =>
        LinksOf(n, kind).Select(l => Node(l.From == n.Id ? l.To : l.From)!).Where(o => services.Length == 0 || services.Contains(o.Service)).Distinct();

    public IEnumerable<Node> Children(Node n) => Arch.Nodes.Where(c => c.Parent == n.Id);

    public IEnumerable<Node> Descendants(Node n) => Arch.Nodes.Where(c => Ancestors(c).Any(a => a.Id == n.Id));

    /// <summary>Recurso que expone el endpoint de red: un modelo usa el de su cuenta; un pod, el de su clúster.</summary>
    public Node Host(Node n) => Parent(n) is { } p && Def(p)?.IsHost == true ? p : n;

    private static readonly string[] AppProps = ["instances", "identity", "secrets", "httpsOnly", "healthCheck"];

    /// <summary>Un entorno de Container Apps con aplicaciones dentro deja en ellas lo que es de cada una.</summary>
    public bool Applies(Node n, string key) => Applies(n, key, Children(n).Any(), Parent(n)?.Service);

    public static bool Applies(Node n, string key, IReadOnlyCollection<Node> all) =>
        Applies(n, key, all.Any(c => c.Parent == n.Id), all.FirstOrDefault(p => p.Id == n.Parent)?.Service);

    private static bool Applies(Node n, string key, bool hasChildren, string? parent) =>
        n.Service switch
        {
            "containerApps" => !AppProps.Contains(key) || !hasChildren,
            // En un hub de Virtual WAN, los gateways son siempre activo-activo y se miden en unidades de escala.
            "vpnGateway" or "expressRouteGateway" => key is not ("sku" or "zoneRedundant" or "activeActive") || parent != "virtualHub",
            _ => true,
        };

    /// <summary>Hub de Virtual WAN al que está conectada la VNet.</summary>
    public (Node Hub, Link Link)? HubOf(Node? vnet)
    {
        if (vnet is null)
            return null;
        foreach (var l in LinksOf(vnet, LinkKind.Peering))
            if (Node(l.From == vnet.Id ? l.To : l.From) is { Service: "virtualHub" } hub)
                return (hub, l);
        return null;
    }

    /// <summary>Hubs que se alcanzan entre sí: los de la misma Virtual WAN.</summary>
    public IEnumerable<Node> HubsWith(Node hub) =>
        Ancestor(hub, "virtualWan") is { } wan ? Of("virtualHub").Where(h => Ancestor(h, "virtualWan") == wan) : [hub];

    /// <summary>Elementos nombrados en una lista separada por comas.</summary>
    public bool Lists(Node n, string key, Node wanted) =>
        (n.Get(key) ?? "")
            .Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(x => x == wanted.Id || x.Equals(wanted.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Integración propia o, si no la tiene, la de la plataforma que lo ejecuta.</summary>
    public Link? IntegrationLink(Node n) =>
        LinksOf(n, LinkKind.VnetIntegration).FirstOrDefault(l => Node(l.From == n.Id ? l.To : l.From)?.Service == "subnet")
        ?? (Host(n) is var h && h != n ? IntegrationLink(h) : null);

    public Node? IntegrationSubnet(Node n) =>
        IntegrationLink(n) is { } l ? new[] { l.From, l.To }.Select(Node).FirstOrDefault(s => s?.Service == "subnet") : null;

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

    /// <summary>La zona que necesita un endpoint. En Storage depende del subrecurso. Null si falta un dato para saberla.</summary>
    public string? ZoneFor(Node paas, string? groupId)
    {
        var known = ZonesFor(paas).Where(z => !z.Contains('{')).ToList();
        return known.FirstOrDefault(z => groupId is not null && z.Contains($".{groupId}.", StringComparison.OrdinalIgnoreCase)) ?? known.FirstOrDefault();
    }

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
        var inside = Arch.Nodes.Where(n => n.Service != "subnet" && Def(n) is { } d && (d.Placement == Placement.Injected || d.CanInject)).ToLookup(Subnet);
        foreach (var subnet in Of("subnet"))
        {
            if (Prefix(subnet) is not { } p)
                continue;
            var kids = inside[subnet].ToList();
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
