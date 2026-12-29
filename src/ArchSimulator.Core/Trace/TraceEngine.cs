using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Trace;

/// <summary>Sigue una conexión por el modelo declarado y se detiene en el primer fallo o dato ausente.</summary>
public sealed class TraceEngine(ArchIndex ix)
{
    private enum Origin { Vnet, OnPrem, Internet, AzurePublic }
    private sealed record Source(Node Node, Origin Origin, Node? Subnet, Node? Vnet, uint? Ip, bool Integrated);

    private TraceResult _r = null!;
    private readonly List<(Node Appliance, bool Snat)> _appliances = [];
    private string _proto = "Tcp";
    private int _port;

    public TraceEngine(Architecture a) : this(new ArchIndex(a)) { }

    /// <summary>Una conexión directa entre dos elementos.</summary>
    public TraceResult Trace(TraceRequest req)
    {
        _r = new TraceResult { Request = req };
        _appliances.Clear();
        _proto = req.Protocol; _port = req.Port;
        if (ix.Node(req.From) is not { } from || ix.Node(req.To) is not { } to)
        {
            Add("Inicio", HopStatus.Fail, "Origen o destino inexistente", "Elige dos elementos del diagrama.");
            return _r;
        }
        Visit(from);
        Run(from, to, req.CheckIdentity);
        return _r;
    }

    /// <summary>Sigue los enlaces de tráfico declarados a través de proxies L7 (Front Door, Application Gateway, APIM), un tramo por conexión.</summary>
    public List<TraceResult> TraceChain(TraceRequest req)
    {
        var path = ChainPath(req.From, req.To);
        if (path is null || path.Count < 2) return [Trace(req)];
        var legs = new List<TraceResult>();
        foreach (var l in path)
        {
            var leg = Trace(new(l.From, l.To, l.Get("protocol") ?? "Tcp", PortOf(l, req.Port), req.CheckIdentity));
            legs.Add(leg);
            if (leg.Outcome != TraceOutcome.Allowed) break;
        }
        return legs;
    }

    public int PortOf(Link l, int fallback) => int.TryParse(l.Get("port"), out var p) ? p
        : ix.Node(l.To) is { } t && ix.Def(ix.Host(t)) is { Ports.Length: > 0 } d ? d.Ports[0].Port : fallback;

    private List<Link>? ChainPath(string from, string to)
    {
        var prev = new Dictionary<string, Link>();
        var seen = new HashSet<string> { from };
        var q = new Queue<string>([from]);
        while (q.TryDequeue(out var id))
        {
            if (id == to)
            {
                var path = new List<Link>();
                for (var c = to; c != from; c = prev[c].From) path.Insert(0, prev[c]);
                return path;
            }
            var n = ix.Node(id)!;
            if (id != from && ix.Def(n)?.IsL7Proxy != true) continue;
            foreach (var l in ix.LinksOf(n, LinkKind.Traffic).Where(l => l.From == id))
                if (seen.Add(l.To)) { prev[l.To] = l; q.Enqueue(l.To); }
        }
        return null;
    }

    // ------------------------------------------------------------------ pasos

    private void Run(Node from, Node to, bool identity)
    {
        var dst = ix.Host(to);
        var src = ResolveSource(from);
        if (src is null) return;
        if (!ResolveDestination(src, dst, out var ip, out var pe)) return;

        var target = pe ?? dst;
        var ok = ip is { } dip ? ReachPrivate(src, target, dip) : ReachPublic(src, dst);
        if (!ok) return;
        Visit(target);
        if (pe is not null)
        {
            if (pe.Get("approval") is "pending" or "rejected")
            {
                Add("Private endpoint", HopStatus.Fail, "Conexión no aprobada", $"{pe.Name} está en estado '{pe.Get("approval")}'.", pe.Id);
                return;
            }
            Add("Private endpoint", HopStatus.Pass, $"{pe.Name} entrega a {dst.Name}", "Private Link lleva el tráfico al servicio. El firewall del servicio no se aplica a private endpoints.", pe.Id, dst.Id);
            Visit(dst);
        }
        if (!CheckPort(dst)) return;
        if (!CheckEncryption(from, to)) return;
        if (identity && !CheckIdentity(from, to, dst)) return;
        if (ip is not null) CheckReturn(src, target, pe is not null);
    }

