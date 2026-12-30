using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Trace;

// Camino por la red pública: salida a Internet y firewall del servicio.
public sealed partial class TraceEngine
{
    private bool ReachPublic(Source src, Node dst)
    {
        // https://learn.microsoft.com/azure/app-service/overview-vnet-integration#application-routing
        if (!src.Integrated || ix.IntegrationLink(src.Node) is not { } link || !RouteAllMatters(link))
            return ReachPublic(src, dst, true);
        if (link.Get("routeAll") is { } all)
            return ReachPublic(src, dst, all == "true");
        // Sin declarar, solo falta el dato si cambia el resultado.
        var (hops, path, appliances) = (_r.Hops.Count, _r.Path.Count, _appliances.Count);
        var outside = ReachPublic(src, dst, false);
        var outsideHops = _r.Hops.Skip(hops).ToList();
        Rewind();
        var inside = ReachPublic(src, dst, true);
        if (inside == outside && Stops(_r.Hops.Skip(hops)) == Stops(outsideHops))
            return inside;
        Rewind();
        Add(
            "Ruta",
            HopStatus.Unknown,
            "Falta un dato: Enrutar todo el tráfico por la VNet",
            $"Según ese valor, la conexión de {src.Node.Name} con {dst.Name} pasa por la VNet o sale directamente, y el resultado cambia.",
            [link.Id, src.Node.Id],
            $"{link.Id}.routeAll"
        );
        return false;

        void Rewind()
        {
            _r.Hops.RemoveRange(hops, _r.Hops.Count - hops);
            _r.Path.RemoveRange(path, _r.Path.Count - path);
            _appliances.RemoveRange(appliances, _appliances.Count - appliances);
        }
        static HopStatus? Stops(IEnumerable<Hop> hops) => hops.LastOrDefault(h => h.Status is HopStatus.Fail or HopStatus.Unknown)?.Status;
    }

    private bool RouteAllMatters(Link link) =>
        new[] { link.From, link.To }.Any(id => ix.Node(id) is { } n && NetworkSupport.Resolve(n, NetKind.Integration).Mode?.RouteAllMatters == true);

