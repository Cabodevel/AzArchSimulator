using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Core.Proposals;

public enum StepState
{
    Done,
    Missing,

    /// <summary>No se puede hacer con lo declarado. El detalle dice por qué.</summary>
    Blocked,
}

public sealed record NetworkStep(string Title, StepState State, string Detail);

/// <summary>Lo que recomienda Microsoft para un servicio y lo que ya cumple el diseño.</summary>
/// <param name="Vnets">VNets entre las que elegir cuando no se deduce cuál. Vacío si no hace falta.</param>
/// <param name="Proposal">Lo que falta, listo para revisar. Null si no hay nada que aplicar.</param>
public sealed record NetworkAdvice(Node Node, string Pattern, string Url, IReadOnlyList<NetworkStep> Steps, IReadOnlyList<Node> Vnets, Proposal? Proposal)
{
    public bool Complete => Steps.All(s => s.State == StepState.Done);
}

/// <summary>Qué parte del patrón se prepara.</summary>
/// <param name="Endpoint">Dar entrada privada.</param>
/// <param name="Close">Cerrar el acceso público si ya hay camino privado.</param>
/// <param name="Exit">Definir por dónde sale a Internet lo que se integra.</param>
/// <param name="Via">Tabla de rutas por la que sale. Null: la misma salida que el resto de la VNet.</param>
internal sealed record NetworkScope(bool Endpoint = true, bool Close = true, bool Exit = true, string? Via = null);

/// <summary>Patrón de red que recomienda Microsoft para cada servicio, y los cambios que faltan para cumplirlo.</summary>
public static class NetworkAdvisor
{
    private const string L = "https://learn.microsoft.com/azure/";

    public static List<NetworkAdvice> All(Architecture a)
    {
        var ix = new ArchIndex(a);
        return [.. a.Nodes.Select(n => Advise(a, ix, n, null)).OfType<NetworkAdvice>().OrderBy(x => x.Complete)];
    }

    public static NetworkAdvice? For(Architecture a, string nodeId, string? vnetId = null)
    {
        var ix = new ArchIndex(a);
        return ix.Node(nodeId) is { } n ? Advise(a, ix, n, vnetId) : null;
    }

    /// <summary>
    /// Qué modos recomendar cuando el servicio admite varios. Criterio de arquitectura: es el sitio donde cambiarlo.
    /// Private endpoint e integración separan entrada y salida, y se pueden añadir a un recurso ya creado.
    /// La inyección da una sola red para todo, pero en API Management Premium v2, PostgreSQL y MySQL solo se elige al crear.
    /// </summary>
    /// <param name="injected">Ya está dentro de una subnet: se respeta.</param>
    /// <param name="needsVnet">Llama a otros recursos.</param>
    private static NetKind[] PreferredModes(Node n, bool injected, bool needsVnet, HashSet<NetKind> admitted)
    {
        if (injected)
            return [NetKind.Injection];
        // El entorno de Container Apps vive en su subnet, y lo que no tiene Private Link solo es privado dentro de una.
        if (admitted.Contains(NetKind.Injection) && (n.Service == "containerApps" || !admitted.Contains(NetKind.PrivateEndpoint)))
            return [NetKind.Injection];
        var outbound = needsVnet && NetworkProfiles.Of(n.Service, NetKind.Integration).Any();
        return [.. new[] { NetKind.PrivateEndpoint }.Where(_ => PrivateLink(n)), .. new[] { NetKind.Integration }.Where(_ => outbound)];
    }

    private static bool PrivateLink(Node n) => ServiceCatalog.Find(n.Service) is { PrivateDnsZones.Length: > 0 };

    private static NetworkAdvice? Advise(Architecture a, ArchIndex ix, Node n, string? vnetId)
    {
        if (Build(a, ix, n, vnetId, new()) is not { } b)
            return null;
        if (vnetId is null && Elsewhere(ix, n) is { } why)
            return new(
                n,
                Pattern(b.Modes),
                L + "virtual-network/virtual-network-peering-overview",
                [new(OtherRegion, StepState.Missing, why)],
                [],
                NetworkPlanner.InRegion(a, n.Id) is { IsEmpty: false } p ? p : null
            );
        var url = NetworkProfiles.All.GetValueOrDefault(n.Service, []).FirstOrDefault(m => b.Modes.Contains(m.Kind))?.Url
            ?? L + "private-link/private-endpoint-overview";
        return new(n, Pattern(b.Modes), url, b.Work.Steps, b.Work.WantsVnet ? b.Choices : [], b.Work.Finish());
    }