    private Source? ResolveSource(Node from)
    {
        if (from.Service == "internet" || from.Service == "externalApi") return new(from, Origin.Internet, null, null, null, false);
        if (from.Service == "onPremises")
        {
            if (Cidr.TryParseList(from.Get("cidr"), out var c)) return new(from, Origin.OnPrem, null, null, c[0].Base + 10, false);
            Missing("Origen", from, "cidr", "No se han declarado los rangos de la red on-premises.");
            return null;
        }
        var subnet = ix.Subnet(from);
        var integrated = subnet is null;
        subnet ??= ix.IntegrationSubnet(from);
        if (subnet is null)
        {
            if (ix.Def(from)?.Placement == Placement.Injected)
            {
                Add("Origen", HopStatus.Fail, $"{from.Name} no está en ninguna subnet", "Este servicio solo existe dentro de una subnet. Colócalo en una.", from.Id);
                return null;
            }
            Add("Origen", HopStatus.Info, $"{from.Name} sale por la red pública de Azure", "No está integrado en ninguna VNet: no alcanza direcciones privadas.", from.Id);
            return new(from, Origin.AzurePublic, null, null, null, false);
        }
        if (ix.Prefix(subnet) is not { } p) { Missing("Origen", subnet, "prefix", $"La subnet {subnet.Name} no tiene un prefijo válido."); return null; }
        var ip = integrated ? p.Base + 5 : ix.IpOf(from);
        if (ip is null) { Missing("Origen", from, "ip", "No quedan direcciones libres en la subnet."); return null; }
        Add("Origen", HopStatus.Pass, $"{from.Name} en {subnet.Name}", integrated ? $"Sale por integración con VNet, desde {p}." : $"Dirección {Cidr.Ip(ip.Value)}.", from.Id, subnet.Id);
        return new(from, Origin.Vnet, subnet, ix.Vnet(subnet), ip, integrated);
    }

