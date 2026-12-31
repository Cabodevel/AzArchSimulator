using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Network;

namespace ArchSimulator.Core.Trace;

// Camino por la red privada: rutas, peerings, appliances y NSG.
public sealed partial class TraceEngine
{
    private bool ReachPrivate(Source src, Node target, uint dip)
    {
        var dstSubnet = ix.Subnet(target);
        if (src.Origin == Origin.OnPrem)
        {
            var tv = ix.Vnet(target)!;
            var gw = Routing.Gateways(ix, tv).FirstOrDefault(g => Routing.OnPremOf(ix, g.Gateway).Contains(src.Node));
            if (gw.Gateway is null)
            {
                Add(
                    "Ruta",
                    HopStatus.Fail,
                    "Sin conectividad híbrida",
                    $"Ningún VPN o ExpressRoute Gateway conectado a {src.Node.Name} da servicio a {tv.Name}. Si el gateway está en el hub, activa 'Compartir gateway' en el peering.",
                    src.Node.Id,
                    tv.Id
                );
                return false;
            }
            Visit(gw.Gateway);
            Add("Ruta", HopStatus.Pass, $"Entra por {gw.Gateway.Name}", "La red on-premises anuncia sus rangos por el gateway.", gw.Gateway.Id);
            if (ix.Ancestor(gw.Gateway, "virtualHub") is { } gh && !ThroughHubs(src, gh, ix.HubOf(tv)!.Value.Hub, target, dip))
                return false;
            if (ix.Subnet(gw.Gateway) is { } gs && !Forward(src, gs, target, dip, true))
                return false;
        }
        else
        {
            if (!Nsg(src.Subnet!, false, src, target, dip))
                return false;
            if (!Forward(src, src.Subnet!, target, dip, false))
                return false;
        }
        if (dstSubnet is null)
            return true;
        if (target.Service == "privateEndpoint" && dstSubnet.Get("privateEndpointPolicies") is not ("nsg" or "enabled"))
        {
            if (ix.Associated(dstSubnet, "nsg") is { } n)
                Add(
                    "NSG de entrada",
                    HopStatus.Info,
                    $"{n.Name} no filtra el private endpoint",
                    $"Las network policies de {dstSubnet.Name} no están activas para NSG.",
                    n.Id
                );
            return true;
        }
        return Nsg(dstSubnet, true, src, target, dip);
    }