    private bool ReachPublic(Source src, Node dst, bool throughVnet)
    {
        string? egress = null;
        var viaServiceEndpoint = false;
        if (src.Origin == Origin.Vnet && !throughVnet)
            Add(
                "Ruta",
                HopStatus.Info,
                "Sale sin pasar por la VNet",
                "«Enrutar todo el tráfico» está desactivado: hacia direcciones públicas no se aplican NSG, rutas, NAT Gateway ni firewall.",
                src.Node.Id
            );
        else if (src.Origin == Origin.Vnet)
        {
            var subnet = src.Subnet!;
            if (!Nsg(subnet, false, src, dst, null))
                return false;
            var se = ix.Def(dst)?.ServiceEndpoint;
            if (
                se is not null
                && (subnet.Get("serviceEndpoints") ?? "")
                    .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
                    .Contains(se, StringComparer.OrdinalIgnoreCase)
            )
            {
                viaServiceEndpoint = true;
                Add(
                    "Ruta",
                    HopStatus.Pass,
                    $"{subnet.Name}: service endpoint {se}",
                    "El tráfico va por la red de Azure al endpoint público del servicio. Una UDR no puede desviarlo.",
                    subnet.Id
                );
            }
            else if (!Egress(src, dst, out egress))
                return false;
        }
        else if (src.Origin == Origin.OnPrem)
        {
            Add("Ruta", HopStatus.Info, "Sale por el Internet de on-premises", "Este tramo queda fuera del modelo.", src.Node.Id);
            Uncertain();
        }

        if (ix.Subnet(dst) is { } ds)
            return Nsg(ds, true, src, dst, null) && ApplianceIngress(dst);

        var def = ix.Def(dst);
        if (def?.Prop("publicNetworkAccess") is null)
            return true;
        if (dst.Get("publicNetworkAccess") is "disabled" or "selected" && ix.Lists(src.Node, "managedPrivateEndpoints", dst))
        {
            if (src.Node.Service == "dataFactory" && src.Node.Get("managedVnet") != "true")
            {
                Add(
                    "Firewall del servicio",
                    HopStatus.Fail,
                    "Falta la red gestionada",
                    $"{src.Node.Name} solo admite managed private endpoints con su red gestionada activa.",
                    src.Node.Id
                );
                return false;
            }
            Add(
                "Firewall del servicio",
                HopStatus.Pass,
                "Managed private endpoint",
                $"{src.Node.Name} llega por un private endpoint de su red gestionada. Hay que aprobarlo en {dst.Name}.",
                src.Node.Id,
                dst.Id
            );
            return true;
        }
        switch (dst.Get("publicNetworkAccess"))
        {
            case null:
                return Missing("Firewall del servicio", dst, "publicNetworkAccess", $"No se ha declarado el acceso público de {dst.Name}.");
            case "disabled":
                // https://learn.microsoft.com/azure/frontdoor/private-link#supported-origins
                var noPrivateLink = src.Node.Service == "frontDoor" && dst.Service == "staticWebApp";
                if (!noPrivateLink && src.Node.Service == "frontDoor" && src.Node.Get("privateOrigin") == "true" && src.Node.Get("sku") == "Premium")
                {
                    Add(
                        "Firewall del servicio",
                        HopStatus.Pass,
                        "Origen con Private Link",
                        $"Front Door Premium llega a {dst.Name} por su propio private endpoint gestionado.",
                        src.Node.Id,
                        dst.Id
                    );
                    return true;
                }
                Add(
                    "Firewall del servicio",
                    HopStatus.Fail,
                    "Acceso público deshabilitado",
                    noPrivateLink ? $"Front Door no admite Private Link hacia Static Web Apps. Limita el acceso público de {dst.Name} a AzureFrontDoor.Backend."
                        : src.Node.Service == "staticWebApp"
                            ? $"Static Web Apps no se integra con una VNet y sus API enlazadas no pueden estar aisladas por red. {dst.Name} debe admitir acceso público."
                        : ix.PrivateEndpointsOf(dst).Any()
                            ? $"{dst.Name} solo admite private endpoints y este tráfico llega a su dirección pública. Corrige la resolución DNS o la integración del origen con la VNet."
                        : $"{dst.Name} no admite acceso público y no tiene private endpoint.",
                    dst.Id
                );
                return false;
            case "enabled":
                Add("Firewall del servicio", HopStatus.Pass, "Acceso público abierto", $"{dst.Name} acepta conexiones desde cualquier red.", dst.Id);
                return true;
            default:
                if (dst.Get("allowedNetworks") is not { } nets)
                    return Missing("Firewall del servicio", dst, "allowedNetworks", $"{dst.Name} limita las redes, pero no se ha declarado cuáles.");
                var list = nets.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                // Elementos cuya regla de red dejaría pasar este tráfico.
                Node?[] allowed = [src.Node, viaServiceEndpoint ? src.Subnet : null, ix.Node(egress)];
                var tag = src.Node.Service == "frontDoor" ? "AzureFrontDoor.Backend" : null;
                var match = list.FirstOrDefault(x => allowed.OfType<Node>().Any(n => Same(x, n)) || x.Equals(tag, StringComparison.OrdinalIgnoreCase));
                Add(
                    "Firewall del servicio",
                    match is null ? HopStatus.Fail : HopStatus.Pass,
                    match is null ? "Red de origen no permitida" : $"Permitido por '{match}'",
                    match is null ? $"{dst.Name} solo admite: {nets}. Añade la salida del origen o usa un private endpoint." : $"Regla de red de {dst.Name}.",
                    dst.Id
                );
                return match is not null;
        }
        static bool Same(string x, Node n) => x == n.Id || x.Equals(n.Name, StringComparison.OrdinalIgnoreCase);
    }

    private bool ApplianceIngress(Node dst)
    {
        if (dst.Service != "azureFirewall")
            return true;
        Add("Firewall", HopStatus.Info, $"{dst.Name} recibe el tráfico", "La publicación con DNAT no se evalúa.", dst.Id);
        Uncertain();
        return true;
    }