    /// <summary>Resuelve el nombre. ip nulo significa dirección pública.</summary>
    private bool ResolveDestination(Source src, Node dst, out uint? ip, out Node? pe)
    {
        ip = null; pe = null;
        var def = ix.Def(dst);
        if (dst.Service is "internet" or "externalApi")
        {
            Add("DNS", HopStatus.Pass, "Dirección pública", dst.Get("fqdn") ?? "Destino en Internet.", dst.Id);
            return true;
        }
        if (dst.Service == "onPremises")
        {
            if (!Cidr.TryParseList(dst.Get("cidr"), out var c)) return Missing("DNS", dst, "cidr", "No se han declarado los rangos de la red on-premises.");
            ip = c[0].Base + 10;
            Add("DNS", HopStatus.Pass, $"Dirección on-premises {Cidr.Ip(ip.Value)}", $"Se toma una dirección de {c[0]}.", dst.Id);
            return true;
        }
        if (def is null || def.IsContainer && dst.Service != "foundryAccount" || def.Placement == Placement.None && dst.Service is not ("foundryProject" or "foundryModel" or "agentService"))
        {
            Add("DNS", HopStatus.Fail, $"{dst.Name} no recibe tráfico", "Elige un recurso con endpoint de red.", dst.Id);
            return false;
        }

        if (ix.Subnet(dst) is { } ds)
        {
            if (src.Origin is Origin.Internet or Origin.AzurePublic)
            {
                if (dst.Get("publicIp") is null && def.Prop("publicIp") is not null) return Missing("DNS", dst, "publicIp", $"No se ha declarado si {dst.Name} tiene IP pública.");
                if (dst.Get("publicIp") != "true")
                {
                    Add("DNS", HopStatus.Fail, "El destino solo tiene IP privada", $"{dst.Name} no es alcanzable desde fuera de la red privada. Publícalo con Application Gateway o Front Door, o integra el origen en la VNet.", dst.Id);
                    return false;
                }
                Add("DNS", HopStatus.Pass, "Resuelve a su IP pública", dst.Name, dst.Id);
                return true;
            }
            if (ix.IpOf(dst) is not { } dip) return Missing("DNS", ds, "prefix", $"{dst.Name} no tiene dirección: revisa el prefijo de {ds.Name}.");
            ip = dip;
            Add("DNS", HopStatus.Pass, $"Resuelve a {Cidr.Ip(dip)}", $"{dst.Name}, en {ds.Name}.", dst.Id);
            return true;
        }
        if (def.Placement == Placement.Injected)
        {
            Add("DNS", HopStatus.Fail, $"{dst.Name} no está en ninguna subnet", "Este servicio solo existe dentro de una subnet. Colócalo en una.", dst.Id);
            return false;
        }

        var pes = ix.PrivateEndpointsOf(dst).ToList();
        if (pes.Count == 0 || src.Origin is Origin.Internet or Origin.AzurePublic)
        {
            Add("DNS", HopStatus.Pass, "Resuelve a su dirección pública", pes.Count == 0 ? $"{dst.Name} no tiene private endpoint." : "El origen no usa las zonas DNS privadas.", dst.Id);
            return true;
        }

        if (!DnsVnet(src, out var dnsVnet)) return false;
        var zones = ix.ZonesFor(dst);
        var linkedZones = dnsVnet is null ? [] : ix.Linked(dnsVnet, LinkKind.DnsLink, "privateDnsZone").Where(z => zones.Contains(z.Get("zoneName"), StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var candidate in pes.OrderByDescending(p => ix.Vnet(p) == src.Vnet))
            if (ix.Linked(candidate, LinkKind.DnsLink, "privateDnsZone").FirstOrDefault(linkedZones.Contains) is { } zone)
            {
                if (ix.IpOf(candidate) is not { } pip) return Missing("DNS", candidate, "ip", $"{candidate.Name} no tiene dirección: revisa su subnet.");
                ip = pip; pe = candidate;
                Add("DNS", HopStatus.Pass, $"{zone.Get("zoneName")} -> {Cidr.Ip(pip)}", $"La zona está enlazada a {dnsVnet!.Name} y contiene el registro de {candidate.Name}.", zone.Id, candidate.Id);
                return true;
            }
        if (linkedZones.Count > 0)
        {
            Add("DNS", HopStatus.Fail, "La zona privada no tiene el registro", $"{linkedZones[0].Name} está enlazada a {dnsVnet!.Name}, pero ningún private endpoint de {dst.Name} registra su dirección en ella: la consulta devuelve NXDOMAIN. Enlaza el private endpoint con la zona.", [linkedZones[0].Id, .. pes.Select(p => p.Id)]);
            return false;
        }
        Add("DNS", HopStatus.Info, "Resuelve a la dirección pública, no al private endpoint",
            $"{dst.Name} tiene private endpoint, pero {(dnsVnet is null ? "el origen no llega a una zona DNS privada" : $"{dnsVnet.Name} no está enlazada a {string.Join(" ni ", zones.Take(3))}")}. El tráfico saldrá por el endpoint público.", [dst.Id, .. pes.Select(p => p.Id)]);
        return true;
    }

    /// <summary>VNet cuyas zonas privadas ve el origen.</summary>
    private bool DnsVnet(Source src, out Node? vnet)
    {
        vnet = src.Vnet;
        if (src.Origin == Origin.OnPrem)
        {
            if (src.Node.Get("dnsForwarding") is null) return Missing("DNS", src.Node, "dnsForwarding", "No se ha declarado si on-premises reenvía DNS a Azure.");
            vnet = src.Node.Get("dnsForwarding") == "true" ? ix.Of("dnsResolver").Select(ix.Vnet).FirstOrDefault(v => v is not null) : null;
            return true;
        }
        var custom = src.Vnet?.Get("dnsServers");
        if (custom is null || custom.Equals("azure", StringComparison.OrdinalIgnoreCase)) return true;
        var server = ix.Of("dnsResolver", "azureFirewall", "vm").FirstOrDefault(n =>
            n.Id == custom || n.Name.Equals(custom, StringComparison.OrdinalIgnoreCase) || Cidr.TryIp(custom, out var ip) && ix.IpOf(n) == ip);
        if (server is null)
        {
            Add("DNS", HopStatus.Unknown, "Servidor DNS desconocido", $"{src.Vnet!.Name} usa '{custom}', que no corresponde a ningún elemento del diagrama.", [src.Vnet.Id], $"{src.Vnet.Id}.dnsServers");
            return false;
        }
        vnet = ix.Vnet(server);
        Add("DNS", HopStatus.Info, $"Consulta a {server.Name}", $"La respuesta depende de las zonas enlazadas a {vnet?.Name ?? "su VNet"}.", server.Id);
        return true;
    }

    // ------------------------------------------------------------------ red privada

    private bool ReachPrivate(Source src, Node target, uint dip)
    {
        var dstSubnet = ix.Subnet(target);
        if (src.Origin == Origin.OnPrem)
        {
            var tv = ix.Vnet(target)!;
            var gw = Routing.Gateways(ix, tv).FirstOrDefault(g => Routing.OnPremOf(ix, g.Gateway).Contains(src.Node));
            if (gw.Gateway is null)
            {
                Add("Ruta", HopStatus.Fail, "Sin conectividad híbrida", $"Ningún VPN o ExpressRoute Gateway conectado a {src.Node.Name} da servicio a {tv.Name}. Si el gateway está en el hub, activa 'Compartir gateway' en el peering.", src.Node.Id, tv.Id);
                return false;
            }
            Visit(gw.Gateway);
            Add("Ruta", HopStatus.Pass, $"Entra por {gw.Gateway.Name}", "La red on-premises anuncia sus rangos por el gateway.", gw.Gateway.Id);
            if (ix.Subnet(gw.Gateway) is { } gs && !Forward(src, gs, target, dip, true)) return false;
        }
        else
        {
            if (!Nsg(src.Subnet!, false, src, target, dip)) return false;
            if (!Forward(src, src.Subnet!, target, dip, false)) return false;
        }
        if (dstSubnet is null) return true;
        if (target.Service == "privateEndpoint" && dstSubnet.Get("privateEndpointPolicies") is not ("nsg" or "enabled"))
        {
            if (ix.Associated(dstSubnet, "nsg") is { } n)
                Add("NSG de entrada", HopStatus.Info, $"{n.Name} no filtra el private endpoint", $"Las network policies de {dstSubnet.Name} no están activas para NSG.", n.Id);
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
                return Missing("Ruta", ix.Vnet(subnet) ?? subnet, "addressSpace", $"No se pueden calcular las rutas de {subnet.Name}: falta el espacio de direcciones de su VNet.");
            }
            var src3 = r.Source switch { RouteSource.User => "UDR", RouteSource.Bgp => "BGP", _ => "sistema" };
            var title = $"{subnet.Name}: {r.Text}";
            switch (r.NextHop)
            {
                case "VnetLocal":
                    if (target.Service != "onPremises" && ix.Vnet(target) != ix.Vnet(subnet))
                    {
                        Add("Ruta", HopStatus.Fail, "Direcciones solapadas", $"{Cidr.Ip(dip)} pertenece también al espacio de {ix.Vnet(subnet)!.Name}: el tráfico no sale de esa VNet.", subnet.Id, target.Id);
                        return false;
                    }
                    Add("Ruta", HopStatus.Pass, title, $"Ruta de {src3}: entrega directa dentro de la VNet.", subnet.Id);
                    return true;
                case "VNetPeering":
                case "InterfaceEndpoint":
                    if (r.Peering is { } pl)
                    {
                        if (r.NextHop == "VNetPeering" && ix.Vnet(target) != r.Via)
                        {
                            Add("Ruta", HopStatus.Fail, "El peering lleva a otra VNet", $"{Cidr.Ip(dip)} está en el espacio de {r.Via!.Name}, no en el del destino. Hay direcciones solapadas.", pl.Id, r.Via.Id);
                            return false;
                        }
                        if (transited && src.Vnet != ix.Vnet(subnet) && !Transit(pl)) return false;
                        Add("Ruta", HopStatus.Pass, title, $"Ruta de {src3} por el peering con {ix.Vnet(target)?.Name}.", subnet.Id, pl.Id);
                    }
                    else Add("Ruta", HopStatus.Pass, title, $"Ruta de {src3}: entrega directa al private endpoint.", subnet.Id);
                    return true;
                case "VirtualAppliance":
                    if (!Appliance(src, subnet, r, target, dip, out var next)) return false;
                    subnet = next!;
                    transited = true;
                    continue;
                case "VirtualNetworkGateway":
                    if (target.Service == "onPremises")
                    {
                        if (r.Peering is { } gp && transited && src.Vnet != ix.Vnet(subnet) && !Transit(gp)) return false;
                        if (r.Via is { Service: "routeTable" } || Routing.OnPremOf(ix, r.Via!).Contains(target))
                        {
                            if (r.Via!.Service != "routeTable") Visit(r.Via);
                            Add("Ruta", HopStatus.Pass, title, $"Ruta de {src3} hacia el gateway.", subnet.Id, r.Via.Id);
                            return true;
                        }
                    }
                    Add("Ruta", HopStatus.Fail, title, "El gateway no conduce al destino.", subnet.Id);
                    return false;
                default:
                    var a = ix.Vnet(subnet); var b = ix.Vnet(target);
                    Add("Ruta", HopStatus.Fail, title, r.Source == RouteSource.User
                        ? "La UDR envía este tráfico a un salto que descarta direcciones privadas."
                        : target.Service == "onPremises" ? $"{a?.Name} no recibe rutas hacia on-premises. Hace falta un gateway propio o compartido por peering."
                        : $"No hay ruta entre {a?.Name} y {b?.Name}. El peering no es transitivo: conéctalas directamente o enruta por un firewall en el hub.", subnet.Id, target.Id);
                    return false;
            }
        }
        Add("Ruta", HopStatus.Fail, "Bucle de enrutamiento", "Las rutas devuelven el tráfico a los mismos equipos.", subnet.Id);
        return false;
    }

