using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Proposals;

/// <summary>Por dónde sale a Internet lo que está dentro de la red.</summary>
public enum NetworkExit
{
    None,
    NatGateway,
    Firewall,
}

/// <summary>Lo que decide quien diseña. El resto lo fija el patrón recomendado.</summary>
/// <param name="Private">Servicios que solo se usarán desde la red privada.</param>
/// <param name="Hub">Una VNet central, conectada con las demás.</param>
/// <param name="Range">Rango de la primera VNet que se cree. Null: uno libre.</param>
public sealed record NetworkChoices(IReadOnlySet<string> Private, bool Hub, NetworkExit Exit, string? Range = null);

/// <summary>Prepara la red entera como una sola propuesta. No cambia planes, no quita nada y, si no falta nada, no propone nada.</summary>
public static class NetworkPlanner
{
    private static readonly string[] PublicCallers = ["internet", "frontDoor", "trafficManager", "externalApi"];

    /// <summary>Suelen ser la entrada de una aplicación.</summary>
    private static readonly string[] Fronts = ["appService", "functionApp", "logicApp", "staticWebApp", "apim", "aiGateway", "containerApps"];

    private static readonly string[] Gateways = ["azureFirewall", "bastion", "vpnGateway", "expressRouteGateway"];
    private static readonly string[] Compute = ["vm", "vmss", "aks"];

    /// <summary>Servicios que pueden tener entrada privada y aún no están dentro de una subnet.</summary>
    public static List<Node> Candidates(Architecture a)
    {
        var ix = new ArchIndex(a);
        return
        [
            .. a.Nodes.Where(n =>
                ServiceCatalog.Find(n.Service) is { Placement: Placement.Paas, PrivateDnsZones.Length: > 0 }
                && ix.Subnet(n) is null
                && NetworkSupport.Resolve(n, NetKind.PrivateEndpoint).State != NetState.Unsupported
            ),
        ];
    }

    /// <summary>¿Parece que se usa desde Internet?</summary>
    public static bool LooksPublic(ArchIndex ix, Node n)
    {
        var callers = ix.LinksOf(n, LinkKind.Traffic).Where(l => l.To == n.Id).Select(l => ix.Node(l.From)).OfType<Node>().ToList();
        return callers.Any(c => PublicCallers.Contains(c.Service)) || callers.Count == 0 && Fronts.Contains(n.Service);
    }

    public static NetworkChoices Recommended(Architecture a)
    {
        var ix = new ArchIndex(a);
        return new(
            Candidates(a).Where(n => !LooksPublic(ix, n)).Select(n => n.Id).ToHashSet(),
            false,
            ix.Has("azureFirewall") ? NetworkExit.Firewall : NetworkExit.NatGateway
        );
    }

    /// <summary>Por qué no vale un rango para una VNet nueva. Null si vale.</summary>
    public static string? RangeError(Architecture a, string range)
    {
        if (!Cidr.TryParse(range, out var c))
            return "Escribe un rango como 10.20.0.0/16.";
        if (c.Prefix > 23)
            return "Es pequeño para varias subnets: usa un /23 o mayor.";
        if (!Cidr.PrivateRanges.Any(p => p.Contains(c)))
            return "Usa un rango privado: 10.0.0.0/8, 172.16.0.0/12 o 192.168.0.0/16.";
        var ix = new ArchIndex(a);
        foreach (var n in ix.Of("vnet", "onPremises"))
            if (
                (
                    n.Service == "vnet" ? ix.AddressSpace(n)
                    : Cidr.TryParseList(n.Get("cidr"), out var l) ? l
                    : []
                ).Any(x => x.Overlaps(c))
            )
                return $"Se solapa con {n.Name}.";
        return null;
    }

    /// <summary>La red completa. Vacía si no falta nada que se pueda preparar; lo que no se puede queda como pregunta.</summary>
    public static Proposal Plan(Architecture a, NetworkChoices? choices = null) => new Work(a, choices ?? Recommended(a)).Run();

    /// <summary>Solo la VNet que un servicio necesita en su región, conectada con la que ya hay.</summary>
    internal static Proposal InRegion(Architecture a, string id) => new Work(a, new(new HashSet<string>(), false, Recommended(a).Exit), id).Run();