    private bool Forward(Source src, Node subnet, Node target, uint dip, bool transited)
    {
        for (var i = 0; i < 6; i++)
        {
            var r = Routing.Select(ix, subnet, dip);
            if (r is null)
            {
                return Missing(
                    "Ruta",
                    ix.Vnet(subnet) ?? subnet,
                    "addressSpace",
                    $"No se pueden calcular las rutas de {subnet.Name}: falta el espacio de direcciones de su VNet."
                );
            }
            var origin = r.Source switch
            {
                RouteSource.User => "UDR",
                RouteSource.Bgp => "BGP",
                _ => "sistema",
            };
            var title = $"{subnet.Name}: {r.Text}";
            switch (r.NextHop)
            {
                case "VnetLocal":
                    if (target.Service != "onPremises" && ix.Vnet(target) != ix.Vnet(subnet))
                    {
                        Add(
                            "Ruta",
                            HopStatus.Fail,
                            "Direcciones solapadas",
                            $"{Cidr.Ip(dip)} pertenece también al espacio de {ix.Vnet(subnet)!.Name}: el tráfico no sale de esa VNet.",
                            subnet.Id,
                            target.Id
                        );
                        Uncertain();
                        return false;
                    }
                    Add("Ruta", HopStatus.Pass, title, $"Ruta de {origin}: entrega directa dentro de la VNet.", subnet.Id);
                    return true;
                case "VNetPeering":
                case "InterfaceEndpoint":
                    if (r.Peering is { } pl)
                    {
                        if (r.NextHop == "VNetPeering" && ix.Vnet(target) != r.Via)
                        {
                            Add(
                                "Ruta",
                                HopStatus.Fail,
                                "El peering lleva a otra VNet",
                                $"{Cidr.Ip(dip)} está en el espacio de {r.Via!.Name}, no en el del destino. Hay direcciones solapadas.",
                                pl.Id,
                                r.Via.Id
                            );
                            Uncertain();
                            return false;
                        }
                        if (transited && src.Vnet != ix.Vnet(subnet) && !Transit(pl))
                            return false;
                        Add("Ruta", HopStatus.Pass, title, $"Ruta de {origin} por el peering con {ix.Vnet(target)?.Name}.", subnet.Id, pl.Id);
                    }
                    else
                        Add("Ruta", HopStatus.Pass, title, $"Ruta de {origin}: entrega directa al private endpoint.", subnet.Id);
                    return true;
                case "VirtualAppliance":
                    if (!Appliance(src, subnet, r, target, dip, out var next))
                        return false;
                    subnet = next!;
                    transited = true;
                    continue;
                case "VirtualHub":
                    var gateway =
                        target.Service == "onPremises"
                            ? Routing.Gateways(ix, ix.Vnet(subnet)!).Select(g => g.Gateway).FirstOrDefault(g => Routing.OnPremOf(ix, g).Contains(target))
                            : null;
                    var last = gateway is null ? ix.HubOf(ix.Vnet(target))?.Hub : ix.Ancestor(gateway, "virtualHub");
                    if (last is null)
                    {
                        Add("Ruta", HopStatus.Fail, title, "Virtual WAN no conoce ninguna red que llegue al destino.", subnet.Id, r.Via!.Id);
                        return false;
                    }
                    Add("Ruta", HopStatus.Pass, title, $"Ruta de BGP: el router de {r.Via!.Name} conoce el destino.", subnet.Id, r.Via.Id);
                    if (!ThroughHubs(src, r.Via, last, target, dip))
                        return false;
                    if (gateway is not null)
                        Visit(gateway);
                    return true;
                case "VirtualNetworkGateway":
                    if (target.Service == "onPremises")
                    {
                        if (r.Peering is { } gp && transited && src.Vnet != ix.Vnet(subnet) && !Transit(gp))
                            return false;
                        if (r.Via is { Service: "routeTable" } || Routing.OnPremOf(ix, r.Via!).Contains(target))
                        {
                            if (r.Via!.Service != "routeTable")
                                Visit(r.Via);
                            Add("Ruta", HopStatus.Pass, title, $"Ruta de {origin} hacia el gateway.", subnet.Id, r.Via.Id);
                            return true;
                        }
                    }
                    Add("Ruta", HopStatus.Fail, title, "El gateway no conduce al destino.", subnet.Id);
                    return false;
                default:
                    var a = ix.Vnet(subnet);
                    var b = ix.Vnet(target);
                    Add(
                        "Ruta",
                        HopStatus.Fail,
                        title,
                        r.Source == RouteSource.User ? "La UDR envía este tráfico a un salto que descarta direcciones privadas."
                            : target.Service == "onPremises"
                                ? $"{a?.Name} no recibe rutas hacia on-premises. Hace falta un gateway propio o compartido por peering."
                            : $"No hay ruta entre {a?.Name} y {b?.Name}. El peering no es transitivo: conéctalas directamente o enruta por un firewall en el hub.",
                        subnet.Id,
                        target.Id
                    );
                    return false;
            }
        }
        Add("Ruta", HopStatus.Fail, "Bucle de enrutamiento", "Las rutas devuelven el tráfico a los mismos equipos.", subnet.Id);
        Uncertain();
        return false;
    }