    private bool Transit(Link peering)
    {
        if (peering.Get("allowForwardedTraffic") is not { } v)
        {
            Add("Peering", HopStatus.Unknown, "Tráfico reenviado sin declarar", "El tráfico llega desde otra VNet a través de un firewall o gateway. Indica si el peering permite tráfico reenviado.", [peering.Id], $"{peering.Id}.allowForwardedTraffic");
            return false;
        }
        if (v == "true") return true;
        Add("Peering", HopStatus.Fail, "El peering rechaza tráfico reenviado", "El tráfico procede de otra VNet. Activa 'Permitir tráfico reenviado' en el peering.", peering.Id);
        return false;
    }

    private bool Appliance(Source src, Node subnet, EffectiveRoute r, Node target, uint? dip, out Node? next)
    {
        next = null;
        var ipText = r.Ip is { } i ? Cidr.Ip(i) : "?";
        var nva = ix.Of("azureFirewall", "vm", "vmss", "loadBalancer").FirstOrDefault(n => ix.IpOf(n) == r.Ip);
        if (nva is null)
        {
            Add("Ruta", HopStatus.Fail, $"{subnet.Name}: {r.Text}", $"Ningún firewall ni NVA tiene la dirección {ipText}: el tráfico se descarta.", subnet.Id, r.Via!.Id);
            return false;
        }
        var nv = ix.Vnet(nva);
        var here = ix.Vnet(subnet)!;
        if (nv != here && ix.Peers(here).All(p => p.Vnet != nv))
        {
            Add("Ruta", HopStatus.Fail, $"{subnet.Name}: {r.Text}", $"{nva.Name} está en {nv?.Name}, sin peering directo con {here.Name}.", subnet.Id, nva.Id);
            return false;
        }
        if (_appliances.Any(a => a.Appliance == nva))
        {
            Add("Ruta", HopStatus.Fail, "Bucle de enrutamiento", $"El tráfico vuelve a {nva.Name}.", nva.Id);
            return false;
        }
        Visit(nva);
        Add("Ruta", HopStatus.Pass, $"{subnet.Name}: {r.Text}", $"La UDR desvía el tráfico a {nva.Name}.", subnet.Id, r.Via!.Id, nva.Id);
        next = ix.Subnet(nva);
        if (nva.Service != "azureFirewall")
        {
            if (nva.Service == "vm" && nva.Get("ipForwarding") is null) return Missing("Firewall", nva, "ipForwarding", $"No se ha declarado si {nva.Name} reenvía tráfico IP.");
            if (nva.Service == "vm" && nva.Get("ipForwarding") != "true")
            {
                Add("Firewall", HopStatus.Fail, $"{nva.Name} no reenvía tráfico", "Activa el reenvío IP en su interfaz de red.", nva.Id);
                return false;
            }
            Add("Firewall", HopStatus.Info, $"{nva.Name} es una NVA", "El simulador no conoce sus reglas: se supone que permite el tráfico.", nva.Id);
            _appliances.Add((nva, false));
            return true;
        }

        if (nva.Get("rules") is null) return Missing("Firewall", nva, "rules", $"No se han declarado las reglas de {nva.Name}.");
        // Azure Firewall evalúa primero las reglas de red y después las de aplicación; sin coincidencia, deniega.
        var rules = RuleText.Firewall(nva.Get("rules")).Rules;
        var hit = rules.OrderBy(x => x.IsApplication).FirstOrDefault(x => RuleText.ProtoMatches(x.Protocol, _proto) && RuleText.PortMatches(x.Ports, _port)
            && AddressMatches(x.Source, src.Ip, src.Node, src.Subnet) && (AddressMatches(x.Destination, dip, target, ix.Subnet(target)) || FqdnMatches(x.Destination, target)));
        if (hit is null || !hit.Allow)
        {
            Add("Firewall", HopStatus.Fail, hit is null ? $"{nva.Name}: denegación por defecto" : $"{nva.Name}: {hit.Text}", hit is null
                ? $"Ninguna regla permite {_proto}/{_port} de {src.Node.Name} a {FinalName(target)}." : "Una regla deniega este tráfico.", nva.Id);
            return false;
        }
        Add("Firewall", HopStatus.Pass, $"{nva.Name}: {hit.Text}", hit.IsApplication ? "Regla de aplicación: el firewall hace SNAT y mantiene la simetría." : "Regla de red.", nva.Id);
        _appliances.Add((nva, hit.IsApplication));
        return true;
    }