    private bool Egress(Source src, Node dst, out string? egress)
    {
        egress = null;
        var subnet = src.Subnet!;
        var udr = ix.Associated(subnet, "routeTable");
        var route = udr is null ? null : RuleText.Routes(udr.Get("routes")).Rules.FirstOrDefault(r => r.Prefix.Prefix == 0);
        if (route is not null && route.NextHop.Equals("VirtualAppliance", StringComparison.OrdinalIgnoreCase))
        {
            var er = new EffectiveRoute(
                route.Prefix,
                RouteSource.User,
                "VirtualAppliance",
                Cidr.TryIp(route.Ip, out var ip) ? ip : null,
                udr,
                null,
                route.Text
            );
            if (!Appliance(src, subnet, er, dst, null, out _))
                return false;
            egress = _appliances[^1].Appliance.Id;
            return true;
        }
        if (route is not null && !route.NextHop.Equals("Internet", StringComparison.OrdinalIgnoreCase))
        {
            var none = route.NextHop.Equals("None", StringComparison.OrdinalIgnoreCase);
            Add(
                "Ruta",
                none ? HopStatus.Fail : HopStatus.Info,
                $"{subnet.Name}: {route.Text}",
                none ? "La UDR descarta la salida a Internet." : "Túnel forzado: el tráfico sale por la red on-premises, fuera del modelo.",
                subnet.Id,
                udr!.Id
            );
            if (!none)
                Uncertain();
            return !none;
        }
        if (
            route is null
            && udr?.Get("bgpPropagation") != "disabled"
            && ix.HubOf(ix.Vnet(subnet)) is { } wan
            && wan.Hub.Get("routingIntent") is "internet" or "both"
        )
        {
            Visit(wan.Hub);
            if (ix.Children(wan.Hub).FirstOrDefault(n => n.Service == "azureFirewall") is not { } secured)
            {
                Add("Virtual WAN", HopStatus.Fail, "Routing intent sin firewall", $"{wan.Hub.Name} envía Internet a un firewall que no existe.", wan.Hub.Id);
                Uncertain();
                return false;
            }
            Add(
                "Ruta",
                HopStatus.Pass,
                $"{subnet.Name}: 0.0.0.0/0 VirtualHub ({wan.Hub.Name})",
                $"El hub desvía Internet a {secured.Name}.",
                subnet.Id,
                wan.Hub.Id
            );
            Visit(secured);
            egress = secured.Id;
            return FirewallAllows(src, secured, dst, null);
        }
        if (ix.Associated(subnet, "natGateway") is { } nat)
        {
            egress = nat.Id;
            Visit(nat);
            Add("Ruta", HopStatus.Pass, $"{subnet.Name}: salida por {nat.Name}", "Dirección pública fija y conocida.", subnet.Id, nat.Id);
            return true;
        }
        if (src.Integrated)
        {
            Add(
                "Ruta",
                HopStatus.Info,
                "Sale por las direcciones públicas de la plataforma",
                "Sin NAT Gateway ni firewall, el servicio usa sus direcciones de salida compartidas.",
                src.Node.Id
            );
            return true;
        }
        if (src.Node.Get("publicIp") == "true")
        {
            Add("Ruta", HopStatus.Pass, "Sale por su propia IP pública", src.Node.Name, src.Node.Id);
            return true;
        }
        // https://learn.microsoft.com/azure/virtual-network/ip-services/default-outbound-access
        switch (subnet.Get("defaultOutboundAccess"))
        {
            case "enabled":
                Add(
                    "Ruta",
                    HopStatus.Info,
                    "Salida predeterminada de Azure",
                    "Funciona, pero con una IP que no controlas. Usa NAT Gateway o un firewall.",
                    subnet.Id
                );
                return true;
            case "disabled":
                Add(
                    "Ruta",
                    HopStatus.Fail,
                    "Subnet privada sin método de salida",
                    $"{subnet.Name} no tiene NAT Gateway, firewall ni IP pública para llegar a direcciones públicas.",
                    subnet.Id
                );
                return false;
            default:
                return Missing(
                    "Ruta",
                    subnet,
                    "defaultOutboundAccess",
                    "No hay NAT Gateway ni firewall. Las VNets nuevas son privadas por defecto: declara cómo sale esta subnet."
                );
        }
    }
}