    /// <summary>Regiones que necesitarán su propia VNet, además de la principal, y quién las obliga.</summary>
    public static List<(string Region, List<Node> For)> ExtraRegions(Architecture a)
    {
        var ix = new ArchIndex(a);
        var main = ix.Has("vnet") ? null : MainRegion(ix);
        return [.. Missing(ix).Where(m => m.Region != main)];
    }

    /// <summary>Por qué hace falta una VNet más.</summary>
    public static string Why(ArchIndex ix, string region, IReadOnlyCollection<Node> services)
    {
        var agents = services.Where(n => n.Service == "agentService").Select(n => ix.Host(n).Name).Distinct().ToList();
        var others = services.Where(n => n.Service != "agentService").Select(n => n.Name).ToList();
        string[] who = [.. agents.Select(x => $"los agentes de {x}"), .. others];
        return $"{string.Join(", ", who)} {(agents.Count > 0 || who.Length > 1 ? "usan" : "usa")} red propia, y Azure la exige en su misma región ({RegionCatalog.NameOf(region)})";
    }

    private static Node? Central(ArchIndex ix) =>
        ix.Of("vnet").FirstOrDefault(v => ix.Descendants(v).Any(n => n.Service == "azureFirewall"))
        ?? ix.Of("vnet").FirstOrDefault(v => v.Name.Contains("hub", StringComparison.OrdinalIgnoreCase));

    private static bool Loose(ArchIndex ix, Node n) =>
        ServiceCatalog.Find(n.Service) is { Placement: Placement.Injected } d
        && d.Parents?.Contains("subnet") == true
        && ix.Subnet(n) is null
        && ix.Ancestor(n, "virtualHub") is null
        // A los que exigen una subnet delegada ya los coloca su propio patrón.
        && !NetworkProfiles.Of(n.Service, NetKind.Injection).Any(m => m.Delegation is not null);

    /// <summary>¿Necesita una subnet y aún no la tiene? Azure solo admite una de su misma región.</summary>
    private static bool Bound(ArchIndex ix, Node n) =>
        Loose(ix, n) ? !Gateways.Contains(n.Service) && n.Service is not ("privateEndpoint" or "loadBalancer") : NetworkAdvisor.NeedsSubnet(ix, n);

    /// <summary>VNets donde se trabaja: la central solo cuenta si no hay otra.</summary>
    private static List<Node> Spokes(ArchIndex ix)
    {
        var all = ix.Of("vnet").ToList();
        var hub = Central(ix);
        return [.. all.Where(v => v != hub || all.Count == 1)];
    }

    /// <summary>Regiones con servicios que necesitan una subnet y sin ninguna VNet.</summary>
    private static List<(string Region, List<Node> For)> Missing(ArchIndex ix)
    {
        var there = Spokes(ix).Select(ix.Region).ToHashSet();
        // Una VNet sin región declarada puede ser la que falta.
        return there.Contains(null)
            ? []
            :
            [
                .. ix
                    .Arch.Nodes.Where(n => Bound(ix, n))
                    .GroupBy(ix.Region)
                    .Where(g => g.Key is not null && !there.Contains(g.Key))
                    .Select(g => (g.Key!, g.ToList())),
            ];
    }

    /// <summary>Donde está la aplicación. Los agentes de Foundry pueden estar en otra región por sus modelos: no deciden si hay algo más.</summary>
    private static string? MainRegion(ArchIndex ix)
    {
        var bound = ix.Arch.Nodes.Where(n => Bound(ix, n)).ToList();
        var app = bound.Where(n => n.Service != "agentService").ToList();
        List<Node> near =
            app.Count > 0 ? app
            : bound.Count > 0 ? bound
            : [.. ix.Arch.Nodes.Where(n => ServiceCatalog.Find(n.Service)?.Placement == Placement.Paas)];
        var primary = RegionCatalog.Code(ix.Arch.Meta.PrimaryRegion);
        return near.Select(ix.Region).OfType<string>().GroupBy(r => r).OrderByDescending(g => g.Count()).ThenBy(g => g.Key != primary).FirstOrDefault()?.Key;
    }