    /// <summary>Lo que falta para la parte pedida del patrón. Null si el servicio no tiene ninguno.</summary>
    internal static (Proposal Changes, IReadOnlyList<NetworkStep> Steps)? Partial(ArchIndex ix, Node n, string? vnetId, NetworkScope scope) =>
        Build(ix.Arch, ix, n, vnetId, scope) is { } b ? (b.Work.Changes, b.Work.Steps) : null;

    /// <summary>Servicios a los que se llega por un private endpoint de otra región. Está permitido, pero conviene saberlo.</summary>
    public static List<(Node Service, string Text)> CrossRegion(Architecture a)
    {
        var ix = new ArchIndex(a);
        var crossing = new List<(Node Service, string Text)>();
        foreach (var pe in ix.Of("privateEndpoint"))
        {
            if (
                ix.PrivateEndpointTarget(pe) is not { } to
                || ix.Vnet(pe) is not { } vnet
                || ServiceCatalog.Find(to.Service)?.Props.Any(p => p.Key == "region") != true
            )
                continue;
            if (ix.Region(to) is not { } there || ix.Region(vnet) is not { } here || there == here)
                continue;
            crossing.Add(
                (
                    to,
                    $"{to.Name} está en {RegionCatalog.NameOf(there)} y se llega a él por {pe.Name}, en {vnet.Name} ({RegionCatalog.NameOf(here)}). "
                        + "Azure lo permite sin peering: solo el private endpoint tiene que estar en la región de su VNet. El tráfico entre regiones se cobra y tarda más."
                )
            );
        }
        return crossing;
    }

    /// <summary>Paso de quien necesita una subnet y no tiene ninguna VNet en su región.</summary>
    internal const string OtherRegion = "VNet en su región";

    /// <summary>¿Le falta la subnet que exige su patrón? Solo si su plan la admite.</summary>
    internal static bool NeedsSubnet(ArchIndex ix, Node n) =>
        Modes(ix, n) is { } modes
        && ix.Subnet(n) is null
        && ix.IntegrationLink(n) is null
        && modes.Any(m => m != NetKind.PrivateEndpoint && NetworkSupport.Resolve(n, m).State == NetState.Supported);

    /// <summary>Por qué no le vale ninguna de las VNets que hay. Null si le vale alguna o no la necesita.</summary>
    private static string? Elsewhere(ArchIndex ix, Node n)
    {
        if (ix.Region(n) is not { } region)
            return null;
        var place = RegionCatalog.NameOf(region);
        if (ix.IntegrationLink(n) is { } link)
            // La integración puede ser de la plataforma que lo ejecuta: se arregla en ella.
            return
                (link.From == n.Id || link.To == n.Id)
                && ix.IntegrationSubnet(n) is { } s
                && ix.Vnet(s) is { } used
                && ix.Region(used) is { } other
                && other != region
                ? $"{n.Name} está en {place} y {used.Name} en {RegionCatalog.NameOf(other)}. Azure solo lo integra con una VNet de su región: hace falta otra, conectada por peering."
                : null;
        return NeedsSubnet(ix, n) && ix.Has("vnet") && ix.Of("vnet").All(v => ix.Region(v) is { } r && r != region)
            ? $"{n.Name} está en {place} y ahí no hay ninguna VNet. Azure solo lo integra con una de su región: hace falta otra, conectada por peering."
            : null;
    }

    private static List<NetKind>? Modes(ArchIndex ix, Node n)
    {
        if (ServiceCatalog.Find(n.Service) is not { } def)
            return null;
        var own = NetworkProfiles.All.GetValueOrDefault(n.Service, []);
        var dedicated = def.Placement == Placement.Injected && own.Any(m => m.Delegation is not null);
        if (def.Placement != Placement.Paas && n.Service != "agentService" && !dedicated || own.Length == 0 && !PrivateLink(n))
            return null;
        var injected = ix.Subnet(n) is not null;
        var needsVnet = ix.LinksOf(n, LinkKind.Traffic).Concat(ix.LinksOf(n, LinkKind.AgentTool)).Any(l => l.From == n.Id);
        // La integración de una cuenta de Foundry es la de sus agentes: se recomienda en ellos.
        var hosted = n.Service == "foundryAccount";
        var admitted = Enum.GetValues<NetKind>().Where(k => NetworkSupport.Resolve(n, k).State == NetState.Supported).ToHashSet();
        var modes = PreferredModes(n, injected, needsVnet && !hosted, admitted).ToList();
        if (ix.IntegrationLink(n) is not null && !hosted && !modes.Contains(NetKind.Integration) && !injected)
            modes.Add(NetKind.Integration);
        return modes;
    }

