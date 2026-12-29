using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Rules.Pillar;
using static ArchSimulator.Core.Rules.Severity;

namespace ArchSimulator.Core.Rules;

public static partial class BuiltInRules
{
    /// <summary>SSH, RDP y WinRM.</summary>
    private static readonly int[] AdminPorts = [22, 3389, 5985, 5986];

    private static IEnumerable<IRule> Network()
    {
        yield return new Rule(
            "TRC-001",
            "Las conexiones declaradas funcionan",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Abre la traza de la conexión para ver el salto que falla y corrígelo.",
            L + "network-watcher/connection-troubleshoot-overview",
            ix =>
            {
                var engine = new TraceEngine(ix);
                return ix
                    .Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.From) is not null && ix.Node(l.To) is not null)
                    .Select(l =>
                    {
                        var r = engine.Trace(new(l.From, l.To, l.Get("protocol") ?? "Tcp", engine.PortOf(l, 443)));
                        var name = $"{ix.Node(l.From)!.Name} -> {ix.Node(l.To)!.Name}";
                        var stop = r.Hops.LastOrDefault(h => h.Status is HopStatus.Fail or HopStatus.Unknown);
                        return r.Outcome switch
                        {
                            TraceOutcome.Allowed => new Check(RuleStatus.Pass, [l.Id, l.From, l.To], ""),
                            TraceOutcome.Blocked => new Check(RuleStatus.Fail, [l.Id, l.From, l.To], $"{name}: {stop!.Title}. {stop.Detail}"),
                            _ => new Check(RuleStatus.Unknown, [l.Id, l.From, l.To], $"{name}: {stop!.Title}. {stop.Detail}", null, stop.Missing),
                        };
                    });
            }
        );
        yield return new Rule(
            "NET-001",
            "VNets con espacio de direcciones válido",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Declara uno o varios prefijos CIDR sin bits de host.",
            L + "virtual-network/concepts-and-best-practices",
            ix => ix.Of("vnet").Select(v => Prop(ix, v, "addressSpace", s => Cidr.TryParseList(s, out _), "el espacio de direcciones no es un CIDR válido."))
        );
        yield return new Rule(
            "NET-002",
            "Sin solapamiento entre redes conectadas",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Asigna rangos únicos con un plan IP corporativo o Azure Virtual Network Manager IPAM.",
            L + "cloud-adoption-framework/ready/azure-best-practices/plan-for-ip-addressing",
            ix =>
            {
                var nets = ix.Of("vnet")
                    .Select(v => (N: v, C: ix.AddressSpace(v)))
                    .Concat(ix.Of("virtualHub").Select(h => (N: h, C: Cidr.TryParse(h.Get("addressPrefix"), out var c) ? new List<Cidr> { c } : [])))
                    .Concat(ix.Of("onPremises").Select(o => (N: o, C: Cidr.TryParseList(o.Get("cidr"), out var l) ? l : [])))
                    .Where(x => x.C.Count > 0)
                    .ToList();
                var res = new List<Check>();
                for (var i = 0; i < nets.Count; i++)
                {
                    var (left, ranges) = nets[i];
                    foreach (var (right, others) in nets.Skip(i + 1))
                    {
                        var overlap = ranges.Any(a => others.Any(a.Overlaps));
                        res.Add(When(!overlap, $"{left.Name} y {right.Name} usan rangos solapados: no se pueden conectar.", left, right));
                    }
                }
                return res;
            }
        );
        yield return new Rule(
            "NET-003",
            "Subnets dentro de su VNet",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Usa un prefijo contenido en el espacio de direcciones de la VNet.",
            L + "virtual-network/virtual-network-manage-subnet",
            ix =>
                ix.Of("subnet")
                    .Select(s =>
                        ix.Vnet(s) is not { } v
                            ? Bad($"{s.Name} no está dentro de una VNet.", s)
                            : Prop(
                                ix,
                                s,
                                "prefix",
                                p => Cidr.TryParse(p, out var c) && ix.AddressSpace(v).Any(a => a.Contains(c)),
                                $"su prefijo no es válido o queda fuera de {v.Name} ({v.Get("addressSpace") ?? "sin espacio declarado"})."
                            )
                    )
        );
        yield return new Rule(
            "NET-004",
            "Subnets sin solapamiento",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Asigna prefijos disjuntos.",
            L + "virtual-network/virtual-network-vnet-plan-design-arm",
            ix =>
                ix.Of("vnet")
                    .SelectMany(v =>
                    {
                        var subs = ix.Children(v).Where(s => s.Service == "subnet" && ix.Prefix(s) is not null).ToList();
                        return subs.SelectMany(
                            (a, i) =>
                                subs.Skip(i + 1).Select(b => When(!ix.Prefix(a)!.Value.Overlaps(ix.Prefix(b)!.Value), $"{a.Name} y {b.Name} se solapan.", a, b))
                        );
                    })
        );
        yield return new Rule(
            "NET-005",
            "Nombre reservado de subnets dedicadas",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Renombra la subnet con el nombre exacto que exige el servicio.",
            L + "virtual-network/virtual-network-for-azure-services",
            ix =>
                ix.Arch.Nodes.Where(n => ix.Def(n)?.SubnetName is not null && ix.Subnet(n) is not null)
                    .Select(n =>
                        When(
                            ix.Subnet(n)!.Name == ix.Def(n)!.SubnetName,
                            $"{n.Name} exige una subnet llamada {ix.Def(n)!.SubnetName} y está en {ix.Subnet(n)!.Name}.",
                            n,
                            ix.Subnet(n)!
                        )
                    )
        );
        yield return new Rule(
            "NET-006",
            "Tamaño mínimo de subnet",
            Severity.High,
            Fiabilidad,
            "network",
            "Amplía la subnet: después de desplegar es difícil cambiarla.",
            L + "virtual-network/virtual-network-for-azure-services",
            ix =>
                Placed(ix)
                    .Where(x => ix.Def(x.N)?.MinSubnetPrefix is not null && ix.Prefix(x.S) is not null)
                    .Select(x =>
                        When(
                            ix.Prefix(x.S)!.Value.Prefix <= ix.Def(x.N)!.MinSubnetPrefix,
                            $"{x.S.Name} es /{ix.Prefix(x.S)!.Value.Prefix} y {ix.Def(x.N)!.Name} necesita al menos /{ix.Def(x.N)!.MinSubnetPrefix}.",
                            x.S,
                            x.N
                        )
                    )
        );
        yield return new Rule(
            "NET-007",
            "Delegación de subnets",
            Severity.High,
            Fiabilidad,
            "network",
            "Delega la subnet en el proveedor del servicio.",
            L + "virtual-network/subnet-delegation-overview",
            ix =>
                Placed(ix)
                    .Where(x => ix.Def(x.N)?.Delegation is not null)
                    .Select(x =>
                        Prop(
                            ix,
                            x.S,
                            "delegation",
                            d => d.Equals(ix.Def(x.N)!.Delegation, StringComparison.OrdinalIgnoreCase),
                            $"debe delegarse en {ix.Def(x.N)!.Delegation} para {x.N.Name}.",
                            ix.Def(x.N)!.Delegation
                        )
                    )
        );
        yield return new Rule(
            "NET-008",
            "Subnets dedicadas sin otros recursos",
            Severity.High,
            Fiabilidad,
            "network",
            "Mueve los demás recursos a otra subnet.",
            L + "virtual-network/virtual-network-for-azure-services",
            ix =>
                ix.Of("subnet")
                    .Select(s => (S: s, K: ix.Children(s).ToList()))
                    .Where(x => x.K.Any(k => ix.Def(k) is { } d && (d.SubnetName is not null || d.Id == "applicationGateway" || d.Delegation is not null)))
                    .Select(x =>
                        When(
                            x.K.Select(k => k.Service).Distinct().Count() == 1 || x.K.All(k => k.Service is "vpnGateway" or "expressRouteGateway"),
                            $"{x.S.Name} mezcla servicios que exigen una subnet dedicada: {string.Join(", ", x.K.Select(k => k.Name))}.",
                            [x.S, .. x.K]
                        )
                    )
        );
        yield return new Rule(
            "NET-009",
            "Private endpoints con destino",
            Severity.High,
            Fiabilidad,
            "network",
            "Conecta el private endpoint con el servicio al que da acceso.",
            L + "private-link/private-endpoint-overview",
            ix => ix.Of("privateEndpoint").Select(p => When(ix.PrivateEndpointTarget(p) is not null, $"{p.Name} no apunta a ningún servicio.", p))
        );
        yield return new Rule(
            "NET-010",
            "Private endpoints con registro DNS",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Enlaza el private endpoint con la zona privatelink del servicio.",
            L + "private-link/private-endpoint-dns",
            ix =>
                ix.Of("privateEndpoint")
                    .Where(p => ix.PrivateEndpointTarget(p) is not null)
                    .Select(p =>
                    {
                        var t = ix.PrivateEndpointTarget(p)!;
                        var zones = ix.ZonesFor(t);
                        return When(
                            zones.Length == 0 || ix.Linked(p, LinkKind.DnsLink, "privateDnsZone").Any(z => ix.IsZoneOf(t, z.Get("zoneName"))),
                            $"{p.Name} no registra {t.Name} en {string.Join(" / ", zones.Take(3))}: los clientes resolverán la dirección pública.",
                            p,
                            t
                        );
                    })
        );
        yield return new Rule(
            "NET-011",
            "Zonas DNS privadas enlazadas a una VNet",
            Severity.High,
            Fiabilidad,
            "network",
            "Enlaza la zona con la VNet del hub (DNS centralizado) o con cada VNet que la consulte.",
            L + "dns/private-dns-virtual-network-links",
            ix =>
                ix.Of("privateDnsZone")
                    .Select(z => When(ix.Linked(z, LinkKind.DnsLink, "vnet").Any(), $"{z.Name} no está enlazada a ninguna VNet: nadie puede consultarla.", z))
        );
        yield return new Rule(
            "NET-012",
            "NSG en las subnets",
            Severity.High,
            Seguridad,
            "network",
            "Asocia un NSG con reglas de mínimo privilegio.",
            L + "virtual-network/network-security-groups-overview",
            ix =>
                ix.Of("subnet")
                    .Where(s =>
                        s.Name is not ("AzureFirewallSubnet" or "GatewaySubnet" or "AzureFirewallManagementSubnet")
                        && (ix.Children(s).Any() || ix.Linked(s, LinkKind.VnetIntegration).Any())
                        && !ix.Children(s).All(c => c.Service == "dnsResolver")
                    )
                    .Select(s => When(ix.Associated(s, "nsg") is not null, $"{s.Name} no tiene NSG.", s))
        );
        yield return new Rule(
            "NET-013",
            "Puertos de gestión no expuestos a Internet",
            Severity.Critical,
            Seguridad,
            "network",
            "Elimina la regla y administra con Azure Bastion o acceso just-in-time.",
            L + "defender-for-cloud/just-in-time-access-overview",
            ix =>
                Nsgs(ix)
                    .Select(x =>
                        When(
                            !x.R.Any(r => Open(r) && AdminPorts.Any(p => RuleText.PortMatches(r.Ports, p))),
                            $"{x.N.Name} permite SSH, RDP o WinRM desde Internet.",
                            x.N
                        )
                    )
        );
        yield return new Rule(
            "NET-014",
            "Sin reglas de entrada totalmente abiertas",
            Severity.High,
            Seguridad,
            "network",
            "Limita origen, destino y puertos.",
            L + "security/fundamentals/network-best-practices",
            ix => Nsgs(ix).Select(x => When(!x.R.Any(r => Open(r) && r.Ports == "*"), $"{x.N.Name} permite cualquier puerto desde cualquier origen.", x.N))
        );
        yield return new Rule(
            "NET-015",
            "Salida a Internet controlada",
            Severity.High,
            Seguridad,
            "network",
            "Enruta 0.0.0.0/0 a Azure Firewall o, como mínimo, asocia un NAT Gateway.",
            L + "virtual-network/ip-services/default-outbound-access",
            ix =>
                ix.Of("subnet")
                    .Where(s => ix.Children(s).Any(c => Compute.Contains(c.Service)) || ix.Linked(s, LinkKind.VnetIntegration).Any())
                    .Select(s =>
                    {
                        var fw =
                            ix.Associated(s, "routeTable") is { } u
                            && RuleText
                                .Routes(u.Get("routes"))
                                .Rules.Any(r => r.Prefix.Prefix == 0 && !r.NextHop.Equals("Internet", StringComparison.OrdinalIgnoreCase));
                        return When(fw || ix.Associated(s, "natGateway") is not null, $"{s.Name} no define por dónde sale a Internet.", s);
                    })
        );
        yield return new Rule(
            "NET-016",
            "Cómputo sin IP pública directa",
            Severity.Critical,
            Seguridad,
            "network",
            "Quita la IP pública y publica mediante Application Gateway, Front Door o Load Balancer.",
            L + "security/fundamentals/network-best-practices",
            ix => Each(ix, "publicIp", v => v == "false", "tiene IP pública directa.", "false", "vm", "vmss")
        );
        yield return new Rule(
            "NET-017",
            "WAF delante de lo publicado en Internet",
            Severity.Critical,
            Seguridad,
            "webProtection",
            "Publica por Front Door Premium o Application Gateway WAF_v2.",
            L + "web-application-firewall/overview",
            ix =>
                ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.From)?.Service == "internet")
                    .Select(l => ix.Node(l.To)!)
                    // Traffic Manager solo responde DNS: lo que queda expuesto son sus endpoints.
                    .SelectMany(n =>
                        n.Service == "trafficManager" ? ix.LinksOf(n, LinkKind.Traffic).Where(l => l.From == n.Id).Select(l => ix.Node(l.To)!) : [n]
                    )
                    .Distinct()
                    .Where(n => n.Service is not ("bastion" or "virtualDesktop" or "vpnGateway" or "entraId"))
                    .Select(n => When(n.Service is "frontDoor" or "applicationGateway", $"{n.Name} recibe tráfico de Internet sin WAF delante.", n))
        );
        yield return new Rule(
            "NET-018",
            "WAF en modo prevención",
            Severity.High,
            Seguridad,
            "webProtection",
            "Cambia a prevención después de ajustar los falsos positivos.",
            L + "web-application-firewall/ag/best-practices",
            ix => Each(ix, "wafMode", In("prevention"), "el WAF no bloquea ataques.", "prevention")
        );
        yield return new Rule(
            "NET-019",
            "Protección DDoS en IP públicas",
            Severity.Medium,
            Seguridad,
            "webProtection",
            "Asocia DDoS Network Protection a la VNet que tiene IP públicas.",
            L + "ddos-protection/ddos-protection-overview",
            ix =>
                ix.Of("vnet")
                    .Where(v => ix.Descendants(v).Any(n => n.Get("publicIp") == "true"))
                    .Select(v => When(ix.Associated(v, "ddosProtection") is not null, $"{v.Name} tiene IP públicas sin DDoS Network Protection.", v))
        );
        yield return new Rule(
            "NET-020",
            "Sintaxis de reglas y rutas",
            Severity.Critical,
            Fiabilidad,
            "network",
            $"NSG: {RuleText.NsgFormat}. Rutas: {RuleText.RouteFormat}. Firewall: {RuleText.FwFormat}.",
            L + "virtual-network/network-security-groups-overview",
            ix =>
                ix.Of("nsg")
                    .Select(n => Syntax(n, RuleText.Nsg(n.Get("rules")).Errors))
                    .Concat(ix.Of("routeTable").Select(n => Syntax(n, RuleText.Routes(n.Get("routes")).Errors)))
                    .Concat(ix.Of("azureFirewall").Select(n => Syntax(n, RuleText.Firewall(n.Get("rules")).Errors)))
        );
        yield return new Rule(
            "NET-021",
            "Rutas hacia equipos existentes",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Usa la IP privada del firewall o NVA.",
            L + "virtual-network/virtual-networks-udr-overview",
            ix =>
                ix.Of("routeTable")
                    .SelectMany(t =>
                        RuleText
                            .Routes(t.Get("routes"))
                            .Rules.Where(r => r.Ip is not null)
                            .Select(r =>
                                When(
                                    ix.Of(ArchIndex.Appliances).Any(n => ix.IpOf(n) is { } ip && Cidr.Ip(ip) == r.Ip),
                                    $"{t.Name} envía tráfico a {r.Ip}, que no es ningún equipo del diagrama.",
                                    t
                                )
                            )
                    )
        );
        yield return new Rule(
            "NET-022",
            "Inspección centralizada entre VNets",
            Severity.High,
            Seguridad,
            "network",
            "Usa una topología hub-spoke con Azure Firewall en el hub, o Virtual WAN con hub seguro.",
            L + "architecture/networking/architecture/hub-spoke",
            ix =>
                ix.Of("vnet").Count() < 3
                    ? []
                    :
                    [
                        When(
                            ix.Has("azureFirewall") || ix.Of("vm").Any(v => v.Get("ipForwarding") == "true"),
                            "Hay tres o más VNets sin un firewall central que inspeccione el tráfico entre ellas.",
                            [.. ix.Of("vnet")]
                        ),
                    ]
        );
        yield return new Rule(
            "NET-023",
            "Threat intelligence en Azure Firewall",
            Severity.Medium,
            Seguridad,
            "monitoring",
            "Configura «Alert and deny».",
            L + "firewall/threat-intel",
            ix => Each(ix, "threatIntel", In("deny"), "no bloquea destinos maliciosos conocidos.", "deny")
        );
        yield return new Rule(
            "NET-024",
            "IDPS con datos sensibles",
            Severity.Medium,
            Seguridad,
            "monitoring",
            "Usa Azure Firewall Premium con IDPS en modo bloqueo.",
            L + "firewall/premium-features",
            ix => Sensitive(ix) ? Each(ix, "idps", In("deny"), "no bloquea intrusiones y la arquitectura trata datos sensibles.", "deny") : []
        );
        yield return new Rule(
            "NET-025",
            "Acceso administrativo por Bastion",
            Severity.Medium,
            Seguridad,
            "access",
            "Añade Azure Bastion en el hub.",
            L + "bastion/bastion-overview",
            ix => ix.Of("vm").Any() ? [When(ix.Has("bastion"), "Hay máquinas virtuales y ningún Azure Bastion para administrarlas.", [.. ix.Of("vm")])] : []
        );
        yield return new Rule(
            "NET-026",
            "Flow logs de VNet",
            Severity.Medium,
            Operacion,
            "logging",
            "Activa flow logs de VNet hacia Storage y Traffic Analytics.",
            L + "network-watcher/vnet-flow-logs-overview",
            ix => Each(ix, "flowLogs", True, "no registra los flujos de red.", "true")
        );
        yield return new Rule(
            "NET-027",
            "API de AKS privada",
            Severity.High,
            Seguridad,
            "network",
            "Usa un clúster privado o integración del API server con la VNet.",
            L + "aks/private-clusters",
            ix => Each(ix, "privateCluster", True, "expone el API server a Internet.", "true")
        );
        yield return new Rule(
            "NET-028",
            "Origen de Front Door protegido",
            Severity.High,
            Seguridad,
            "webProtection",
            "Usa Front Door Premium con Private Link hacia el origen. Static Web Apps no lo admite: limita su acceso a AzureFrontDoor.Backend.",
            L + "frontdoor/private-link",
            ix =>
                ix.Of("frontDoor")
                    .SelectMany(f =>
                    {
                        var origins = ix.LinksOf(f, LinkKind.Traffic).Where(l => l.From == f.Id).Select(l => ix.Node(l.To)!).ToList();
                        var sites = origins.Where(o => o.Service == "staticWebApp").ToList();
                        var checks = sites.Select(s =>
                            s.Get("publicNetworkAccess") == "selected"
                                ? Prop(
                                    ix,
                                    s,
                                    "allowedNetworks",
                                    v =>
                                        v.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                            .All(x => x.Equals("AzureFrontDoor.Backend", StringComparison.OrdinalIgnoreCase)),
                                    "admite tráfico que no pasa por Front Door y el WAF se puede eludir.",
                                    "AzureFrontDoor.Backend"
                                )
                                : Prop(
                                    ix,
                                    s,
                                    "publicNetworkAccess",
                                    v => v == "disabled",
                                    "se alcanza por Internet sin pasar por Front Door y el WAF se puede eludir.",
                                    "selected"
                                )
                        );
                        return sites.Count > 0 && sites.Count == origins.Count
                            ? checks
                            : checks.Append(Prop(ix, f, "privateOrigin", True, "el origen se alcanza por Internet y el WAF se puede eludir.", "true"));
                    })
        );
        yield return new Rule(
            "NET-030",
            "API de Static Web Apps admitida",
            Severity.High,
            Fiabilidad,
            "network",
            "Enlaza una sola API, en Functions, App Service, Container Apps o API Management, y accede a los datos desde ella.",
            L + "static-web-apps/apis-overview",
            ix =>
                ix.Of("staticWebApp")
                    .Select(s => (S: s, To: ix.LinksOf(s, LinkKind.Traffic).Where(l => l.From == s.Id).Select(l => ix.Node(l.To)!).Distinct().ToList()))
                    // El inicio de sesión y las API externas se llaman desde el navegador.
                    .Select(x => (x.S, To: x.To.Where(t => t.Service is not ("entraId" or "externalApi" or "internet")).ToList()))
                    .Where(x => x.To.Count > 0)
                    .Select(x =>
                        When(
                            x.To.Count == 1 && ArchIndex.StaticWebAppApis.Contains(x.To[0].Service),
                            x.To.Count > 1
                                ? $"{x.S.Name} solo puede enlazar una API y se conecta a {string.Join(", ", x.To.Select(t => t.Name))}."
                                : $"{x.S.Name} no puede conectarse directamente a {x.To[0].Name}.",
                            [x.S, .. x.To]
                        )
                    )
        );
        yield return new Rule(
            "NET-031",
            "Cargas dentro de su plataforma",
            Severity.High,
            Fiabilidad,
            "network",
            "Colócalo dentro del elemento que lo ejecuta.",
            L + "architecture/guide/choose-azure-container-service",
            ix =>
                ix.Of("pod", "containerApp", "virtualHub")
                    .Select(n =>
                        When(
                            ix.Parent(n)?.Service == ix.Def(n)!.Parents[0],
                            $"{n.Name} debe estar dentro de {ServiceCatalog.Get(ix.Def(n)!.Parents[0]).Name}.",
                            n
                        )
                    )
        );
        yield return new Rule(
            "NET-032",
            "Subnet de SQL Managed Instance preparada",
            Severity.High,
            Fiabilidad,
            "network",
            "Asocia un NSG y una tabla de rutas: el servicio los exige.",
            L + "azure-sql/managed-instance/connectivity-architecture-overview",
            ix =>
                ix.Of("sqlManagedInstance")
                    .Where(m => ix.Subnet(m) is not null)
                    .Select(m => (M: m, S: ix.Subnet(m)!))
                    .Select(x =>
                        When(
                            ix.Associated(x.S, "nsg") is not null && ix.Associated(x.S, "routeTable") is not null,
                            $"{x.S.Name} necesita NSG y tabla de rutas para alojar {x.M.Name}.",
                            x.S,
                            x.M
                        )
                    )
        );
        yield return new Rule(
            "NET-033",
            "Private Link Service con balanceador",
            Severity.High,
            Fiabilidad,
            "network",
            "Asócialo a un Load Balancer de SKU Standard.",
            L + "private-link/private-link-service-overview",
            ix =>
                ix.Of("privateLinkService")
                    .Select(p =>
                        ix.Linked(p, LinkKind.Association, "loadBalancer").FirstOrDefault() is { } lb
                            ? Prop(ix, lb, "sku", v => v == "Standard", $"{p.Name} solo admite balanceadores Standard.", "Standard")
                            : Bad($"{p.Name} no está asociado a ningún Load Balancer.", p)
                    )
        );
        yield return new Rule(
            "NET-034",
            "Rango del hub de Virtual WAN",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Usa al menos /24. Microsoft recomienda /23, o /22 si aloja Azure Firewall.",
            L + "virtual-wan/hub-settings",
            ix => Each(ix, "addressPrefix", v => Cidr.TryParse(v, out var c) && c.Prefix <= 24, "su rango no es válido o es menor que /24.", null)
        );
        yield return new Rule(
            "NET-035",
            "Tráfico de Virtual WAN inspeccionado",
            Severity.High,
            Seguridad,
            "network",
            "Coloca un Azure Firewall en el hub y activa routing intent para el tráfico privado y el de Internet.",
            L + "virtual-wan/how-to-routing-policies",
            ix =>
                ix.Of("virtualHub")
                    .Select(h =>
                        h.Get("routingIntent") is null or "none" || ix.Children(h).Any(n => n.Service == "azureFirewall")
                            ? Prop(ix, h, "routingIntent", v => v != "none", "ningún firewall inspecciona el tráfico entre sus redes.")
                            : Bad($"{h.Name} envía tráfico a un firewall que no existe.", h)
                    )
        );
        yield return new Rule(
            "NET-036",
            "Databricks con dos subnets",
            Severity.High,
            Fiabilidad,
            "network",
            "Conéctalo con una subnet de hosts y otra de contenedores, en la misma VNet.",
            L + "databricks/security/network/classic/vnet-inject",
            ix =>
                ix.Of("databricks")
                    .Select(d => (D: d, S: ix.Linked(d, LinkKind.VnetIntegration, "subnet").ToList()))
                    .Where(x => x.S.Count > 0)
                    .Select(x =>
                        When(
                            x.S.Count == 2 && ix.Vnet(x.S[0]) == ix.Vnet(x.S[1]),
                            $"{x.D.Name} necesita exactamente dos subnets de la misma VNet.",
                            [x.D, .. x.S]
                        )
                    )
        );
        yield return new Rule(
            "NET-029",
            "Direccionamiento privado",
            Severity.Medium,
            Fiabilidad,
            "network",
            "Usa rangos RFC 1918.",
            L + "cloud-adoption-framework/ready/azure-best-practices/plan-for-ip-addressing",
            ix =>
                ix.Of("vnet")
                    .Where(v => ix.AddressSpace(v).Count > 0)
                    .Select(v =>
                        When(
                            ix.AddressSpace(v).All(c => Cidr.PrivateRanges.Any(p => p.Contains(c))),
                            $"{v.Name} usa direcciones públicas como espacio privado.",
                            v
                        )
                    )
        );
    }

    private static Check Syntax(Node n, List<string> errors) => When(errors.Count == 0, $"{n.Name}: no se entiende «{errors.FirstOrDefault()}».", n);

    private static IEnumerable<(Node N, List<NsgRule> R)> Nsgs(ArchIndex ix) => ix.Of("nsg").Select(n => (n, RuleText.Nsg(n.Get("rules")).Rules));

    private static bool Open(NsgRule r) =>
        r is { Allow: true, Inbound: true }
        && (
            r.Source is "*" or "0.0.0.0/0"
            || r.Source.Equals("Any", StringComparison.OrdinalIgnoreCase)
            || r.Source.Equals("Internet", StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>Servicios y la subnet que ocupan, por contención o por integración.</summary>
    private static IEnumerable<(Node N, Node S)> Placed(ArchIndex ix) =>
        ix
            .Arch.Nodes.Where(n => n.Service != "subnet")
            .Select(n => (N: n, S: ix.Subnet(n) ?? ix.Linked(n, LinkKind.VnetIntegration, "subnet").FirstOrDefault()))
            .Where(x => x.S is not null)!;
}