    /// <summary>Aplica cada paso a una copia y, al final, devuelve la diferencia.</summary>
    private sealed class Work(Architecture source, NetworkChoices c, string? only = null)
    {
        private Architecture _a = source.Clone();
        private ArchIndex _ix = new(source);
        private readonly List<string> _assumptions = [],
            _questions = [];
        private Node? _firewall;

        private bool Old(string id) => source.Find(id) is not null;

        public Proposal Run()
        {
            Refresh();
            if (only is not null)
            {
                Region(only);
                return Difference();
            }
            AddressPlanner.Assign(_a, _a.Nodes.Select(n => n.Id).ToHashSet());
            Refresh();
            var loose = _a.Nodes.Where(n => Loose(_ix, n)).Select(n => n.Id).ToList();
            var paas = Services();
            if (loose.Count > 0 || paas.Any(n => Step(n, false) is { } s && (!s.Changes.IsEmpty || s.Steps.Any(x => x.State == StepState.Blocked))))
            {
                if (!_ix.Has("vnet"))
                    Vnet("vnet-principal", [.. loose.Select(id => _a.Find(id)!), .. paas], c.Range, MainRegion(_ix));
                if (c.Hub)
                    Hub();
                Regions(false);
                if (c.Exit == NetworkExit.Firewall)
                    Firewall();
                // El balanceador va donde estén los equipos que reparte.
                foreach (var id in loose.OrderBy(id => _a.Find(id)!.Service == "loadBalancer"))
                    Put(_a.Find(id)!);
                foreach (var n in Services())
                    Apply(n, false);
                Reach();
                // El acceso público se cierra cuando ya están todos los caminos privados.
                CloseTogether();
                foreach (var n in Services())
                    Apply(n, true);
                Rules();
                Tidy();
            }
            else
            {
                if (c.Hub && _ix.Has("vnet"))
                    Hub();
                Reach();
            }
            return Difference();
        }

        private void Refresh() => _ix = new(_a);

        // Quien llama va primero: así su VNet ya se conoce al dar entrada privada a lo que usa.
        private List<Node> Services() =>
            [.. _a.Nodes.Where(n => ServiceCatalog.Find(n.Service)?.IsGroup != true).OrderBy(n => _ix.LinksOf(n, LinkKind.Traffic).Any(l => l.To == n.Id))];

        private (Proposal Changes, IReadOnlyList<NetworkStep> Steps)? Step(Node n, bool close)
        {
            var at = Where(n);
            return NetworkAdvisor.Partial(
                _ix,
                n,
                at?.Id,
                new(
                    c.Private.Contains(n.Id) || !close && HasEndpoint(n),
                    close && c.Private.Contains(n.Id),
                    c.Exit != NetworkExit.None,
                    at is null ? null : Table(at)
                )
            );
        }

        // ---- otras regiones

        /// <summary>El servicio pedido y su VNet, sin tocar nada más.</summary>
        private void Region(string id)
        {
            // Si estaba en la VNet de otra región, esa integración no se puede desplegar.
            if (_ix.IntegrationLink(_a.Find(id)!) is { } wrong)
            {
                _a.Links.RemoveAll(l => l.Id == wrong.Id);
                Refresh();
            }
            Regions(true);
            if (c.Exit == NetworkExit.Firewall)
                Firewall();
            Apply(_a.Find(id)!, false);
            Reach();
            Rules();
            Tidy();
        }

        /// <summary>Una VNet por cada región que la necesite, no por cada región dibujada.</summary>
        private void Regions(bool join)
        {
            foreach (var (region, services) in Missing(_ix))
            {
                List<Node> mine = only is null ? services : [.. services.Where(n => n.Id == only)];
                if (mine.Count == 0)
                    continue;
                var others = Spokes(_ix);
                var hub = Central(_ix);
                var wan = _ix.Of("vnet").Select(v => _ix.HubOf(v)?.Hub).FirstOrDefault(h => h is not null);
                _assumptions.Add(
                    $"vnet-{region} hace falta porque {Why(_ix, region, mine)}. El tráfico entre regiones se cobra y tarda más que dentro de una."
                );
                var v = Vnet("vnet-" + region, mine, null, region);
                if (wan is not null)
                    Peer(_a.Find(wan.Id)!, v);
                else if (hub is not null && (c.Hub || _ix.Peers(_a.Find(hub.Id)!).Any()))
                    Peer(_a.Find(hub.Id)!, v);
                else if (join && others.Count == 1)
                    Peer(_a.Find(others[0].Id)!, v);
            }
        }