    private static (List<NetKind> Modes, Draft Work, List<Node> Choices)? Build(Architecture a, ArchIndex ix, Node n, string? vnetId, NetworkScope scope)
    {
        if (Modes(ix, n) is not { } modes)
            return null;
        if (!scope.Endpoint)
            modes.Remove(NetKind.PrivateEndpoint);
        if (modes.Count == 0)
            return null;

        var work = new Draft(a, ix, n, scope);
        var (vnet, choices) = PickVnet(ix, n, vnetId, modes.Any(m => m != NetKind.PrivateEndpoint));
        foreach (var mode in modes)
            if (mode == NetKind.PrivateEndpoint)
                Inbound(work, vnet);
            else
                Placement_(work, mode, vnet);
        return (modes, work, choices);
    }

    private static string Pattern(List<NetKind> modes) =>
        modes.Contains(NetKind.Injection) ? "Dentro de una subnet propia"
        : modes.Count > 1 ? "Entrada por private endpoint y salida por integración con la VNet"
        : modes.Contains(NetKind.Integration) ? "Salida por integración con la VNet"
        : "Entrada por private endpoint, sin acceso público";

    /// <summary>La VNet pedida, la que ya usa el servicio, la de quien lo llama o la única que hay. Si quedan varias, las devuelve.</summary>
    private static (Node? Vnet, List<Node> Choices) PickVnet(ArchIndex ix, Node n, string? wanted, bool subnet)
    {
        var all = ix.Of("vnet").ToList();
        if (all.FirstOrDefault(v => v.Id == wanted) is { } asked)
            return (asked, []);
        // Si necesita una subnet, solo valen las VNets de su región.
        if (subnet && all.Where(v => ix.Region(v) == ix.Region(n)).ToList() is { Count: > 0 } local)
            all = local;
        Node? Of(Node x) =>
            (ix.Subnet(x) ?? ix.IntegrationSubnet(x)) is { } s ? ix.Vnet(s) : ix.PrivateEndpointsOf(x).Select(ix.Vnet).FirstOrDefault(v => v is not null);
        if (Of(n) is { } mine)
            return (mine, []);
        var near = ix.LinksOf(n, LinkKind.Traffic)
            .Select(l => ix.Node(l.From == n.Id ? l.To : l.From)!)
            .Select(Of)
            .OfType<Node>()
            .Distinct()
            .Where(v => !subnet || all.Contains(v))
            .ToList();
        return near.Count == 1 ? (near[0], [])
            : all.Count == 1 ? (all[0], [])
            : (null, near.Count > 1 ? near : all);
    }

