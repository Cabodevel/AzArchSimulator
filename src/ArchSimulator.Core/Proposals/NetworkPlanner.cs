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

    /// <summary>Aplica cada paso a una copia y, al final, devuelve la diferencia.</summary>
    private sealed class Work(Architecture source, NetworkChoices c)
    {
        private Architecture _a = source.Clone();
        private ArchIndex _ix = new(source);
        private readonly List<string> _assumptions = [],
            _questions = [];
        private string? _table;

        private bool Old(string id) => source.Find(id) is not null;

        public Proposal Run()
        {
            Refresh();
            AddressPlanner.Assign(_a, _a.Nodes.Select(n => n.Id).ToHashSet());
            Refresh();
            var loose = _a.Nodes.Where(Loose).Select(n => n.Id).ToList();
            var paas = Services();
            if (loose.Count > 0 || paas.Any(n => Step(n, false) is { } s && (!s.Changes.IsEmpty || s.Steps.Any(x => x.State == StepState.Blocked))))
            {
                if (!_ix.Has("vnet"))
                    Vnet("vnet-principal", [.. loose.Select(id => _a.Find(id)!), .. paas], c.Range);
                if (c.Hub)
                    Hub();
                if (c.Exit == NetworkExit.Firewall)
                    Firewall();
                // El balanceador va donde estén los equipos que reparte.
                foreach (var id in loose.OrderBy(id => _a.Find(id)!.Service == "loadBalancer"))
                    Put(_a.Find(id)!);
                foreach (var n in Services())
                    Apply(n, false);
                // El acceso público se cierra cuando ya están todos los caminos privados.
                CloseTogether();
                foreach (var n in Services())
                    Apply(n, true);
                Rules();
            }
            else if (c.Hub && _ix.Has("vnet"))
                Hub();
            return Difference();
        }

        private void Refresh() => _ix = new(_a);

        // Quien llama va primero: así su VNet ya se conoce al dar entrada privada a lo que usa.
        private List<Node> Services() =>
            [.. _a.Nodes.Where(n => ServiceCatalog.Find(n.Service)?.IsGroup != true).OrderBy(n => _ix.LinksOf(n, LinkKind.Traffic).Any(l => l.To == n.Id))];

        private bool Loose(Node n) =>
            ServiceCatalog.Find(n.Service) is { Placement: Placement.Injected } d
            && d.Parents?.Contains("subnet") == true
            && _ix.Subnet(n) is null
            && _ix.Ancestor(n, "virtualHub") is null
            // A los que exigen una subnet delegada ya los coloca su propio patrón.
            && !NetworkProfiles.Of(n.Service, NetKind.Injection).Any(m => m.Delegation is not null);

        private (Proposal Changes, IReadOnlyList<NetworkStep> Steps)? Step(Node n, bool close) =>
            NetworkAdvisor.Partial(
                _ix,
                n,
                Where(n)?.Id,
                new(c.Private.Contains(n.Id) || !close && HasEndpoint(n), close && c.Private.Contains(n.Id), c.Exit != NetworkExit.None, _table)
            );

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
                foreach (var pe in s.Changes.Set.Where(x => x is { Key: "groupId", Value: "blob" }))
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

        private Node Vnet(string name, List<Node> near, string? range)
        {
            var region = near.Select(_ix.Region).OfType<string>().GroupBy(r => r).MaxBy(g => g.Count())?.Key;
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

        private Node? Central() =>
            _ix.Of("vnet").FirstOrDefault(v => _ix.Descendants(v).Any(n => n.Service == "azureFirewall"))
            ?? _ix.Of("vnet").FirstOrDefault(v => v.Name.Contains("hub", StringComparison.OrdinalIgnoreCase));

        private void Hub()
        {
            // Una Virtual WAN ya es el centro.
            if (_ix.Has("virtualHub"))
                return;
            var hub = Central() ?? Vnet("vnet-hub", [.. _ix.Of("vnet")], null);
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
                if ((Central() ?? _ix.Of("vnet").FirstOrDefault()) is not { } at || Subnet(at, "AzureFirewallSubnet", 26) is not { } s)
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
            var hop = Cidr.Ip(ip);
            _table = _ix.Of("routeTable").FirstOrDefault(t => RuleText.Routes(t.Get("routes")).Rules.Any(r => r.Prefix.Prefix == 0 && r.Ip == hop))?.Id
                ?? Add("routeTable", "rt-salida", Beside(_ix.Vnet(fw)!, "routeTable"), ("routes", $"0.0.0.0/0 VirtualAppliance {hop}")).Id;
        }

        /// <summary>La VNet de aquello con lo que habla o, si no, la única donde se trabaja.</summary>
        private Node? Where(Node n)
        {
            var hub = Central();
            var all = _ix.Of("vnet").ToList();
            if (Gateways.Contains(n.Service) && hub is not null)
                return hub;
            Node? Of(Node x) =>
                _ix.Vnet(x)
                ?? (_ix.IntegrationSubnet(x) is { } s ? _ix.Vnet(s) : _ix.PrivateEndpointsOf(x).Select(_ix.Vnet).FirstOrDefault(v => v is not null));
            if (Of(n) is { } mine)
                return mine;
            var near = _ix.LinksOf(n, LinkKind.Traffic)
                .Select(l => _ix.Node(l.From == n.Id ? l.To : l.From))
                .OfType<Node>()
                .Select(Of)
                .OfType<Node>()
                .Distinct()
                .ToList();
            var region = _ix.Region(n);
            var spokes = all.Where(v => v != hub || all.Count == 1).ToList();
            if (near.Count == 1 && _ix.Region(near[0]) == region)
                return near[0];
            var local = spokes.Where(v => _ix.Region(v) == region).ToList();
            return local.Count == 1 ? local[0]
                : near.Count == 1 ? near[0]
                : spokes.Count == 1 ? spokes[0]
                : null;
        }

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
            if (_table is not null)
            {
                Join(LinkKind.Association, _a.Find(_table)!, subnet);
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
                    .Nodes.Where(n => RuleAdvisor.Guards(n) && (!Old(n.Id) || n.Service == "azureFirewall" && _table is not null))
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
                    _assumptions.AddRange(advice.Notes.Skip(advice.Notes[0].StartsWith("El resto", StringComparison.Ordinal) ? 1 : 0));
            }
        }

        // ---- resultado
        private Proposal Difference()
        {
            var p = new Proposal { Summary = "Red preparada a partir de los servicios dibujados." };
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
                if (source.Links.FirstOrDefault(o => o.Id == l.Id) is { } old)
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
            if (open.Count > 0 && !p.IsEmpty)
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