        private void Peer(Node from, Node to) => Join(LinkKind.Peering, from, to, ("allowForwardedTraffic", "true"));

        /// <summary>El peering no es transitivo: entre dos VNets de un mismo centro, algo tiene que reenviar el tráfico.</summary>
        private bool Connected(Node one, Node other) =>
            _ix.Peers(one).Any(p => p.Vnet == other)
            || _ix.HubOf(one)?.Hub is { } a && _ix.HubOf(other)?.Hub is { } b && _ix.HubsWith(a).Contains(b)
            || _ix.Peers(one)
                .Select(p => p.Vnet)
                .Intersect(_ix.Peers(other).Select(p => p.Vnet))
                .Any(h => _ix.Descendants(h).Any(n => n.Service == "azureFirewall"));

        /// <summary>Lo dibujado entre dos VNets necesita que estén conectadas y que quien llama resuelva el nombre privado.</summary>
        private void Reach()
        {
            foreach (var l in _a.Links.Where(l => l.Kind is LinkKind.Traffic or LinkKind.AgentTool && (only is null || l.From == only)).ToList())
            {
                if (_ix.Node(l.From) is not { } from || _ix.Node(l.To) is not { } drawn || Inside(from) is not { } here)
                    continue;
                var to = _ix.Host(drawn);
                var endpoints = _ix.PrivateEndpointsOf(to).Where(p => _ix.Vnet(p) is not null).ToList();
                if (
                    (
                        _ix.Subnet(to) is not null
                            ? _ix.Vnet(to)
                            : endpoints.Select(_ix.Vnet).FirstOrDefault(v => v == here) ?? endpoints.Select(_ix.Vnet).FirstOrDefault()
                    )
                    is not { } there
                )
                    continue;
                if (there != here && !Connected(here, there))
                    Peer(there, here);
                if (_ix.Subnet(to) is not null)
                    continue;
                var resolver = NetworkAdvisor.Resolver(_ix, here);
                var known = _ix.Linked(resolver, LinkKind.DnsLink, "privateDnsZone").Select(z => z.Get("zoneName")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var zone in endpoints.SelectMany(p => _ix.Linked(p, LinkKind.DnsLink, "privateDnsZone")).Distinct().ToList())
                    // Una VNet no admite dos zonas con el mismo nombre.
                    if (known.Add(zone.Get("zoneName")))
                        Join(LinkKind.DnsLink, zone, resolver);
            }
        }

        /// <summary>La VNet desde la que sale.</summary>
        private Node? Inside(Node n) =>
            _ix.Subnet(n) is not null ? _ix.Vnet(n)
            : _ix.IntegrationSubnet(n) is { } s ? _ix.Vnet(s)
            : _ix.Subnet(_ix.Host(n)) is { } h ? _ix.Vnet(h)
            : null;

        /// <summary>Un NSG, una tabla de rutas o un NAT Gateway solo valen para la región de su VNet.</summary>
        private void Tidy()
        {
            foreach (var n in _a.Nodes.Where(n => !Old(n.Id) && n.Service is ("nsg" or "routeTable" or "natGateway")).ToList())
            {
                var subnet = _ix.Linked(n, LinkKind.Association, "subnet").FirstOrDefault();
                if (subnet is null && n.Service == "routeTable")
                    _a.Nodes.Remove(n);
                else if (subnet is not null && _ix.Vnet(subnet) is { } v && _ix.Region(v) is { } region && _ix.Region(n) != region)
                    n.Props["region"] = region;
            }
            Refresh();
        }

        /// <summary>Casi siempre se pueden cerrar todos, y comprobarlo de una vez es mucho más rápido. Si algo se cortara, se mira uno a uno.</summary>
        private void CloseTogether()
        {
            var after = _a.Clone();
            foreach (var n in after.Nodes.Where(n => c.Private.Contains(n.Id) && ServiceCatalog.Find(n.Service)?.Prop("publicNetworkAccess") is not null))
                if (_ix.PrivateEndpointsOf(_a.Find(n.Id)!).Any(p => _ix.Subnet(p) is not null))
                    n.Props["publicNetworkAccess"] = "disabled";
            if (NetworkAdvisor.Broken(_a, after).Count > 0)
                return;
            _a = after;
            Refresh();
        }