    /// <summary>Camino por los hubs de Virtual WAN. Con routing intent, cada hub inspecciona el tráfico privado.</summary>
    private bool ThroughHubs(Source src, Node first, Node last, Node target, uint dip)
    {
        if (ix.Ancestor(first, "virtualWan") is { } wan)
        {
            if (wan.Get("sku") is null)
                return Missing("Virtual WAN", wan, "sku", "El tipo Basic no comunica VNets entre sí ni admite ExpressRoute: declara cuál es.");
        }
        else
        {
            Add("Virtual WAN", HopStatus.Fail, $"{first.Name} no está en ninguna Virtual WAN", "Coloca el hub dentro de una.", first.Id);
            Uncertain();
            return false;
        }
        foreach (var hub in new[] { first, last }.Distinct())
        {
            Visit(hub);
            var firewall = ix.Children(hub).FirstOrDefault(n => n.Service == "azureFirewall");
            switch (hub.Get("routingIntent"))
            {
                case null when firewall is not null:
                    return Missing("Virtual WAN", hub, "routingIntent", $"{hub.Name} tiene un firewall, pero no se ha declarado qué tráfico pasa por él.");
                case "private" or "both":
                    if (firewall is null)
                    {
                        Add(
                            "Virtual WAN",
                            HopStatus.Fail,
                            "Routing intent sin firewall",
                            $"{hub.Name} envía el tráfico privado a un firewall que no existe.",
                            hub.Id
                        );
                        Uncertain();
                        return false;
                    }
                    Visit(firewall);
                    if (!FirewallAllows(src, firewall, target, dip))
                        return false;
                    break;
                default:
                    Add(
                        "Virtual WAN",
                        HopStatus.Pass,
                        $"{hub.Name} reenvía el tráfico",
                        "Sin routing intent para el tráfico privado: nada lo inspecciona.",
                        hub.Id
                    );
                    break;
            }
        }
        return true;
    }

    private bool Transit(Link peering)
    {
        if (peering.Get("allowForwardedTraffic") is not { } v)
        {
            Add(
                "Peering",
                HopStatus.Unknown,
                "Tráfico reenviado sin declarar",
                "El tráfico llega desde otra VNet a través de un firewall o gateway. Indica si el peering permite tráfico reenviado.",
                [peering.Id],
                $"{peering.Id}.allowForwardedTraffic"
            );
            return false;
        }
        if (v == "true")
            return true;
        Add(
            "Peering",
            HopStatus.Fail,
            "El peering rechaza tráfico reenviado",
            "El tráfico procede de otra VNet. Activa 'Permitir tráfico reenviado' en el peering.",
            peering.Id
        );
        return false;
    }

    private bool Appliance(Source src, Node subnet, EffectiveRoute r, Node target, uint? dip, out Node? next)
    {
        next = null;
        var ipText = r.Ip is { } i ? Cidr.Ip(i) : "?";
        var nva = ix.Of(ArchIndex.Appliances).FirstOrDefault(n => ix.IpOf(n) == r.Ip);
        if (nva is null)
        {
            Add(
                "Ruta",
                HopStatus.Fail,
                $"{subnet.Name}: {r.Text}",
                $"Ningún firewall ni NVA tiene la dirección {ipText}: el tráfico se descarta.",
                subnet.Id,
                r.Via!.Id
            );
            Uncertain();
            return false;
        }
        var nv = ix.Vnet(nva);
        var here = ix.Vnet(subnet)!;
        if (nv != here && ix.Peers(here).All(p => p.Vnet != nv))
        {
            Add("Ruta", HopStatus.Fail, $"{subnet.Name}: {r.Text}", $"{nva.Name} está en {nv?.Name}, sin peering directo con {here.Name}.", subnet.Id, nva.Id);
            Uncertain();
            return false;
        }
        if (_appliances.Any(a => a.Appliance == nva))
        {
            Add("Ruta", HopStatus.Fail, "Bucle de enrutamiento", $"El tráfico vuelve a {nva.Name}.", nva.Id);
            Uncertain();
            return false;
        }
        Visit(nva);
        Add("Ruta", HopStatus.Pass, $"{subnet.Name}: {r.Text}", $"La UDR desvía el tráfico a {nva.Name}.", subnet.Id, r.Via!.Id, nva.Id);
        next = ix.Subnet(nva);
        if (nva.Service != "azureFirewall")
        {
            if (nva.Service == "vm" && nva.Get("ipForwarding") is null)
                return Missing("Firewall", nva, "ipForwarding", $"No se ha declarado si {nva.Name} reenvía tráfico IP.");
            if (nva.Service == "vm" && nva.Get("ipForwarding") != "true")
            {
                Add("Firewall", HopStatus.Fail, $"{nva.Name} no reenvía tráfico", "Activa el reenvío IP en su interfaz de red.", nva.Id);
                return false;
            }
            Add("Firewall", HopStatus.Info, $"{nva.Name} es una NVA", "El simulador no conoce sus reglas: se supone que permite el tráfico.", nva.Id);
            Uncertain();
            _appliances.Add((nva, false));
            return true;
        }
        return FirewallAllows(src, nva, target, dip);
    }