    /// <summary>Conexiones que llegan antes del cambio y dejarían de hacerlo.</summary>
    internal static List<string> Broken(Architecture before, Architecture after)
    {
        var ix = new ArchIndex(before);
        var (now, then) = (new TraceEngine(ix), new TraceEngine(after));
        return
        [
            .. before
                .Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.From) is not null && ix.Node(l.To) is not null)
                .Where(l => Worse(Try(now, l), Try(then, l)))
                .Select(l => $"{ix.Node(l.From)!.Name} -> {ix.Node(l.To)!.Name}"),
        ];
        static TraceOutcome Try(TraceEngine e, Link l) => e.Trace(new(l.From, l.To, l.Get("protocol") ?? "Tcp", e.PortOf(l, 443))).Outcome;
        // Si faltan datos no se sabe si hoy llega, pero cortarlo seguro sí es empeorar.
        static bool Worse(TraceOutcome before, TraceOutcome after) =>
            before == TraceOutcome.Allowed ? after != TraceOutcome.Allowed : before == TraceOutcome.Indeterminate && after == TraceOutcome.Blocked;
    }

    // ---- entrada
    private static void Inbound(Draft d, Node? vnet)
    {
        var (ix, n) = (d.Ix, d.Node);
        var answer = NetworkSupport.Resolve(n, NetKind.PrivateEndpoint);
        if (answer.State != NetState.Supported)
        {
            d.Block("Private endpoint", NetworkSupport.Explain(n, NetKind.PrivateEndpoint, answer));
            return;
        }
        var pe = ix.PrivateEndpointsOf(n).FirstOrDefault(p => ix.Subnet(p) is not null);
        var peId = pe?.Id;
        if (pe is not null)
            d.Done("Private endpoint", $"{pe.Name}, en {ix.Subnet(pe)!.Name}.");
        else if (d.Vnet(vnet, "Private endpoint") && EndpointSubnet(d, vnet!) is { } subnet)
        {
            peId = d.Add("privateEndpoint", "pe-" + n.Name, subnet);
            d.Set(peId, "approval", "approved");
            if (n.Service is "storage")
                d.Set(peId, "groupId", "blob");
            d.Connect(LinkKind.PrivateEndpoint, peId, n.Id);
            d.Miss("Private endpoint", $"Crea uno en {vnet!.Name}, en una subnet para private endpoints.");
        }
        if (peId is null)
            return;
        Dns(d, pe, peId, (pe is null ? vnet : ix.Vnet(pe))!);

        if (!d.Scope.Close || ServiceCatalog.Find(n.Service)!.Prop("publicNetworkAccess") is null)
            return;
        if (n.Get("publicNetworkAccess") == "disabled")
            d.Done("Acceso público cerrado", "Solo se entra por la red privada.");
        else if (
            d.Breaks([
                .. d.Changes.Set,
                new()
                {
                    Id = n.Id,
                    Key = "publicNetworkAccess",
                    Value = "disabled",
                },
            ]) is
            { Count: > 0 } broken
        )
            d.Block("Acceso público cerrado", $"Al cerrarlo dejarían de funcionar: {string.Join(", ", broken)}. Dales antes un camino privado.");
        else
        {
            d.Set(n.Id, "publicNetworkAccess", "disabled");
            d.Miss("Acceso público cerrado", "Ciérralo: con private endpoint ya no hace falta.");
        }
    }

    /// <summary>Lo que falta para que un endpoint ya conectado se resuelva por DNS. Null si no falta nada o no se sabe.</summary>
    internal static Proposal? Register(ArchIndex ix, Node pe)
    {
        if (ix.PrivateEndpointTarget(pe) is not { } target || !PrivateLink(target))
            return null;
        var d = new Draft(ix.Arch, ix, target, new());
        Dns(d, pe, pe.Id, ix.Vnet(pe));
        if (d.Changes.IsEmpty)
            return null;
        d.Changes.Summary = $"DNS privado de {pe.Name}.";
        return d.Changes;
    }

    /// <param name="vnet">Null si el endpoint aún no está en ninguna.</param>
    private static void Dns(Draft d, Node? pe, string peId, Node? vnet)
    {
        var (ix, n) = (d.Ix, d.Node);
        const string title = "DNS privado";
        if (ix.ZoneFor(n, pe?.Get("groupId")) is not { } name)
        {
            d.Block(title, "Declara la región para saber qué zona privada necesita.");
            return;
        }
        var mine = pe is null ? null : ix.Linked(pe, LinkKind.DnsLink, "privateDnsZone").FirstOrDefault(Fits);
        var zone = mine ?? ix.Of("privateDnsZone").FirstOrDefault(Fits);
        var resolver = vnet is null ? null : Resolver(ix, vnet);
        var linked = resolver is null || zone is not null && ix.Linked(zone, LinkKind.DnsLink, "vnet").Contains(resolver);
        if (mine is not null && linked)
        {
            d.Done(title, $"{mine.Name} registra el endpoint{(resolver is null ? "" : $" y está enlazada a {resolver.Name}")}.");
            return;
        }
        var zoneId = zone?.Id;
        if (zoneId is null)
        {
            zoneId = d.Add("privateDnsZone", name, d.Group(vnet ?? pe!, "privateDnsZone"));
            d.Set(zoneId, "zoneName", name);
        }
        if (mine is null)
            d.Connect(LinkKind.DnsLink, peId, zoneId);
        if (!linked)
            d.Connect(LinkKind.DnsLink, zoneId, resolver!.Id);
        d.Miss(
            title,
            $"{(zone is null ? $"Crea la zona {name}" : $"Usa la zona {zone.Name}")}, registra en ella el endpoint{(resolver is null ? "" : $" y enlázala a {resolver.Name}")}."
        );
        // Una zona de Storage solo sirve a su subrecurso. En los demás vale cualquiera de las del servicio.
        bool Fits(Node z) =>
            n.Service == "storage" && pe?.Get("groupId") is not null
                ? name.Equals(z.Get("zoneName"), StringComparison.OrdinalIgnoreCase)
                : ix.IsZoneOf(n, z.Get("zoneName"));
    }

    /// <summary>La VNet donde se resuelven sus nombres. Con DNS propio, es la del servidor.</summary>
    internal static Node Resolver(ArchIndex ix, Node vnet) =>
        vnet.Get("dnsServers") is { } server
        && ix.Of("dnsResolver", "azureFirewall", "vm")
            .FirstOrDefault(s =>
                s.Id == server || s.Name.Equals(server, StringComparison.OrdinalIgnoreCase) || Cidr.TryIp(server, out var ip) && ix.IpOf(s) == ip
            )
            is { } host
            ? ix.Vnet(host) ?? vnet
            : vnet;

    private static string? EndpointSubnet(Draft d, Node vnet)
    {
        var ix = d.Ix;
        var existing = ix.Children(vnet)
            .FirstOrDefault(s =>
                s.Service == "subnet"
                && string.IsNullOrWhiteSpace(s.Get("delegation"))
                && ix.Prefix(s) is not null
                && ix.Children(s).ToList() is { Count: > 0 } kids
                && kids.All(k => k.Service == "privateEndpoint")
                && !ix.LinksOf(s, LinkKind.VnetIntegration).Any()
            );
        if (existing is not null)
            return existing.Id;
        if (d.NewSubnet(vnet, "snet-private-endpoints", 27, "Private endpoint") is not { } id)
            return null;
        d.Set(id, "privateEndpointPolicies", "nsg");
        d.Nsg(id, vnet, "nsg-private-endpoints");
        return id;
    }

    // ---- salida o inyección
    private static void Placement_(Draft d, NetKind kind, Node? vnet)
    {
        var (ix, n) = (d.Ix, d.Node);
        var title = kind == NetKind.Injection ? "Dentro de la VNet" : "Salida por la VNet";
        var answer = NetworkSupport.Resolve(n, kind);
        if (answer.State != NetState.Supported)
        {
            d.Block(title, NetworkSupport.Explain(n, kind, answer));
            return;
        }
        var link = kind == NetKind.Integration ? ix.IntegrationLink(n) : null;
        var current = kind == NetKind.Injection ? ix.Subnet(n) : ix.IntegrationSubnet(n);
        if (current is not null)
        {
            d.Done(title, $"{n.Name} usa {current.Name}.");
            if (link is not null && answer.Mode is { RouteAllMatters: true } && link.Get("routeAll") != "true")
            {
                d.Set(link.Id, "routeAll", "true");
                d.Miss(
                    "Todo el tráfico por la VNet",
                    "Actívalo para que las rutas, el NSG y la salida controlada se apliquen también hacia direcciones públicas."
                );
            }
            Prepare(d, current, answer.Mode, ix.Vnet(current));
            return;
        }
        if (!d.Vnet(vnet, title))
            return;
        if (kind == NetKind.Integration && ix.Region(n) != ix.Region(vnet!))
        {
            d.Block(title, $"{vnet!.Name} está en otra región. Usa una VNet de la región de {n.Name}.");
            return;
        }
        var mode = answer.Mode;
        var ids = new List<string>();
        for (var i = 0; i < (mode?.Subnets ?? 1); i++)
        {
            var name = "snet-" + n.Name + (i == 0 ? "" : $"-{i + 1}");
            if (d.NewSubnet(vnet!, name, mode?.RecommendedPrefix ?? mode?.MinPrefix ?? 26, title, mode?.MinPrefix) is not { } id)
                return;
            ids.Add(id);
            if (mode?.Delegation is { } to)
                d.Set(id, "delegation", to);
            if (n.Service != "dnsResolver")
                d.Nsg(id, vnet!, "nsg-" + name["snet-".Length..]);
            if (n.Service == "sqlManagedInstance")
                d.Connect(LinkKind.Association, d.Add("routeTable", "rt-" + n.Name, d.Group(vnet!, "routeTable")), id);
            else if (kind == NetKind.Integration || ServiceCatalog.Find(n.Service)!.Placement == Placement.Paas)
                d.Egress(id, vnet!);
        }
        if (kind == NetKind.Injection)
            d.Set(n.Id, "parent", ids[0]);
        else
            foreach (var id in ids)
                d.Connect(LinkKind.VnetIntegration, n.Id, id, mode is { RouteAllMatters: true } ? ("routeAll", "true") : null);
        d.Miss(
            title,
            $"{(kind == NetKind.Injection ? "Colócalo en" : "Intégralo con")} {(ids.Count > 1 ? $"{ids.Count} subnets nuevas" : "una subnet nueva")} de {vnet!.Name}"
                + $"{(mode?.Delegation is { } dl ? $", delegada en {dl}" : "")}, con NSG y salida controlada."
        );
    }

    /// <summary>Completa una subnet existente sin cambiar lo que ya tiene declarado.</summary>
    private static void Prepare(Draft d, Node subnet, NetMode? mode, Node? vnet)
    {
        const string title = "Subnet preparada";
        if (vnet is null)
            return;
        var todo = new List<string>();
        if (mode?.Delegation is { } to && string.IsNullOrWhiteSpace(subnet.Get("delegation")))
        {
            d.Set(subnet.Id, "delegation", to);
            todo.Add("delégala en " + to);
        }
        if (d.Ix.Associated(subnet, "nsg") is null && d.Node.Service != "dnsResolver")
        {
            d.Nsg(subnet.Id, vnet, "nsg-" + subnet.Name);
            todo.Add("asocia un NSG");
        }
        if (d.Node.Service == "sqlManagedInstance")
        {
            if (d.Ix.Associated(subnet, "routeTable") is null)
            {
                d.Connect(LinkKind.Association, d.Add("routeTable", "rt-" + subnet.Name, d.Group(vnet, "routeTable")), subnet.Id);
                todo.Add("asocia una tabla de rutas");
            }
        }
        else if (
            d.Scope.Exit
            && ServiceCatalog.Find(d.Node.Service)!.Placement != Placement.Injected
            && d.Ix.Associated(subnet, "natGateway") is null
            && !Draft.Controlled(d.Ix, subnet)
        )
        {
            d.Egress(subnet.Id, vnet);
            todo.Add("define por dónde sale a Internet");
        }
        if (todo.Count > 0)
            d.Miss(title, $"En {subnet.Name}: {string.Join(", ", todo)}.");
        else
            d.Done(title, $"{subnet.Name} tiene lo que el servicio necesita.");
    }

    /// <summary>Cambios en construcción para un servicio.</summary>
    private sealed class Draft(Architecture arch, ArchIndex ix, Node node, NetworkScope scope)
    {
        private readonly HashSet<string> _ids = [.. arch.Nodes.Select(n => n.Id), .. arch.Links.Select(l => l.Id), .. arch.Annotations.Select(n => n.Id)];
        private readonly Dictionary<string, List<Cidr>> _taken = [];

        public NetworkScope Scope => scope;
        public ArchIndex Ix => ix;
        public Node Node => node;
        public Proposal Changes { get; } = new();
        public List<NetworkStep> Steps { get; } = [];
        public bool WantsVnet { get; private set; }

        public void Done(string title, string detail) => Steps.Add(new(title, StepState.Done, detail));

        public void Miss(string title, string detail) => Steps.Add(new(title, StepState.Missing, detail));

        public void Block(string title, string detail) => Steps.Add(new(title, StepState.Blocked, detail));

        public bool Vnet(Node? vnet, string title)
        {
            if (vnet is not null)
                return true;
            WantsVnet = ix.Has("vnet");
            Block(title, WantsVnet ? "Elige en qué VNet." : "No hay ninguna VNet en el diagrama. Añade una.");
            return false;
        }

        public string Add(string service, string name, string? parent)
        {
            var stem = service.ToLowerInvariant();
            var i = 1;
            while (!_ids.Add($"{stem}-{i}"))
                i++;
            Changes.Add.Add(
                new()
                {
                    Id = $"{stem}-{i}",
                    Service = service,
                    Name = name,
                    Parent = parent ?? "",
                }
            );
            return $"{stem}-{i}";
        }

        public void Set(string id, string key, string value) =>
            Changes.Set.Add(
                new()
                {
                    Id = id,
                    Key = key,
                    Value = value,
                }
            );

        public void Connect(LinkKind kind, string from, string to, (string Key, string Value)? prop = null) =>
            Changes.Connect.Add(
                new()
                {
                    Kind = kind.ToString(),
                    From = from,
                    To = to,
                    Props = prop is { } p ? [new() { Key = p.Key, Value = p.Value }] : [],
                }
            );

        /// <summary>Donde está la VNet, para que lo nuevo quede en su mismo grupo de recursos y región.</summary>
        public string? Group(Node vnet, string service) => ix.Parent(vnet) is { } p && ServiceCatalog.CanContain(p.Service, service) ? p.Id : null;

        public string? NewSubnet(Node vnet, string name, int prefix, string title, int? min = null)
        {
            if (!_taken.TryGetValue(vnet.Id, out var taken))
                _taken[vnet.Id] = taken = [.. ix.Children(vnet).Where(s => s.Service == "subnet").Select(ix.Prefix).OfType<Cidr>()];
            var space = ix.AddressSpace(vnet);
            if ((Cidr.FirstFree(space, taken, prefix) ?? (min > prefix ? Cidr.FirstFree(space, taken, min.Value) : null)) is not { } free)
            {
                Block(title, $"{vnet.Name} no tiene libre un rango /{prefix}. Amplía su espacio de direcciones.");
                return null;
            }
            taken.Add(free);
            var id = Add("subnet", name, vnet.Id);
            Set(id, "prefix", free.ToString());
            Set(id, "defaultOutboundAccess", "disabled");
            return id;
        }

        public void Nsg(string subnet, Node vnet, string name) => Connect(LinkKind.Association, Add("nsg", name, Group(vnet, "nsg")), subnet);

        public static bool Controlled(ArchIndex ix, Node subnet) =>
            ix.Associated(subnet, "routeTable") is { } t
            && RuleText.Routes(t.Get("routes")).Rules.Any(r => r.Prefix.Prefix == 0 && !r.NextHop.Equals("Internet", StringComparison.OrdinalIgnoreCase));

        /// <summary>La misma salida que el resto de la VNet: su tabla hacia el firewall o su NAT Gateway. Si no hay, un NAT Gateway nuevo.</summary>
        public void Egress(string subnet, Node vnet)
        {
            if (!scope.Exit)
                return;
            var peers = ix.Children(vnet).Where(s => s.Service == "subnet" && s.Id != subnet).ToList();
            var via = scope.Via
                ?? peers.Where(s => Controlled(ix, s)).Select(s => ix.Associated(s, "routeTable")).FirstOrDefault()?.Id
                ?? peers.Select(s => ix.Associated(s, "natGateway")).FirstOrDefault(x => x is not null)?.Id
                ?? Changes.Add.FirstOrDefault(x => x.Service == "natGateway")?.Id;
            if (via is null)
            {
                via = Add("natGateway", "nat-" + vnet.Name, Group(vnet, "natGateway"));
                Set(via, "sku", "StandardV2");
                Set(via, "zoneRedundant", "true");
                Changes.Assumptions.Add("Se añade un NAT Gateway, que tiene coste. Si la salida va por un firewall, asocia su tabla de rutas en su lugar.");
            }
            Connect(LinkKind.Association, via, subnet);
        }

        /// <summary>Conexiones que hoy funcionan y dejarían de hacerlo.</summary>
        public List<string> Breaks(List<SetOp> set)
        {
            var after = ProposalApplier
                .Apply(
                    arch,
                    new()
                    {
                        Add = Changes.Add,
                        Connect = Changes.Connect,
                        Set = set,
                    },
                    arrange: false
                )
                .Result;
            return Broken(arch, after);
        }

        public Proposal? Finish()
        {
            if (Changes.IsEmpty)
                return null;
            Changes.Summary = $"Patrón de red recomendado para {node.Name}.";
            foreach (var broken in Breaks(Changes.Set))
                Changes.Assumptions.Add($"Dejaría de funcionar {broken}. Revísalo antes de aplicar.");
            return Changes;
        }
    }
}