        private bool HasEndpoint(Node n) => _ix.PrivateEndpointsOf(n).Any();

        private void Apply(Node n, bool close)
        {
            if (Step(_a.Find(n.Id)!, close) is not { } s)
                return;
            if (!s.Changes.IsEmpty)
            {
                if (s.Changes.Set.Any(x => x is { Key: "groupId", Value: "blob" }))
                    _assumptions.Add($"{n.Name}: entrada privada solo para Blob. Si usas archivos, colas o tablas, cada uno necesita su private endpoint.");
                _a = ProposalApplier.Apply(_a, s.Changes, arrange: false).Result;
                Refresh();
            }
            if (close)
                foreach (var b in s.Steps.Where(x => x.State == StepState.Blocked))
                    _questions.Add(b.Detail.StartsWith(n.Name, StringComparison.Ordinal) ? b.Detail : $"{n.Name}: {b.Detail}");
        }

        // ---- piezas
        private Node Add(string service, string name, string? parent, params (string Key, string Value)[] props)
        {
            var node = new Node
            {
                Id = _a.NewId(service.ToLowerInvariant()),
                Service = service,
                Name = name,
                Parent = parent,
            };
            foreach (var (k, v) in props)
                node.Props[k] = v;
            _a.Nodes.Add(node);
            Refresh();
            return node;
        }

        private void Join(LinkKind kind, Node from, Node to, params (string Key, string Value)[] props)
        {
            _a.Links.Add(
                new()
                {
                    Id = _a.NewId(kind.ToString().ToLowerInvariant()),
                    Kind = kind,
                    From = from.Id,
                    To = to.Id,
                    Props = props.ToDictionary(p => p.Key, p => p.Value),
                }
            );
            Refresh();
        }

        private string? Beside(Node n, string service) => _ix.Ancestors(n).FirstOrDefault(p => ServiceCatalog.CanContain(p.Service, service))?.Id;

        private Node Vnet(string name, List<Node> near, string? range, string? region)
        {
            var home = near.Where(n => region is null || _ix.Region(n) == region)
                .Select(n => Beside(n, "vnet"))
                .OfType<string>()
                .GroupBy(p => p)
                .MaxBy(g => g.Count())
                ?.Key;
            var v = Add("vnet", name, home);
            if (region is not null)
                v.Props["region"] = region;
            if (range is not null && RangeError(source, range) is null)
                v.Props["addressSpace"] = range.Trim();
            AddressPlanner.Assign(_a, new HashSet<string> { v.Id });
            Refresh();
            return v;
        }

        private void Hub()
        {
            // Una Virtual WAN ya es el centro.
            if (_ix.Has("virtualHub"))
                return;
            var hub = Central(_ix) ?? Vnet("vnet-hub", [.. _ix.Of("vnet")], null, _ix.Of("vnet").Select(_ix.Region).FirstOrDefault(r => r is not null));
            foreach (var spoke in _ix.Of("vnet").Where(v => v != hub && _ix.Peers(v).All(p => p.Vnet != hub)).ToList())
                Join(LinkKind.Peering, hub, spoke, ("allowForwardedTraffic", "true"));
        }

        private Node? Subnet(Node vnet, string name, int prefix)
        {
            var taken = _ix.Children(vnet).Where(s => s.Service == "subnet").Select(_ix.Prefix).OfType<Cidr>().ToList();
            if (Cidr.FirstFree(_ix.AddressSpace(vnet), taken, prefix) is { } free)
                return Add("subnet", name, vnet.Id, ("prefix", free.ToString()), ("defaultOutboundAccess", "disabled"));
            _questions.Add($"{vnet.Name} no tiene libre un rango /{prefix} para {name}. ¿Se puede ampliar?");
            return null;
        }

