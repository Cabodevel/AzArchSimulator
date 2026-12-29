using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Trace;

public enum RouteSource
{
    System,
    Bgp,
    User,
}

public sealed record EffectiveRoute(Cidr Prefix, RouteSource Source, string NextHop, uint? Ip, Node? Via, Link? Peering, string Text);

/// <summary>
/// Rutas efectivas de una subnet y su selección. Prefijo más largo; en empate, usuario > BGP > sistema.
/// https://learn.microsoft.com/azure/virtual-network/virtual-networks-udr-overview
/// </summary>
public static class Routing
{
    public static List<EffectiveRoute> Effective(ArchIndex ix, Node subnet)
    {
        var routes = new List<EffectiveRoute>();
        if (ix.Vnet(subnet) is not { } vnet)
            return routes;
        foreach (var c in ix.AddressSpace(vnet))
            routes.Add(new(c, RouteSource.System, "VnetLocal", null, vnet, null, $"{c} VnetLocal"));
        var peers = ix.Peers(vnet).ToList();
        foreach (var (p, link) in peers)
        {
            foreach (var c in ix.AddressSpace(p))
                routes.Add(new(c, RouteSource.System, "VNetPeering", null, p, link, $"{c} VNetPeering ({p.Name})"));
        }

        foreach (var pe in ix.Of("privateEndpoint"))
            if (ix.IpOf(pe) is { } ip && ix.Vnet(pe) is { } pv && (pv == vnet || peers.Any(p => p.Vnet == pv)))
                routes.Add(
                    new(
                        new Cidr(ip, 32),
                        RouteSource.System,
                        "InterfaceEndpoint",
                        ip,
                        pe,
                        peers.FirstOrDefault(p => p.Vnet == pv).Link,
                        $"{Cidr.Ip(ip)}/32 InterfaceEndpoint ({pe.Name})"
                    )
                );

        var udr = ix.Associated(subnet, "routeTable");
        if (udr?.Get("bgpPropagation") != "disabled")
            foreach (var (gw, link) in Gateways(ix, vnet))
            foreach (var onprem in OnPremOf(ix, gw))
                if (Cidr.TryParseList(onprem.Get("cidr"), out var list))
                    foreach (var c in list)
                        routes.Add(new(c, RouteSource.Bgp, "VirtualNetworkGateway", null, gw, link, $"{c} VirtualNetworkGateway ({gw.Name})"));

        if (udr is not null)
            foreach (var r in RuleText.Routes(udr.Get("routes")).Rules)
                routes.Add(new(r.Prefix, RouteSource.User, r.NextHop, Cidr.TryIp(r.Ip, out var ip) ? ip : null, udr, null, r.Text));

        // Azure retira estas rutas si una UDR redefine 0.0.0.0/0, o si la VNet usa parte del rango.
        if (!routes.Any(r => r.Source == RouteSource.User && r.Prefix.Prefix == 0))
            foreach (var c in Cidr.PrivateRanges.Where(p => !ix.AddressSpace(vnet).Any(p.Contains)))
                routes.Add(new(c, RouteSource.System, "None", null, null, null, $"{c} None"));
        routes.Add(new(Cidr.P("0.0.0.0/0"), RouteSource.System, "Internet", null, null, null, "0.0.0.0/0 Internet"));
        return routes;
    }

    /// <summary>Gateways propios o del hub compartidos por peering.</summary>
    public static IEnumerable<(Node Gateway, Link? Peering)> Gateways(ArchIndex ix, Node vnet)
    {
        foreach (var gw in ix.Of("vpnGateway", "expressRouteGateway"))
        {
            var gv = ix.Vnet(gw);
            if (gv == vnet)
                yield return (gw, null);
            else if (ix.Peers(vnet).FirstOrDefault(p => p.Vnet == gv) is { Link: { } l } && l.Get("gatewayTransit") == "true")
                yield return (gw, l);
        }
    }

    public static IEnumerable<Node> OnPremOf(ArchIndex ix, Node gateway) =>
        ix.LinksOf(gateway).Select(l => ix.Node(l.From == gateway.Id ? l.To : l.From)!).Where(n => n.Service == "onPremises").Distinct();

    public static EffectiveRoute? Select(ArchIndex ix, Node subnet, uint dst)
    {
        var match = Effective(ix, subnet).Where(r => r.Prefix.Contains(dst)).ToList();

        // La ruta /32 de un private endpoint solo cede ante una UDR al menos tan específica como el espacio
        // de su VNet, y únicamente si su subnet tiene network policies para rutas.
        // https://learn.microsoft.com/azure/private-link/disable-private-endpoint-network-policy
        if (
            match.FirstOrDefault(r => r.NextHop == "InterfaceEndpoint") is { Via: { } pe } peRoute
            && ix.Subnet(pe)?.Get("privateEndpointPolicies") is "routeTable" or "enabled"
        )
        {
            var space = ix.AddressSpace(ix.Vnet(pe)!).Where(c => c.Contains(dst)).Select(c => c.Prefix).DefaultIfEmpty(33).Max();
            if (match.Any(r => r.Source == RouteSource.User && r.Prefix.Prefix >= space))
                match.Remove(peRoute);
        }

        // Las rutas de sistema de VNet y peering se prefieren a BGP aunque este sea más específico.
        if (match.Any(r => r.NextHop is "VnetLocal" or "VNetPeering"))
            match.RemoveAll(r => r.Source == RouteSource.Bgp);
        return match.OrderByDescending(r => r.Prefix.Prefix).ThenByDescending(r => r.Source).FirstOrDefault();
    }
}