    private bool FirewallAllows(Source src, Node nva, Node target, uint? dip)
    {
        if (nva.Get("rules") is null)
            return Missing("Firewall", nva, "rules", $"No se han declarado las reglas de {nva.Name}.");
        // Azure Firewall evalúa primero las reglas de red y después las de aplicación; sin coincidencia, deniega.
        var rules = RuleText.Firewall(nva.Get("rules")).Rules;
        var hit = rules
            .OrderBy(x => x.IsApplication)
            .FirstOrDefault(x =>
                RuleText.ProtoMatches(x.Protocol, _proto)
                && RuleText.PortMatches(x.Ports, _port)
                && AddressMatches(x.Source, src.Ip, src.Node, src.Subnet)
                && (AddressMatches(x.Destination, dip, target, ix.Subnet(target)) || FqdnMatches(x.Destination, target))
            );
        if (hit is null || !hit.Allow)
        {
            Add(
                "Firewall",
                HopStatus.Fail,
                hit is null ? $"{nva.Name}: denegación por defecto" : $"{nva.Name}: {RuleNames.Line(ix, hit.Text)}",
                hit is null ? $"Ninguna regla permite {_proto}/{_port} de {src.Node.Name} a {FinalName(target)}." : "Una regla deniega este tráfico.",
                nva.Id
            );
            Needs(FirewallRule(src, target, dip));
            return false;
        }
        Add(
            "Firewall",
            HopStatus.Pass,
            $"{nva.Name}: {RuleNames.Line(ix, hit.Text)}",
            hit.IsApplication ? "Regla de aplicación: el firewall hace SNAT y mantiene la simetría." : "Regla de red.",
            nva.Id
        );
        _appliances.Add((nva, hit.IsApplication));
        return true;
    }

    private string FinalName(Node target) => target.Service == "privateEndpoint" ? ix.PrivateEndpointTarget(target)?.Name ?? target.Name : target.Name;

    private bool FqdnMatches(string pattern, Node target)
    {
        var n = target.Service == "privateEndpoint" ? ix.PrivateEndpointTarget(target) ?? target : target;
        var def = ix.Def(n);
        var fqdn = n.Get("fqdn") ?? (def?.PublicSuffix is { } s ? $"{n.Name}.{s}" : n.Name);
        return RuleText.Glob(pattern, fqdn)
            || def?.ServiceTag is { } tag && pattern.Split('.')[0].Equals(tag.Split('.')[0], StringComparison.OrdinalIgnoreCase);
    }