        private void Firewall()
        {
            if (_ix.Has("virtualHub"))
                return;
            var fw = _ix.Of("azureFirewall").FirstOrDefault();
            if (fw is null)
            {
                if ((Central(_ix) ?? _ix.Of("vnet").FirstOrDefault()) is not { } at || Subnet(at, "AzureFirewallSubnet", 26) is not { } s)
                    return;
                fw = Add(
                    "azureFirewall",
                    "afw-" + at.Name,
                    s.Id,
                    ("sku", "Standard"),
                    ("zoneRedundant", "true"),
                    ("publicIp", "true"),
                    ("threatIntel", "deny")
                );
                _assumptions.Add(
                    "Se añade un Azure Firewall, que tiene un coste mensual alto. Solo deja pasar lo dibujado: añade los destinos de Internet que necesites."
                );
            }
            else if (_ix.Subnet(fw) is null)
                Put(fw);
            if (_ix.IpOf(fw) is not { } ip)
                return;
            _firewall = _a.Find(fw.Id);
            var home = _ix.Vnet(fw)!;
            // Las VNets que se acaban de crear también salen por él.
            foreach (var v in _ix.Of("vnet").Where(v => !Old(v.Id) && v != home && !Connected(v, home)).ToList())
                Peer(home, v);
            foreach (var v in _ix.Of("vnet").Where(v => Exits(v)).ToList())
                if (Table(v) is null)
                {
                    var name = _ix.Region(v) == _ix.Region(home) ? "rt-salida" : "rt-salida-" + _ix.Region(v);
                    var t = Add("routeTable", name, Beside(v, "routeTable"), ("routes", $"0.0.0.0/0 VirtualAppliance {Cidr.Ip(ip)}"));
                    if (_ix.Region(v) is { } region && _ix.Region(t) != region)
                        t.Props["region"] = region;
                    Refresh();
                }
        }

        private bool Exits(Node vnet) =>
            _firewall is { } fw && _ix.Vnet(_ix.Node(fw.Id)!) is { } home && (vnet == home || _ix.Peers(vnet).Any(p => p.Vnet == home));

        /// <summary>La tabla de rutas hacia el firewall de la región de la VNet. Azure no admite una de otra región.</summary>
        private string? Table(Node vnet) =>
            Exits(vnet) && _ix.IpOf(_ix.Node(_firewall!.Id)!) is { } ip
                ? _ix.Of("routeTable")
                    .FirstOrDefault(t =>
                        _ix.Region(t) == _ix.Region(vnet) && RuleText.Routes(t.Get("routes")).Rules.Any(r => r.Prefix.Prefix == 0 && r.Ip == Cidr.Ip(ip))
                    )
                    ?.Id
                : null;

        /// <summary>
        /// Lo que necesita una subnet va a una VNet de su región. Un servicio que solo recibe un private endpoint, a la de quien lo llama:
        /// el endpoint va en la región de su VNet, aunque el servicio esté en otra.
        /// </summary>
        private Node? Where(Node n)
        {
            var hub = Central(_ix);
            if (Gateways.Contains(n.Service) && hub is not null)
                return hub;
            var spokes = Spokes(_ix);
            var region = _ix.Region(n);
            if (Inside(n) is { } inside)
                return inside;
            var bound = Bound(_ix, n);
            if (!bound && _ix.PrivateEndpointsOf(n).Select(_ix.Vnet).FirstOrDefault(v => v is not null) is { } mine)
                return mine;
            var near = Links(n).Select(x => Home(x.Other)).OfType<Node>().Distinct().ToList();
            var local = spokes.Where(v => _ix.Region(v) == region).ToList();
            if (bound && region is not null && spokes.All(v => _ix.Region(v) is not null))
                return local.Count == 1 ? local[0]
                    : local.Intersect(near).ToList() is [var both] ? both
                    : null;
            if (
                !bound
                && Links(n)
                    .Where(x => x.Calls)
                    .Select(x => Home(x.Other))
                    .OfType<Node>()
                    .GroupBy(v => v)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => _ix.Region(g.Key) != region)
                    .FirstOrDefault()
                    is { } callers
            )
                return callers.Key;
            return near.Count == 1 && _ix.Region(near[0]) == region ? near[0]
                : local.Count == 1 ? local[0]
                : near.Count == 1 ? near[0]
                : spokes.Count == 1 ? spokes[0]
                : null;
        }