    private string FinalName(Node target) => target.Service == "privateEndpoint" ? ix.PrivateEndpointTarget(target)?.Name ?? target.Name : target.Name;

    private bool FqdnMatches(string pattern, Node target)
    {
        var n = target.Service == "privateEndpoint" ? ix.PrivateEndpointTarget(target) ?? target : target;
        var def = ix.Def(n);
        var fqdn = n.Get("fqdn") ?? (def?.PublicSuffix is { } s ? $"{n.Name}.{s}" : n.Name);
        return RuleText.Glob(pattern, fqdn) || def?.ServiceTag is { } tag && pattern.Split('.')[0].Equals(tag.Split('.')[0], StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ NSG

    private bool AddressMatches(string spec, uint? ip, Node node, Node? subnet)
    {
        if (spec is "*" || spec.Equals("Any", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var s in spec.Split(','))
        {
            if (Cidr.TryParse(s, out var c)) { if (ip is { } v && c.Contains(v)) return true; continue; }
            if (s.Equals(node.Name, StringComparison.OrdinalIgnoreCase) || s == node.Id || subnet is not null && (s.Equals(subnet.Name, StringComparison.OrdinalIgnoreCase) || s == subnet.Id)) return true;
            if (s.Equals("VirtualNetwork", StringComparison.OrdinalIgnoreCase)) { if (ip is not null) return true; continue; }
            if (s.Equals("Internet", StringComparison.OrdinalIgnoreCase)) { if (ip is null) return true; continue; }
            if (ip is null && s.Equals("AzureCloud", StringComparison.OrdinalIgnoreCase) && node.Service is not ("internet" or "externalApi")) return true;
            if (ip is null && ix.Def(node)?.ServiceTag is { } tag && (s.Equals(tag, StringComparison.OrdinalIgnoreCase) || s.StartsWith(tag + ".", StringComparison.OrdinalIgnoreCase))) return true;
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
        var hit = RuleText.Nsg(nsg.Get("rules")).Rules.FirstOrDefault(r => r.Inbound == inbound && RuleText.ProtoMatches(r.Protocol, _proto) && RuleText.PortMatches(r.Ports, _port)
            && AddressMatches(r.Source, src.Ip, src.Node, src.Subnet) && AddressMatches(r.Destination, dip, target, ix.Subnet(target)));
        if (hit is not null)
        {
            Add(stage, hit.Allow ? HopStatus.Pass : HopStatus.Fail, $"{nsg.Name}: {hit.Text}", hit.Allow ? "Regla que permite el tráfico." : "Regla que deniega el tráfico.", nsg.Id, subnet.Id);
            return hit.Allow;
        }
        // Reglas predeterminadas 65000, 65001 y 65500.
        var allowed = inbound ? src.Ip is not null && dip is not null : true;
        Add(stage, allowed ? HopStatus.Pass : HopStatus.Fail, $"{nsg.Name}: {(allowed ? dip is null ? "AllowInternetOutBound" : inbound ? "AllowVnetInBound" : "AllowVnetOutBound" : "DenyAllInBound")}",
            allowed ? "Regla predeterminada de Azure." : "Ninguna regla permite este tráfico de entrada y la predeterminada lo deniega.", nsg.Id, subnet.Id);
        return allowed;
    }

    // ------------------------------------------------------------------ red pública

    private bool ReachPublic(Source src, Node dst)
    {
        string? egress = null;
        var viaServiceEndpoint = false;
        if (src.Origin == Origin.Vnet)
        {
            var subnet = src.Subnet!;
            if (!Nsg(subnet, false, src, dst, null)) return false;
            var se = ix.Def(dst)?.ServiceEndpoint;
            if (se is not null && (subnet.Get("serviceEndpoints") ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Contains(se, StringComparer.OrdinalIgnoreCase))
            {
                viaServiceEndpoint = true;
                Add("Ruta", HopStatus.Pass, $"{subnet.Name}: service endpoint {se}", "El tráfico va por la red de Azure al endpoint público del servicio. Una UDR no puede desviarlo.", subnet.Id);
            }
            else if (!Egress(src, dst, out egress)) return false;
        }
        else if (src.Origin == Origin.OnPrem) Add("Ruta", HopStatus.Info, "Sale por el Internet de on-premises", "Este tramo queda fuera del modelo.", src.Node.Id);

        if (ix.Subnet(dst) is { } ds) return Nsg(ds, true, src, dst, null) && ApplianceIngress(dst);

        var def = ix.Def(dst);
        if (def?.Prop("publicNetworkAccess") is null) return true;
        switch (dst.Get("publicNetworkAccess"))
        {
            case null:
                return Missing("Firewall del servicio", dst, "publicNetworkAccess", $"No se ha declarado el acceso público de {dst.Name}.");
            case "disabled":
                if (src.Node.Service == "frontDoor" && src.Node.Get("privateOrigin") == "true" && src.Node.Get("sku") == "Premium")
                {
                    Add("Firewall del servicio", HopStatus.Pass, "Origen con Private Link", $"Front Door Premium llega a {dst.Name} por su propio private endpoint gestionado.", src.Node.Id, dst.Id);
                    return true;
                }
                Add("Firewall del servicio", HopStatus.Fail, "Acceso público deshabilitado", ix.PrivateEndpointsOf(dst).Any()
                    ? $"{dst.Name} solo admite private endpoints y este tráfico llega a su dirección pública. Corrige la resolución DNS o la integración del origen con la VNet."
                    : $"{dst.Name} no admite acceso público y no tiene private endpoint.", dst.Id);
                return false;
            case "enabled":
                Add("Firewall del servicio", HopStatus.Pass, "Acceso público abierto", $"{dst.Name} acepta conexiones desde cualquier red.", dst.Id);
                return true;
            default:
                if (dst.Get("allowedNetworks") is not { } nets) return Missing("Firewall del servicio", dst, "allowedNetworks", $"{dst.Name} limita las redes, pero no se ha declarado cuáles.");
                var list = nets.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var match = list.FirstOrDefault(x => viaServiceEndpoint && Same(x, src.Subnet!) || egress is not null && ix.Node(egress) is { } e && Same(x, e) || Same(x, src.Node)
                    || src.Node.Service == "frontDoor" && x.Equals("AzureFrontDoor.Backend", StringComparison.OrdinalIgnoreCase));
                Add("Firewall del servicio", match is null ? HopStatus.Fail : HopStatus.Pass, match is null ? "Red de origen no permitida" : $"Permitido por '{match}'",
                    match is null ? $"{dst.Name} solo admite: {nets}. Añade la salida del origen o usa un private endpoint." : $"Regla de red de {dst.Name}.", dst.Id);
                return match is not null;
        }
        static bool Same(string x, Node n) => x == n.Id || x.Equals(n.Name, StringComparison.OrdinalIgnoreCase);
    }

    private bool ApplianceIngress(Node dst)
    {
        if (dst.Service != "azureFirewall") return true;
        Add("Firewall", HopStatus.Info, $"{dst.Name} recibe el tráfico", "La publicación con DNAT no se evalúa.", dst.Id);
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
            var er = new EffectiveRoute(route.Prefix, RouteSource.User, "VirtualAppliance", Cidr.TryIp(route.Ip, out var ip) ? ip : null, udr, null, route.Text);
            if (!Appliance(src, subnet, er, dst, null, out _)) return false;
            egress = _appliances[^1].Appliance.Id;
            return true;
        }
        if (route is not null && !route.NextHop.Equals("Internet", StringComparison.OrdinalIgnoreCase))
        {
            var none = route.NextHop.Equals("None", StringComparison.OrdinalIgnoreCase);
            Add("Ruta", none ? HopStatus.Fail : HopStatus.Info, $"{subnet.Name}: {route.Text}", none ? "La UDR descarta la salida a Internet." : "Túnel forzado: el tráfico sale por la red on-premises, fuera del modelo.", subnet.Id, udr!.Id);
            return !none;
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
            Add("Ruta", HopStatus.Info, "Sale por las direcciones públicas de la plataforma", "Sin NAT Gateway ni firewall, el servicio usa sus direcciones de salida compartidas.", src.Node.Id);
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
                Add("Ruta", HopStatus.Info, "Salida predeterminada de Azure", "Funciona, pero con una IP que no controlas. Usa NAT Gateway o un firewall.", subnet.Id);
                return true;
            case "disabled":
                Add("Ruta", HopStatus.Fail, "Subnet privada sin método de salida", $"{subnet.Name} no tiene NAT Gateway, firewall ni IP pública para llegar a direcciones públicas.", subnet.Id);
                return false;
            default:
                return Missing("Ruta", subnet, "defaultOutboundAccess", "No hay NAT Gateway ni firewall. Las VNets nuevas son privadas por defecto: declara cómo sale esta subnet.");
        }
    }

    // ------------------------------------------------------------------ servicio e identidad

    private bool CheckPort(Node dst)
    {
        var def = ix.Def(dst)!;
        if (def.Prop("listenPorts") is not null)
        {
            if (dst.Get("listenPorts") is not { } lp) { Add("Protocolo", HopStatus.Info, "Puertos en escucha sin declarar", $"Se supone que {dst.Name} escucha en {_port}.", dst.Id); return true; }
            var ok = RuleText.PortMatches(lp.Replace(" ", ""), _port);
            Add("Protocolo", ok ? HopStatus.Pass : HopStatus.Fail, ok ? $"Escucha en {_port}" : $"No escucha en {_port}", $"Puertos declarados: {lp}.", dst.Id);
            return ok;
        }
        if (def.Ports.Length == 0) return true;
        var match = def.Ports.Any(p => p.Port == _port && p.Proto.Equals(_proto, StringComparison.OrdinalIgnoreCase));
        Add("Protocolo", match ? HopStatus.Pass : HopStatus.Fail, match ? $"{def.Name} atiende {_proto}/{_port}" : $"{def.Name} no atiende {_proto}/{_port}",
            match ? dst.Name : $"Puertos del servicio: {string.Join(", ", def.Ports.Select(p => $"{p.Proto}/{p.Port}"))}.", dst.Id);
        return match;
    }

    private Link? TrafficLink(Node from, Node to) =>
        ix.LinksOf(from, LinkKind.Traffic).Concat(ix.LinksOf(from, LinkKind.AgentTool)).FirstOrDefault(l => l.From == from.Id && l.To == to.Id);

    private bool CheckEncryption(Node from, Node to)
    {
        if (TrafficLink(from, to)?.Get("encrypted") is not "false") return true;
        Add("Cifrado", HopStatus.Info, "Tráfico sin cifrar", "La conexión funciona, pero está declarada sin cifrado en tránsito.", from.Id, to.Id);
        return true;
    }

    private bool CheckIdentity(Node from, Node to, Node dst)
    {
        var def = ix.Def(dst)!;
        if (def.DataRoles.Length == 0) return true;
        var link = TrafficLink(from, to);
        var auth = link?.Get("auth");
        if (auth is null)
        {
            Add("Identidad", HopStatus.Unknown, "Autenticación sin declarar", $"Añade una conexión de tráfico de {from.Name} a {to.Name} e indica cómo se autentica.", [from.Id, to.Id], $"{link?.Id ?? from.Id}.auth");
            return false;
        }
        if (auth is "key" or "password")
        {
            var off = dst.Get("localAuth") == "disabled";
            Add("Identidad", off ? HopStatus.Fail : HopStatus.Info, off ? "El servicio rechaza claves" : "Acceso con clave o contraseña", off
                ? $"{dst.Name} tiene deshabilitada la autenticación local. Usa managed identity." : "Funciona, pero obliga a custodiar y rotar un secreto.", from.Id, dst.Id);
            return !off;
        }
        if (auth == "none")
        {
            Add("Identidad", HopStatus.Fail, "Sin autenticación", $"{dst.Name} exige una identidad.", from.Id, dst.Id);
            return false;
        }
        if (auth is "obo" or "userToken")
        {
            Add("Identidad", HopStatus.Info, "Token del usuario", $"El acceso depende de los roles de cada usuario en {dst.Name}.", from.Id, dst.Id);
            return true;
        }
        var principals = Principals(from).ToList();
        if (principals.Count == 1 && from.Get("identity") is "none")
        {
            Add("Identidad", HopStatus.Fail, $"{from.Name} no tiene managed identity", "Asígnale una identidad de sistema o de usuario.", from.Id);
            return false;
        }
        var scopes = ix.Ancestors(dst).Append(dst).Append(to).Select(n => n.Id).ToHashSet();
        if (ix.Governance(dst, "resourceGroup") is { } rg) scopes.Add(rg.Id);
        var grants = principals.SelectMany(p => ix.LinksOf(p, LinkKind.Rbac).Where(l => l.From == p.Id && scopes.Contains(l.To))).ToList();
        var good = grants.FirstOrDefault(g => def.DataRoles.Contains(g.Get("role"), StringComparer.OrdinalIgnoreCase));
        if (good is not null)
        {
            Add("Identidad", HopStatus.Pass, good.Get("role")!, $"{ix.Node(good.From)!.Name} tiene un rol de datos en {ix.Node(good.To)!.Name}.", good.From, good.Id, good.To);
            return true;
        }
        if (grants.FirstOrDefault(g => g.Get("role") is null) is { } blank)
        {
            Add("Identidad", HopStatus.Unknown, "Rol sin declarar", "Hay una asignación, pero no se indica el rol.", [blank.Id], $"{blank.Id}.role");
            return false;
        }
        Add("Identidad", HopStatus.Fail, grants.Count > 0 ? $"'{grants[0].Get("role")}' no da acceso a los datos" : "Falta la asignación de rol",
            $"La identidad de {from.Name} necesita un rol de datos en {dst.Name}, por ejemplo {def.DataRoles[0]}.", from.Id, dst.Id);
        return false;
    }

    /// <summary>El recurso y sus identidades de usuario.</summary>
    private IEnumerable<Node> Principals(Node n) => ix.Linked(n, LinkKind.Association, "managedIdentity").Prepend(n);

    // ------------------------------------------------------------------ retorno

    private void CheckReturn(Source src, Node target, bool isPe)
    {
        if (src.Ip is not { } sip || target.Service == "onPremises" || ix.Subnet(target) is not { } ds) return;
        var statefuls = _appliances.Where(a => !a.Snat).Select(a => a.Appliance).ToList();
        if (isPe)
        {
            if (statefuls.Count > 0)
                Add("Retorno", HopStatus.Info, "Posible asimetría con el private endpoint", "Con reglas de red no hay SNAT hacia direcciones privadas. Microsoft recomienda reglas de aplicación o forzar SNAT.", statefuls[0].Id, target.Id);
            return;
        }
        if (_appliances.Count > 0 && statefuls.Count == 0)
        {
            Add("Retorno", HopStatus.Pass, "Respuesta por el mismo firewall", "El SNAT mantiene la simetría.", ds.Id);
            return;
        }
        var back = Routing.Select(ix, ds, sip);
        var via = back is { NextHop: "VirtualAppliance" } ? ix.Of("azureFirewall", "vm", "vmss", "loadBalancer").FirstOrDefault(n => ix.IpOf(n) == back.Ip) : null;
        if (statefuls.Count == 0 && via is null && back is { NextHop: not ("None" or "Internet") }) { Add("Retorno", HopStatus.Pass, "Respuesta por el mismo camino", $"{ds.Name}: {back.Text}", ds.Id); return; }
        if (via is not null && statefuls.Contains(via)) { Add("Retorno", HopStatus.Pass, $"Respuesta por {via.Name}", $"{ds.Name}: {back!.Text}", ds.Id, via.Id); return; }
        Add("Retorno", HopStatus.Fail, "Enrutamiento asimétrico", statefuls.Count > 0
            ? $"La ida pasa por {statefuls[0].Name}, pero {ds.Name} responde por '{back?.Text ?? "ninguna ruta"}'. El firewall descarta la conexión. Añade una UDR en {ds.Name}."
            : $"La ida es directa, pero {ds.Name} responde por '{back?.Text ?? "ninguna ruta"}'.", ds.Id);
    }

    // ------------------------------------------------------------------ registro

    private void Visit(Node n) { if (_r.Path.LastOrDefault() != n.Id) _r.Path.Add(n.Id); }
    private void Add(string stage, HopStatus s, string title, string detail, params string[] elements) => _r.Hops.Add(new(stage, s, title, detail, elements));
    private void Add(string stage, HopStatus s, string title, string detail, string[] elements, string? missing) => _r.Hops.Add(new(stage, s, title, detail, elements, missing));
    private bool Missing(string stage, Node n, string prop, string detail)
    {
        var label = ix.Def(n)?.Prop(prop)?.Label ?? prop;
        Add(stage, HopStatus.Unknown, $"Falta un dato: {label}", detail, [n.Id], $"{n.Id}.{prop}");
        return false;
    }
}