    private bool AddressMatches(string spec, uint? ip, Node node, Node? subnet)
    {
        if (spec is "*" || spec.Equals("Any", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var s in spec.Split(','))
        {
            if (Cidr.TryParse(s, out var c))
            {
                if (ip is { } v && c.Contains(v))
                    return true;
                continue;
            }
            if (
                s.Equals(node.Name, StringComparison.OrdinalIgnoreCase)
                || s == node.Id
                || subnet is not null && (s.Equals(subnet.Name, StringComparison.OrdinalIgnoreCase) || s == subnet.Id)
            )
                return true;
            if (s.Equals("VirtualNetwork", StringComparison.OrdinalIgnoreCase))
            {
                if (ip is not null)
                    return true;
                continue;
            }
            if (s.Equals("Internet", StringComparison.OrdinalIgnoreCase))
            {
                if (ip is null)
                    return true;
                continue;
            }
            if (ip is null && s.Equals("AzureCloud", StringComparison.OrdinalIgnoreCase) && node.Service is not ("internet" or "externalApi"))
                return true;
            if (
                ip is null
                && ix.Def(node)?.ServiceTag is { } tag
                && (s.Equals(tag, StringComparison.OrdinalIgnoreCase) || s.StartsWith(tag + ".", StringComparison.OrdinalIgnoreCase))
            )
                return true;
        }
        return false;
    }

    private bool Nsg(Node subnet, bool inbound, Source src, Node target, uint? dip)
    {
        var stage = inbound ? "NSG de entrada" : "NSG de salida";
        if (ix.Associated(subnet, "nsg") is not { } nsg)
        {
            Add(stage, HopStatus.Info, $"{subnet.Name} no tiene NSG", "Sin NSG no hay filtrado en la subnet.", subnet.Id);
            return true;
        }
        var hit = RuleText
            .Nsg(nsg.Get("rules"))
            .Rules.FirstOrDefault(r =>
                r.Inbound == inbound
                && RuleText.ProtoMatches(r.Protocol, _proto)
                && RuleText.PortMatches(r.Ports, _port)
                && AddressMatches(r.Source, src.Ip, src.Node, src.Subnet)
                && AddressMatches(r.Destination, dip, target, ix.Subnet(target))
            );
        if (hit is not null)
        {
            Add(
                stage,
                hit.Allow ? HopStatus.Pass : HopStatus.Fail,
                $"{nsg.Name}: {RuleNames.Line(ix, hit.Text)}",
                hit.Allow ? "Regla que permite el tráfico." : "Regla que deniega el tráfico.",
                nsg.Id,
                subnet.Id
            );
            if (!hit.Allow)
                Needs(NsgRule(inbound, src, target, dip));
            return hit.Allow;
        }
        // Reglas predeterminadas 65000, 65001 y 65500.
        var allowed = !inbound || src.Ip is not null && dip is not null;
        Add(
            stage,
            allowed ? HopStatus.Pass : HopStatus.Fail,
            $"{nsg.Name}: {(allowed ? dip is null ? "AllowInternetOutBound" : inbound ? "AllowVnetInBound" : "AllowVnetOutBound" : "DenyAllInBound")}",
            allowed ? "Regla predeterminada de Azure." : "Ninguna regla permite este tráfico de entrada y la predeterminada lo deniega.",
            nsg.Id,
            subnet.Id
        );
        if (!allowed)
            Needs(NsgRule(inbound, src, target, dip));
        return allowed;
    }

    /// <summary>La regla de NSG que permite este tráfico, por subnets: las direcciones de los recursos cambian.</summary>
    private RuleFields NsgRule(bool inbound, Source src, Node target, uint? dip)
    {
        var source = SourcePlace(src);
        // Una regla de aplicación hace SNAT: a la subnet de destino llega la dirección del firewall.
        if (inbound && _appliances.LastOrDefault(a => a.Snat).Appliance is { } firewall)
            source = ix.Subnet(firewall) is { } fs ? $"{source},{fs.Id}" : "VirtualNetwork";
        var destination =
            target.Service == "onPremises" ? target.Id
            : (inbound || dip is not null) && ix.Subnet(target) is { } s ? s.Id
            : ix.Def(target)?.ServiceTag ?? "Internet";
        return new(true, _proto, source, destination, InboundNeeds.Ports(ix.Host(target), _port), inbound);
    }

    private string SourcePlace(Source src) =>
        src.Origin switch
        {
            Origin.Vnet => src.Subnet!.Id,
            Origin.OnPrem => src.Node.Id,
            Origin.Internet => "Internet",
            _ => ix.Def(src.Node)?.ServiceTag ?? "AzureCloud",
        };

    /// <summary>La regla de firewall que permite este tráfico. Por nombre si se puede, que es lo que recomienda Microsoft también hacia private endpoints.</summary>
    private RuleFields? FirewallRule(Source src, Node target, uint? dip)
    {
        var source = SourcePlace(src);
        var isPe = target.Service == "privateEndpoint";
        var final = isPe ? ix.PrivateEndpointTarget(target) ?? target : target;
        var name = final.Get("fqdn") ?? (ix.Def(final)?.PublicSuffix is { } suffix ? $"{final.Name}.{suffix}" : final.Name);
        var byName = !_proto.Equals("Tcp", StringComparison.OrdinalIgnoreCase)
            ? null
            : _port switch
            {
                443 => "Https",
                80 => "Http",
                1433 => "Mssql",
                _ => null,
            };
        var ports = InboundNeeds.Ports(ix.Host(final), _port);
        if (byName is not null && (dip is null || isPe) && RuleNames.IsFqdn(name))
            return new(true, byName, source, name.ToLowerInvariant(), _port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (target.Service == "onPremises")
            return new(true, _proto, source, target.Id, ports);
        if (dip is not null && ix.Subnet(target) is { } s)
            return new(true, _proto, source, s.Id, ports);
        return ix.Def(target)?.ServiceTag is { } tag ? new(true, _proto, source, tag, ports) : null;
    }
}
