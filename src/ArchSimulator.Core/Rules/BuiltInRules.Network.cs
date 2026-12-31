using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Proposals;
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
        yield return Requirement(
            "REQ-001",
            "El tráfico exigido llega",
            RequirementKind.MustReach,
            Fiabilidad,
            "Abre la traza del requisito para ver el salto que falla y corrígelo.",
            "network-watcher/connection-troubleshoot-overview"
        );
        yield return Requirement(
            "REQ-002",
            "El tráfico prohibido no llega",
            RequirementKind.MustNotReach,
            Seguridad,
            "Cierra el camino con un NSG, un firewall o el acceso público del servicio. Un rol o un DNS sin configurar no aíslan.",
            "security/fundamentals/network-best-practices"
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
                    .Where(x => x.Mode?.MinPrefix is not null && ix.Prefix(x.S) is not null)
                    .Select(x =>
                        Sized(
                            ix,
                            x,
                            x.Mode!.MinPrefix!.Value,
                            $"{x.S.Name} es /{ix.Prefix(x.S)!.Value.Prefix} y {x.N.Name} necesita al menos /{x.Mode.MinPrefix}."
                        )
                    )
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-007",
            "Delegación de subnets",
            Severity.High,
            Fiabilidad,
            "network",
            "Delega la subnet en el proveedor del servicio, o quita la delegación si el servicio no la admite.",
            L + "virtual-network/subnet-delegation-overview",
            ix =>
                Placed(ix)
                    .Where(x => x.Mode is { Delegation: not null } or { ForbidsDelegation: true })
                    .Select(x =>
                        x.Mode!.Delegation is { } wanted
                            ? Prop(
                                ix,
                                x.S,
                                "delegation",
                                d => d.Equals(wanted, StringComparison.OrdinalIgnoreCase),
                                $"debe delegarse en {wanted} para {x.N.Name}.",
                                wanted
                            )
                            : When(
                                string.IsNullOrWhiteSpace(x.S.Get("delegation")),
                                $"{x.S.Name} está delegada en {x.S.Get("delegation")} y {x.N.Name} exige una subnet sin delegar.",
                                x.S,
                                x.N
                            )
                    )
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-008",
            "Subnets dedicadas sin otros recursos",
            Severity.High,
            Fiabilidad,
            "network",
            "Mueve los demás recursos a otra subnet. Los private endpoints van en una propia.",
            L + "virtual-network/virtual-network-for-azure-services",
            ix =>
                Placed(ix)
                    .GroupBy(x => x.S)
                    // Un agente usa la red de su cuenta: cuentan como un solo ocupante.
                    .Select(g => (S: g.Key, All: g.ToList(), By: g.DistinctBy(x => ix.Host(x.N)).ToList()))
                    .Where(x => x.All.Any(o => o.Mode is { Sharing: not SubnetSharing.Any }))
                    .Select(x =>
                    {
                        var bad = x.By.Where(o => x.By.Any(other => ix.Host(other.N) != ix.Host(o.N) && !Shares(o, other))).ToList();
                        var check = When(
                            bad.Count == 0,
                            $"{x.S.Name} debe ser exclusiva de {string.Join(", ", bad.Select(b => b.N.Name))} y contiene: {string.Join(", ", x.By.Select(k => k.N.Name))}.",
                            [x.S, .. x.All.Select(o => o.N)]
                        );
                        return check with { Elements = [.. check.Elements, .. x.All.Select(o => o.Link?.Id).OfType<string>()] };
                    })
        )
        {
            Reviewed = NetworkReview,
        };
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
            "NET-045",
            "Un destino por private endpoint",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Deja un solo servicio en el private endpoint y crea uno propio para cada uno de los demás.",
            L + "private-link/private-endpoint-overview",
            ix =>
                ix.Of("privateEndpoint")
                    .Select(p => (Pe: p, To: ix.Linked(p, LinkKind.PrivateEndpoint).Where(n => n.Service != "privateEndpoint").Distinct().ToList()))
                    .Where(x => x.To.Count > 0)
                    .Select(x =>
                        When(
                            x.To.Count == 1,
                            $"{x.Pe.Name} apunta a {x.To.Count} servicios ({string.Join(", ", x.To.Select(n => n.Name))}) y Azure solo admite uno.",
                            [x.Pe, .. x.To]
                        )
                    )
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
        yield return new Rule(
            "NET-037",
            "Integración con VNet admitida por el plan",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Cambia a un plan que la admita o quita la integración.",
            L + "virtual-network/virtual-network-for-azure-services",
            ix => Placed(ix).Where(x => x.Kind == NetKind.Integration).Select(x => Admits(x.N, x.Kind, x.S, x.Link))
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-038",
            "Inyección en subnet admitida por el plan",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Cambia a un plan que la admita o saca el servicio de la subnet y usa integración y private endpoint.",
            L + "virtual-network/virtual-network-for-azure-services",
            ix => Placed(ix).Where(x => x.Kind == NetKind.Injection && ix.Def(x.N)?.Placement == Placement.Paas).Select(x => Admits(x.N, x.Kind, x.S, null))
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-039",
            "Private endpoint admitido por el plan del destino",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Cambia el destino a un plan compatible con Private Link.",
            L + "private-link/availability",
            ix =>
                ix.Arch.Links.Where(l => l.Kind == LinkKind.PrivateEndpoint)
                    .Select(l => (L: l, A: ix.Node(l.From), B: ix.Node(l.To)))
                    .Where(x => x.A is not null && x.B is not null)
                    .Select(x => x.A!.Service == "privateEndpoint" ? (x.L, Pe: x.A, To: x.B!) : (x.L, Pe: x.B!, To: x.A))
                    .Where(x => x.Pe.Service == "privateEndpoint" && NetworkProfiles.Of(x.To.Service, NetKind.PrivateEndpoint).Any())
                    .Select(x => Admits(x.To, NetKind.PrivateEndpoint, x.Pe, x.L))
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-040",
            "Modos de red compatibles",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Elige un solo modo: dentro de la subnet, o fuera de ella con integración y private endpoint.",
            L + "postgresql/network/concepts-networking-private-link",
            ix =>
                Placed(ix)
                    .Where(x => x.Kind == NetKind.Injection && x.Mode is not null && ix.Def(x.N)?.Placement == Placement.Paas)
                    .Select(x =>
                    {
                        var pes = x.Mode!.ExcludesPrivateEndpoint ? ix.PrivateEndpointsOf(x.N).ToList() : [];
                        var links = ix.LinksOf(x.N, LinkKind.VnetIntegration)
                            .Concat(pes.Count > 0 ? ix.LinksOf(x.N, LinkKind.PrivateEndpoint) : [])
                            .Select(l => l.Id)
                            .ToList();
                        return new Check(
                            links.Count == 0 ? RuleStatus.Pass : RuleStatus.Fail,
                            [x.N.Id, .. pes.Select(p => p.Id), .. links],
                            links.Count == 0 ? ""
                                : pes.Count > 0 ? $"{x.N.Name} está dentro de {x.S.Name} y en ese modo no admite private endpoints."
                                : $"{x.N.Name} ya está dentro de {x.S.Name}: no puede además integrarse con una VNet."
                        );
                    })
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-041",
            "Servicio y VNet en la misma región",
            Severity.Critical,
            Fiabilidad,
            "network",
            "Usa una VNet de la región del servicio y conéctala con las demás por peering.",
            L + "app-service/overview-vnet-integration",
            ix =>
                Placed(ix)
                    // Lo que está dentro hereda la región de la VNet, salvo que declare otra.
                    .Where(x => x.Kind == NetKind.Integration || x.N.Get("region") is not null)
                    .Select(x =>
                    {
                        // Los agentes de Foundry tampoco admiten una VNet de otra suscripción.
                        if (
                            ix.Host(x.N) is { Service: "foundryAccount" } account
                            && ix.Governance(account, "subscription") is { } here
                            && ix.Vnet(x.S) is { } far
                            && ix.Governance(far, "subscription") is { } there
                            && here != there
                        )
                            return new Check(
                                RuleStatus.Fail,
                                Ids(x.N, x.S, x.Link),
                                $"{account.Name} está en la suscripción {here.Name} y {far.Name} en {there.Name}: Foundry exige la misma suscripción."
                            );
                        var (mine, net) = (ix.Region(x.N), ix.Region(x.S));
                        return new Check(
                            mine is null || net is null ? RuleStatus.Unknown
                                : mine == net ? RuleStatus.Pass
                                : RuleStatus.Fail,
                            Ids(x.N, x.S, x.Link),
                            mine is null || net is null ? $"{x.N.Name}: falta la región de {(mine is null ? x.N.Name : ix.Vnet(x.S)?.Name ?? x.S.Name)}."
                                : mine == net ? ""
                                : $"{x.N.Name} está en {mine} y {ix.Vnet(x.S)?.Name ?? x.S.Name} en {net}: deben estar en la misma región.",
                            null,
                            mine is null || net is null ? "region" : null
                        );
                    })
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-042",
            "Una integración con VNet por servicio",
            Severity.High,
            Fiabilidad,
            "network",
            "Deja una sola subnet de integración y llega al resto de redes por peering.",
            L + "app-service/overview-vnet-integration",
            ix =>
                Placed(ix)
                    // Azure Batch asigna una subnet a cada pool.
                    .Where(x => x.Kind == NetKind.Integration && x.N.Service != "batch")
                    .GroupBy(x => x.N)
                    .Select(g =>
                        (
                            N: g.Key,
                            L: g.ToList(),
                            Max: g.Key.Service is var s && NetworkProfiles.Of(s, NetKind.Integration).ToList() is { Count: > 0 } m ? m.Max(k => k.Subnets) : 1
                        )
                    )
                    .Select(x => new Check(
                        x.L.Count <= x.Max ? RuleStatus.Pass : RuleStatus.Fail,
                        [x.N.Id, .. x.L.Select(k => k.Link!.Id)],
                        x.L.Count <= x.Max ? "" : $"{x.N.Name} se integra con {x.L.Count} subnets y admite {x.Max}."
                    ))
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-043",
            "Tamaño recomendado de subnet",
            Severity.Medium,
            Fiabilidad,
            "network",
            "Usa el tamaño que recomienda Microsoft para que el servicio pueda escalar y actualizarse.",
            L + "virtual-network/virtual-network-vnet-plan-design-arm",
            ix =>
                Placed(ix)
                    .Where(x => x.Mode?.RecommendedPrefix is not null && ix.Prefix(x.S) is not null)
                    .Select(x =>
                        Sized(
                            ix,
                            x,
                            x.Mode!.RecommendedPrefix!.Value,
                            $"{x.S.Name} es /{ix.Prefix(x.S)!.Value.Prefix} y Microsoft recomienda /{x.Mode.RecommendedPrefix} para {x.N.Name}."
                        )
                    )
        )
        {
            Reviewed = NetworkReview,
        };
        yield return new Rule(
            "NET-044",
            "Conexiones entre extremos válidos",
            Severity.High,
            Fiabilidad,
            "network",
            "Borra la conexión y dibújala entre los elementos correctos.",
            L + "virtual-network/virtual-networks-overview",
            ix =>
                ix.Arch.Links.Where(l => ix.Node(l.From) is not null && ix.Node(l.To) is not null)
                    .Select(l =>
                    {
                        var (from, to) = (ix.Node(l.From)!, ix.Node(l.To)!);
                        var error = LinkRules.Error(l.Kind, from, to);
                        // En estas, el sentido en que se dibuje no cambia el significado.
                        if (l.Kind is LinkKind.Peering or LinkKind.VnetIntegration or LinkKind.PrivateEndpoint or LinkKind.Association)
                            error =
                                error is null ? null
                                : LinkRules.Error(l.Kind, to, from) is null ? null
                                : error;
                        return new Check(
                            error is null ? RuleStatus.Pass : RuleStatus.Fail,
                            [l.Id, l.From, l.To],
                            error is null ? "" : $"{from.Name} -> {to.Name}: «{ServiceCatalog.Links[l.Kind].Label}» {error}"
                        );
                    })
        )
        {
            Reviewed = NetworkReview,
        };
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

    private static readonly DateOnly NetworkReview = new(2026, 12, 30);

    /// <summary>Un recurso en una subnet. Link es la integración; sin ella, está dentro. Mode falta si el plan no lo admite o no se conoce.</summary>
    private sealed record Occupant(Node N, Node S, NetKind Kind, Link? Link, NetMode? Mode);

    /// <summary>Servicios y las subnets que ocupan, por contención o por integración.</summary>
    private static IEnumerable<Occupant> Placed(ArchIndex ix)
    {
        foreach (var n in ix.Arch.Nodes.Where(n => n.Service != "subnet"))
        {
            // Lo que se ejecuta dentro de una plataforma usa la red de esta.
            if (ix.Host(n) == n && ix.Subnet(n) is { } own)
                yield return new(n, own, NetKind.Injection, null, NetworkSupport.Resolve(n, NetKind.Injection).Mode);
            foreach (var l in ix.LinksOf(n, LinkKind.VnetIntegration))
                if (ix.Node(l.From == n.Id ? l.To : l.From) is { Service: "subnet" } s)
                    yield return new(n, s, NetKind.Integration, l, NetworkSupport.Resolve(n, NetKind.Integration).Mode);
        }
    }

    /// <summary>¿Acepta el primero a este vecino en su subnet?</summary>
    private static bool Shares(Occupant one, Occupant other)
    {
        // Sin requisitos conocidos del vecino PaaS no se puede afirmar un conflicto: su plan ya se señala aparte.
        var unknown = other.Mode is null && NetworkSupport.Resolve(other.N, other.Kind).State != NetState.Supported;
        return one.Mode?.Sharing switch
        {
            SubnetSharing.OneInstance => false,
            SubnetSharing.SameService => unknown || Key(one) == Key(other),
            _ => true,
        };
        static string Key(Occupant p) => ServiceCatalog.Find(p.N.Service)?.SubnetName ?? p.Mode?.Delegation ?? p.N.Service;
    }

    private static Check Sized(ArchIndex ix, Occupant x, int max, string bad)
    {
        var ok = ix.Prefix(x.S)!.Value.Prefix <= max;
        return new(ok ? RuleStatus.Pass : RuleStatus.Fail, Ids(x.S, x.N, x.Link), ok ? "" : bad);
    }

    private static Check Admits(Node n, NetKind kind, Node other, Link? link)
    {
        var a = NetworkSupport.Resolve(n, kind);
        return new(
            a.State switch
            {
                NetState.Supported => RuleStatus.Pass,
                NetState.Unsupported => RuleStatus.Fail,
                _ => RuleStatus.Unknown,
            },
            Ids(n, other, link),
            NetworkSupport.Explain(n, kind, a),
            null,
            a.State == NetState.Unknown ? "sku" : null
        );
    }

    private static string[] Ids(Node a, Node b, Link? l) => l is null ? [a.Id, b.Id] : [a.Id, b.Id, l.Id];
}