        /// <summary>Con quién habla, también a través de lo que ejecuta: a un modelo se llega por su cuenta.</summary>
        private IEnumerable<(Node Other, bool Calls)> Links(Node n) =>
            _ix.Children(n)
                .Where(k => _ix.Host(k) == n)
                .Prepend(n)
                .SelectMany(k =>
                    _ix.LinksOf(k, LinkKind.Traffic)
                        .Concat(_ix.LinksOf(k, LinkKind.AgentTool))
                        .Select(l => (Other: _ix.Node(l.From == k.Id ? l.To : l.From)!, Calls: l.To == k.Id))
                )
                .Where(x => _ix.Host(x.Other) != n)
                .DistinctBy(x => (x.Other.Id, x.Calls));

        /// <summary>La VNet donde está o donde va a estar.</summary>
        private Node? Home(Node n) =>
            Inside(n)
            ?? (
                Bound(_ix, n) && _ix.Region(n) is { } region && Spokes(_ix).Where(v => _ix.Region(v) == region).ToList() is [var one]
                    ? one
                    : _ix.PrivateEndpointsOf(_ix.Host(n)).Select(_ix.Vnet).FirstOrDefault(v => v is not null)
            );

        /// <summary>Da subnet a un recurso que tiene que vivir en una.</summary>
        private void Put(Node n)
        {
            if (_ix.Subnet(n) is not null)
                return;
            if (n.Service == "privateLinkService")
            {
                _questions.Add($"¿En qué subnet va {n.Name}? Necesita una con las network policies de Private Link Service desactivadas.");
                return;
            }
            if (Where(n) is not { } vnet)
            {
                _questions.Add($"¿En qué VNet va {n.Name}?");
                return;
            }
            var def = ServiceCatalog.Get(n.Service);
            if (Shared(n, vnet) is { } ready)
            {
                Move(n, ready);
                return;
            }
            var prefix = NetworkProfiles.Of(n.Service, NetKind.Injection).Select(m => m.RecommendedPrefix ?? m.MinPrefix).FirstOrDefault()
                ?? (n.Service == "aks" ? 24 : 27);
            var name = def.SubnetName ?? (n.Service == "privateEndpoint" ? "snet-private-endpoints" : "snet-" + n.Name);
            if (Subnet(vnet, name, prefix) is not { } subnet)
                return;
            Move(n, subnet);
            if (n.Service == "applicationGateway" && !_ix.LinksOf(n, LinkKind.Traffic).Any(l => l.To == n.Id))
                _questions.Add($"¿Quién entra por {n.Name}? Dibuja esa conexión: su NSG solo deja pasar lo dibujado.");
            // Azure no admite un NSG en la subnet del firewall ni lo recomienda en la de los gateways.
            if (def.SubnetName is not null && n.Service != "bastion")
                return;
            if (n.Service == "privateEndpoint")
                subnet.Props["privateEndpointPolicies"] = "nsg";
            Join(LinkKind.Association, Add("nsg", "nsg-" + (n.Service == "privateEndpoint" ? "private-endpoints" : n.Name), Beside(vnet, "nsg")), subnet);
            if (Compute.Contains(n.Service))
                Exit(subnet, vnet);
        }

        private Node? Shared(Node n, Node vnet)
        {
            var subnets = _ix.Children(vnet).Where(s => s.Service == "subnet").ToList();
            return n.Service switch
            {
                _ when ServiceCatalog.Get(n.Service).SubnetName is { } reserved => subnets.FirstOrDefault(s =>
                    s.Name.Equals(reserved, StringComparison.OrdinalIgnoreCase)
                ),
                "privateEndpoint" => subnets.FirstOrDefault(s =>
                    _ix.Children(s).ToList() is { Count: > 0 } kids
                    && kids.All(k => k.Service == "privateEndpoint")
                    && string.IsNullOrWhiteSpace(s.Get("delegation"))
                ),
                "loadBalancer" => _ix.LinksOf(n, LinkKind.Traffic)
                    .Where(l => l.From == n.Id)
                    .Select(l => _ix.Subnet(_ix.Host(_ix.Node(l.To)!)))
                    .FirstOrDefault(s => s is not null && _ix.Vnet(s) == vnet),
                _ => null,
            };
        }

        private void Move(Node n, Node subnet)
        {
            _a.Find(n.Id)!.Parent = subnet.Id;
            Refresh();
            if (n.Service != "privateEndpoint")
                return;
            ConnectAdvisor.Complete(_a, [n.Id]);
            Refresh();
        }

        private void Exit(Node subnet, Node vnet)
        {
            if (c.Exit == NetworkExit.None)
                return;
            if (Table(vnet) is { } table)
            {
                Join(LinkKind.Association, _a.Find(table)!, subnet);
                return;
            }
            if (c.Exit == NetworkExit.Firewall)
                return;
            var nat = _ix.Children(vnet).Select(s => _ix.Associated(s, "natGateway")).FirstOrDefault(x => x is not null);
            Join(
                LinkKind.Association,
                nat ?? Add("natGateway", "nat-" + vnet.Name, Beside(vnet, "natGateway"), ("sku", "StandardV2"), ("zoneRedundant", "true")),
                subnet
            );
        }

        /// <summary>Reglas de los NSG y del firewall nuevos. Los que ya había no se tocan.</summary>
        private void Rules()
        {
            foreach (
                var id in _a
                    .Nodes.Where(n => RuleAdvisor.Guards(n) && (!Old(n.Id) || n.Service == "azureFirewall" && _firewall is not null))
                    .Select(n => n.Id)
                    .ToList()
            )
            {
                var advice = RuleAdvisor.For(_a, id);
                if (advice.Proposal is not { } p)
                    continue;
                _a = ProposalApplier.Apply(_a, p, arrange: false).Result;
                Refresh();
                if (!Old(id))
                    _assumptions.AddRange(advice.Notes.Skip(advice.Notes is [var first, ..] && first.StartsWith("El resto", StringComparison.Ordinal) ? 1 : 0));
            }
        }

        // ---- resultado
        // Un enlace nuevo puede reutilizar el identificador de uno que se quita.
        private static bool Same(Link a, Link b) => (a.Id, a.From, a.To) == (b.Id, b.From, b.To);

        private Proposal Difference()
        {
            var p = new Proposal
            {
                Summary = only is null ? "Red preparada a partir de los servicios dibujados." : $"VNet en la región de {source.Find(only)!.Name}.",
                Remove = [.. source.Links.Where(l => !_a.Links.Exists(x => Same(x, l))).Select(l => l.Id)],
            };
            foreach (var n in _a.Nodes)
            {
                var old = source.Find(n.Id);
                if (old is null)
                    p.Add.Add(
                        new()
                        {
                            Id = n.Id,
                            Service = n.Service,
                            Name = n.Name,
                            Parent = n.Parent ?? "",
                        }
                    );
                else if (old.Parent != n.Parent)
                    Set(p, n.Id, "parent", n.Parent ?? "");
                foreach (var (k, v) in n.Props.Where(x => old?.Get(x.Key) != x.Value))
                    Set(p, n.Id, k, v);
            }
            foreach (var l in _a.Links)
                if (source.Links.FirstOrDefault(o => Same(o, l)) is { } old)
                    foreach (var (k, v) in l.Props.Where(x => old.Get(x.Key) != x.Value))
                        Set(p, l.Id, k, v);
                else
                    p.Connect.Add(
                        new()
                        {
                            Kind = l.Kind.ToString(),
                            From = l.From,
                            To = l.To,
                            Props = [.. l.Props.Select(x => new Kv { Key = x.Key, Value = x.Value })],
                        }
                    );
            if (p.Add.Any(n => n.Service == "natGateway"))
                _assumptions.Insert(0, "Se añade un NAT Gateway, que tiene coste.");
            var open = Candidates(source).Where(n => !c.Private.Contains(n.Id)).Select(n => n.Name).ToList();
            if (only is null && open.Count > 0 && !p.IsEmpty)
                _assumptions.Add($"Mantienen su acceso público: {string.Join(", ", open)}.");
            p.Assumptions = [.. _assumptions.Distinct()];
            p.Questions = [.. _questions.Distinct()];
            return p;
        }

        private static void Set(Proposal p, string id, string key, string value) =>
            p.Set.Add(
                new()
                {
                    Id = id,
                    Key = key,
                    Value = value,
                }
            );
    }
}
