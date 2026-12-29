using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Rules.Pillar;
using static ArchSimulator.Core.Rules.Severity;

namespace ArchSimulator.Core.Rules;

public static partial class BuiltInRules
{
    private const string L = "https://learn.microsoft.com/azure/";
    public static IReadOnlyList<IRule> All { get; } = [.. Network(), .. Security(), .. Reliability(), .. Platform(), .. Ai()];

    // ---- constructores de resultados
    private static Check Ok(params Node[] n) => new(RuleStatus.Pass, Ids(n), "");
    private static Check Bad(string m, params Node[] n) => new(RuleStatus.Fail, Ids(n), m);
    private static Check Dunno(string m, string? prop, params Node[] n) => new(RuleStatus.Unknown, Ids(n), m, null, prop);
    private static string[] Ids(Node[] n) => n.Select(x => x.Id).ToArray();
    private static Check When(bool ok, string bad, params Node[] n) => ok ? Ok(n) : Bad(bad, n);

    /// <summary>Comprueba una propiedad: ausente es desconocido.</summary>
    private static Check Prop(ArchIndex ix, Node n, string key, Func<string, bool> ok, string bad, string? fix = null)
    {
        var v = n.Get(key);
        var label = ix.Def(n)?.Prop(key)?.Label ?? key;
        var f = fix is null ? null : new PropFix(n.Id, key, fix);
        return v is null ? new(RuleStatus.Unknown, [n.Id], $"{n.Name}: no se ha declarado «{label}».", f, key)
            : ok(v) ? Ok(n) : new(RuleStatus.Fail, [n.Id], $"{n.Name}: {bad}", f);
    }

    private static IEnumerable<Check> Each(ArchIndex ix, string key, Func<string, bool> ok, string bad, string? fix, params string[] services) =>
        (services.Length > 0 ? ix.Of(services) : ix.Arch.Nodes.Where(n => ix.Def(n)?.Prop(key) is not null)).Select(n => Prop(ix, n, key, ok, bad, fix));

    private static bool True(string v) => v == "true";
    private static Func<string, bool> AtLeast(int min) => v => int.TryParse(v, out var i) && i >= min;
    private static Func<string, bool> In(params string[] o) => v => o.Contains(v, StringComparer.OrdinalIgnoreCase);

    private static bool Sensitive(ArchIndex ix) => ix.Arch.Meta.DataClassification is "confidential" or "restricted";
    private static bool Critical(ArchIndex ix) => ix.Arch.Meta.Criticality is "high" or "missionCritical";
    private static bool HasWorkload(ArchIndex ix) => Evaluator.Workload(ix).Any();
    private static bool HasAi(ArchIndex ix) => ix.Of("foundryModel", "agentService", "foundryAccount").Any();
    private static readonly string[] Compute = ["vm", "vmss", "aks", "appService", "functionApp", "containerApps"];
    private static readonly string[] Data = ["sqlDatabase", "postgres", "cosmosDb", "storage"];
    private static bool Encrypts(string v) => v is "1.2" or "1.3";

    // ================================================================= RED
    private static IEnumerable<IRule> Network()
    {
        yield return new Rule("TRC-001", "Las conexiones declaradas funcionan", Severity.Critical, Fiabilidad, "network", "Abre la traza de la conexión para ver el salto que falla y corrígelo.", L + "network-watcher/connection-troubleshoot-overview", ix =>
        {
            var engine = new TraceEngine(ix);
            return ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.From) is not null && ix.Node(l.To) is not null).Select(l =>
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
        });
        yield return new Rule("NET-001", "VNets con espacio de direcciones válido", Severity.Critical, Fiabilidad, "network", "Declara uno o varios prefijos CIDR sin bits de host.", L + "virtual-network/concepts-and-best-practices", ix =>
            ix.Of("vnet").Select(v => Prop(ix, v, "addressSpace", s => Cidr.TryParseList(s, out _), "el espacio de direcciones no es un CIDR válido.")));
        yield return new Rule("NET-002", "Sin solapamiento entre redes conectadas", Severity.Critical, Fiabilidad, "network", "Asigna rangos únicos con un plan IP corporativo o Azure Virtual Network Manager IPAM.", L + "cloud-adoption-framework/ready/azure-best-practices/plan-for-ip-addressing", ix =>
        {
            var nets = ix.Of("vnet").Select(v => (N: v, C: ix.AddressSpace(v))).Concat(ix.Of("onPremises").Select(o => (N: o, C: Cidr.TryParseList(o.Get("cidr"), out var l) ? l : []))).Where(x => x.C.Count > 0).ToList();
            var res = new List<Check>();
            for (var i = 0; i < nets.Count; i++)
                for (var j = i + 1; j < nets.Count; j++)
                    res.Add(When(!nets[i].C.Any(a => nets[j].C.Any(a.Overlaps)), $"{nets[i].N.Name} y {nets[j].N.Name} usan rangos solapados: no se pueden conectar.", nets[i].N, nets[j].N));
            return res;
        });
        yield return new Rule("NET-003", "Subnets dentro de su VNet", Severity.Critical, Fiabilidad, "network", "Usa un prefijo contenido en el espacio de direcciones de la VNet.", L + "virtual-network/virtual-network-manage-subnet", ix =>
            ix.Of("subnet").Select(s => ix.Vnet(s) is not { } v ? Bad($"{s.Name} no está dentro de una VNet.", s)
                : Prop(ix, s, "prefix", p => Cidr.TryParse(p, out var c) && ix.AddressSpace(v).Any(a => a.Contains(c)), $"su prefijo no es válido o queda fuera de {v.Name} ({v.Get("addressSpace") ?? "sin espacio declarado"}).")));
        yield return new Rule("NET-004", "Subnets sin solapamiento", Severity.Critical, Fiabilidad, "network", "Asigna prefijos disjuntos.", L + "virtual-network/virtual-network-vnet-plan-design-arm", ix =>
            ix.Of("vnet").SelectMany(v =>
            {
                var subs = ix.Children(v).Where(s => s.Service == "subnet" && ix.Prefix(s) is not null).ToList();
                return subs.SelectMany((a, i) => subs.Skip(i + 1).Select(b => When(!ix.Prefix(a)!.Value.Overlaps(ix.Prefix(b)!.Value), $"{a.Name} y {b.Name} se solapan.", a, b)));
            }));
        yield return new Rule("NET-005", "Nombre reservado de subnets dedicadas", Severity.Critical, Fiabilidad, "network", "Renombra la subnet con el nombre exacto que exige el servicio.", L + "virtual-network/virtual-network-for-azure-services", ix =>
            ix.Arch.Nodes.Where(n => ix.Def(n)?.SubnetName is not null && ix.Subnet(n) is not null).Select(n =>
                When(ix.Subnet(n)!.Name == ix.Def(n)!.SubnetName, $"{n.Name} exige una subnet llamada {ix.Def(n)!.SubnetName} y está en {ix.Subnet(n)!.Name}.", n, ix.Subnet(n)!)));
        yield return new Rule("NET-006", "Tamaño mínimo de subnet", Severity.High, Fiabilidad, "network", "Amplía la subnet: después de desplegar es difícil cambiarla.", L + "virtual-network/virtual-network-for-azure-services", ix =>
            Placed(ix).Where(x => ix.Def(x.N)?.MinSubnetPrefix is not null && ix.Prefix(x.S) is not null).Select(x =>
                When(ix.Prefix(x.S)!.Value.Prefix <= ix.Def(x.N)!.MinSubnetPrefix, $"{x.S.Name} es /{ix.Prefix(x.S)!.Value.Prefix} y {ix.Def(x.N)!.Name} necesita al menos /{ix.Def(x.N)!.MinSubnetPrefix}.", x.S, x.N)));
        yield return new Rule("NET-007", "Delegación de subnets", Severity.High, Fiabilidad, "network", "Delega la subnet en el proveedor del servicio.", L + "virtual-network/subnet-delegation-overview", ix =>
            Placed(ix).Where(x => ix.Def(x.N)?.Delegation is not null).Select(x => Prop(ix, x.S, "delegation", d => d.Equals(ix.Def(x.N)!.Delegation, StringComparison.OrdinalIgnoreCase), $"debe delegarse en {ix.Def(x.N)!.Delegation} para {x.N.Name}.", ix.Def(x.N)!.Delegation)));
        yield return new Rule("NET-008", "Subnets dedicadas sin otros recursos", Severity.High, Fiabilidad, "network", "Mueve los demás recursos a otra subnet.", L + "virtual-network/virtual-network-for-azure-services", ix =>
            ix.Of("subnet").Select(s => (S: s, K: ix.Children(s).ToList())).Where(x => x.K.Any(k => ix.Def(k) is { } d && (d.SubnetName is not null || d.Id == "applicationGateway" || d.Delegation is not null)))
                .Select(x => When(x.K.Select(k => k.Service).Distinct().Count() == 1 || x.K.All(k => k.Service is "vpnGateway" or "expressRouteGateway"), $"{x.S.Name} mezcla servicios que exigen una subnet dedicada: {string.Join(", ", x.K.Select(k => k.Name))}.", [x.S, .. x.K])));
        yield return new Rule("NET-009", "Private endpoints con destino", Severity.High, Fiabilidad, "network", "Conecta el private endpoint con el servicio al que da acceso.", L + "private-link/private-endpoint-overview", ix =>
            ix.Of("privateEndpoint").Select(p => When(ix.PrivateEndpointTarget(p) is not null, $"{p.Name} no apunta a ningún servicio.", p)));
        yield return new Rule("NET-010", "Private endpoints con registro DNS", Severity.Critical, Fiabilidad, "network", "Enlaza el private endpoint con la zona privatelink del servicio.", L + "private-link/private-endpoint-dns", ix =>
            ix.Of("privateEndpoint").Where(p => ix.PrivateEndpointTarget(p) is not null).Select(p =>
            {
                var t = ix.PrivateEndpointTarget(p)!;
                var zones = ix.ZonesFor(t);
                return When(zones.Length == 0 || ix.Linked(p, LinkKind.DnsLink, "privateDnsZone").Any(z => zones.Contains(z.Get("zoneName"), StringComparer.OrdinalIgnoreCase)),
                    $"{p.Name} no registra {t.Name} en {string.Join(" / ", zones.Take(3))}: los clientes resolverán la dirección pública.", p, t);
            }));
        yield return new Rule("NET-011", "Zonas DNS privadas enlazadas a una VNet", Severity.High, Fiabilidad, "network", "Enlaza la zona con la VNet del hub (DNS centralizado) o con cada VNet que la consulte.", L + "dns/private-dns-virtual-network-links", ix =>
            ix.Of("privateDnsZone").Select(z => When(ix.Linked(z, LinkKind.DnsLink, "vnet").Any(), $"{z.Name} no está enlazada a ninguna VNet: nadie puede consultarla.", z)));
        yield return new Rule("NET-012", "NSG en las subnets", Severity.High, Seguridad, "network", "Asocia un NSG con reglas de mínimo privilegio.", L + "virtual-network/network-security-groups-overview", ix =>
            ix.Of("subnet").Where(s => s.Name is not ("AzureFirewallSubnet" or "GatewaySubnet" or "AzureFirewallManagementSubnet") && (ix.Children(s).Any() || ix.Linked(s, LinkKind.VnetIntegration).Any()) && !ix.Children(s).All(c => c.Service == "dnsResolver"))
                .Select(s => When(ix.Associated(s, "nsg") is not null, $"{s.Name} no tiene NSG.", s)));
        yield return new Rule("NET-013", "Puertos de gestión no expuestos a Internet", Severity.Critical, Seguridad, "network", "Elimina la regla y administra con Azure Bastion o acceso just-in-time.", L + "defender-for-cloud/just-in-time-access-overview", ix =>
            Nsgs(ix).Select(x => When(!x.R.Any(r => Open(r) && new[] { 22, 3389, 5985, 5986 }.Any(p => RuleText.PortMatches(r.Ports, p))), $"{x.N.Name} permite SSH, RDP o WinRM desde Internet.", x.N)));
        yield return new Rule("NET-014", "Sin reglas de entrada totalmente abiertas", Severity.High, Seguridad, "network", "Limita origen, destino y puertos.", L + "security/fundamentals/network-best-practices", ix =>
            Nsgs(ix).Select(x => When(!x.R.Any(r => Open(r) && r.Ports == "*"), $"{x.N.Name} permite cualquier puerto desde cualquier origen.", x.N)));
        yield return new Rule("NET-015", "Salida a Internet controlada", Severity.High, Seguridad, "network", "Enruta 0.0.0.0/0 a Azure Firewall o, como mínimo, asocia un NAT Gateway.", L + "virtual-network/ip-services/default-outbound-access", ix =>
            ix.Of("subnet").Where(s => ix.Children(s).Any(c => Compute.Contains(c.Service)) || ix.Linked(s, LinkKind.VnetIntegration).Any()).Select(s =>
            {
                var fw = ix.Associated(s, "routeTable") is { } u && RuleText.Routes(u.Get("routes")).Rules.Any(r => r.Prefix.Prefix == 0 && !r.NextHop.Equals("Internet", StringComparison.OrdinalIgnoreCase));
                return When(fw || ix.Associated(s, "natGateway") is not null, $"{s.Name} no define por dónde sale a Internet.", s);
            }));
        yield return new Rule("NET-016", "Cómputo sin IP pública directa", Severity.Critical, Seguridad, "network", "Quita la IP pública y publica mediante Application Gateway, Front Door o Load Balancer.", L + "security/fundamentals/network-best-practices", ix =>
            Each(ix, "publicIp", v => v == "false", "tiene IP pública directa.", "false", "vm", "vmss"));
        yield return new Rule("NET-017", "WAF delante de lo publicado en Internet", Severity.Critical, Seguridad, "webProtection", "Publica por Front Door Premium o Application Gateway WAF_v2.", L + "web-application-firewall/overview", ix =>
            ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.From)?.Service == "internet").Select(l => ix.Node(l.To)!).Distinct().Where(n => n.Service is not ("bastion" or "vpnGateway" or "entraId")).Select(n =>
                When(n.Service is "frontDoor" or "applicationGateway", $"{n.Name} recibe tráfico de Internet sin WAF delante.", n)));
        yield return new Rule("NET-018", "WAF en modo prevención", Severity.High, Seguridad, "webProtection", "Cambia a prevención después de ajustar los falsos positivos.", L + "web-application-firewall/ag/best-practices", ix =>
            Each(ix, "wafMode", In("prevention"), "el WAF no bloquea ataques.", "prevention"));
        yield return new Rule("NET-019", "Protección DDoS en IP públicas", Severity.Medium, Seguridad, "webProtection", "Asocia DDoS Network Protection a la VNet que tiene IP públicas.", L + "ddos-protection/ddos-protection-overview", ix =>
            ix.Of("vnet").Where(v => ix.Descendants(v).Any(n => n.Get("publicIp") == "true")).Select(v => When(ix.Associated(v, "ddosProtection") is not null, $"{v.Name} tiene IP públicas sin DDoS Network Protection.", v)));
        yield return new Rule("NET-020", "Sintaxis de reglas y rutas", Severity.Critical, Fiabilidad, "network", $"NSG: {RuleText.NsgFormat}. Rutas: {RuleText.RouteFormat}. Firewall: {RuleText.FwFormat}.", L + "virtual-network/network-security-groups-overview", ix =>
            ix.Of("nsg").Select(n => Syntax(n, RuleText.Nsg(n.Get("rules")).Errors)).Concat(ix.Of("routeTable").Select(n => Syntax(n, RuleText.Routes(n.Get("routes")).Errors))).Concat(ix.Of("azureFirewall").Select(n => Syntax(n, RuleText.Firewall(n.Get("rules")).Errors))));
        yield return new Rule("NET-021", "Rutas hacia equipos existentes", Severity.Critical, Fiabilidad, "network", "Usa la IP privada del firewall o NVA.", L + "virtual-network/virtual-networks-udr-overview", ix =>
            ix.Of("routeTable").SelectMany(t => RuleText.Routes(t.Get("routes")).Rules.Where(r => r.Ip is not null).Select(r =>
                When(ix.Of("azureFirewall", "vm", "vmss", "loadBalancer").Any(n => ix.IpOf(n) is { } ip && Cidr.Ip(ip) == r.Ip), $"{t.Name} envía tráfico a {r.Ip}, que no es ningún equipo del diagrama.", t))));
        yield return new Rule("NET-022", "Inspección centralizada entre VNets", Severity.High, Seguridad, "network", "Usa una topología hub-spoke con Azure Firewall en el hub, o Virtual WAN con hub seguro.", L + "architecture/networking/architecture/hub-spoke", ix =>
            ix.Of("vnet").Count() < 3 ? [] : [When(ix.Has("azureFirewall") || ix.Of("vm").Any(v => v.Get("ipForwarding") == "true"), "Hay tres o más VNets sin un firewall central que inspeccione el tráfico entre ellas.", [.. ix.Of("vnet")])]);
        yield return new Rule("NET-023", "Threat intelligence en Azure Firewall", Severity.Medium, Seguridad, "monitoring", "Configura «Alert and deny».", L + "firewall/threat-intel", ix =>
            Each(ix, "threatIntel", In("deny"), "no bloquea destinos maliciosos conocidos.", "deny"));
        yield return new Rule("NET-024", "IDPS con datos sensibles", Severity.Medium, Seguridad, "monitoring", "Usa Azure Firewall Premium con IDPS en modo bloqueo.", L + "firewall/premium-features", ix =>
            Sensitive(ix) ? Each(ix, "idps", In("deny"), "no bloquea intrusiones y la arquitectura trata datos sensibles.", "deny") : []);
        yield return new Rule("NET-025", "Acceso administrativo por Bastion", Severity.Medium, Seguridad, "access", "Añade Azure Bastion en el hub.", L + "bastion/bastion-overview", ix =>
            ix.Of("vm").Any() ? [When(ix.Has("bastion"), "Hay máquinas virtuales y ningún Azure Bastion para administrarlas.", [.. ix.Of("vm")])] : []);
        yield return new Rule("NET-026", "Flow logs de VNet", Severity.Medium, Operacion, "logging", "Activa flow logs de VNet hacia Storage y Traffic Analytics.", L + "network-watcher/vnet-flow-logs-overview", ix =>
            Each(ix, "flowLogs", True, "no registra los flujos de red.", "true"));
        yield return new Rule("NET-027", "API de AKS privada", Severity.High, Seguridad, "network", "Usa un clúster privado o integración del API server con la VNet.", L + "aks/private-clusters", ix =>
            Each(ix, "privateCluster", True, "expone el API server a Internet.", "true"));
        yield return new Rule("NET-028", "Origen de Front Door protegido", Severity.High, Seguridad, "webProtection", "Usa Front Door Premium con Private Link hacia el origen.", L + "frontdoor/private-link", ix =>
            Each(ix, "privateOrigin", True, "el origen se alcanza por Internet y el WAF se puede eludir.", "true"));
        yield return new Rule("NET-029", "Direccionamiento privado", Severity.Medium, Fiabilidad, "network", "Usa rangos RFC 1918.", L + "cloud-adoption-framework/ready/azure-best-practices/plan-for-ip-addressing", ix =>
            ix.Of("vnet").Where(v => ix.AddressSpace(v).Count > 0).Select(v => When(ix.AddressSpace(v).All(c => Cidr.PrivateRanges.Any(p => p.Contains(c))), $"{v.Name} usa direcciones públicas como espacio privado.", v)));
    }

    private static Check Syntax(Node n, List<string> errors) => When(errors.Count == 0, $"{n.Name}: no se entiende «{errors.FirstOrDefault()}».", n);
    private static IEnumerable<(Node N, List<NsgRule> R)> Nsgs(ArchIndex ix) => ix.Of("nsg").Select(n => (n, RuleText.Nsg(n.Get("rules")).Rules));
    private static bool Open(NsgRule r) => r is { Allow: true, Inbound: true } && (r.Source is "*" or "0.0.0.0/0" || r.Source.Equals("Any", StringComparison.OrdinalIgnoreCase) || r.Source.Equals("Internet", StringComparison.OrdinalIgnoreCase));

    /// <summary>Servicios y la subnet que ocupan, por contención o por integración.</summary>
    private static IEnumerable<(Node N, Node S)> Placed(ArchIndex ix) => ix.Arch.Nodes.Where(n => n.Service != "subnet")
        .Select(n => (N: n, S: ix.Subnet(n) ?? ix.Linked(n, LinkKind.VnetIntegration, "subnet").FirstOrDefault())).Where(x => x.S is not null)!;

    // ================================================================= SEGURIDAD
    private static IEnumerable<IRule> Security()
    {
        yield return new Rule("SEC-001", "Servicios de datos sin acceso público", Severity.Critical, Seguridad, "network", "Deshabilita el acceso público y usa private endpoints.", L + "private-link/private-link-overview", ix =>
            ix.Arch.Nodes.Where(n => ix.Def(n) is { DataRoles.Length: > 0 } or { Id: "keyVault" } && ix.Subnet(n) is null && ix.Def(n)!.Prop("publicNetworkAccess") is not null)
                .Select(n => Prop(ix, n, "publicNetworkAccess", v => v == "disabled" || v == "selected" && !Sensitive(ix), "acepta conexiones desde Internet.", "disabled")));
        yield return new Rule("SEC-002", "Autenticación local deshabilitada", Severity.High, Seguridad, "authentication", "Deshabilita claves y contraseñas y usa solo Microsoft Entra ID.", L + "security/fundamentals/identity-management-best-practices", ix =>
            Each(ix, "localAuth", In("disabled"), "admite claves o contraseñas.", "disabled"));
        yield return new Rule("SEC-003", "Conexiones sin secretos", Severity.High, Seguridad, "authentication", "Usa managed identity con un rol de datos.", "https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/overview", ix =>
            ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.To) is { } t && ix.Def(ix.Host(t))?.DataRoles.Length > 0).Select(l => l.Get("auth") is not { } a
                ? new Check(RuleStatus.Unknown, [l.Id], $"{ix.Node(l.From)!.Name} -> {ix.Node(l.To)!.Name}: no se ha declarado la autenticación.", null, "auth")
                : new Check(a is "key" or "password" or "none" ? RuleStatus.Fail : RuleStatus.Pass, [l.Id], $"{ix.Node(l.From)!.Name} -> {ix.Node(l.To)!.Name} usa {(a == "none" ? "acceso sin autenticar" : "un secreto compartido")}.")));
        yield return new Rule("SEC-004", "Cómputo con managed identity", Severity.High, Seguridad, "authentication", "Asigna una identidad de sistema o de usuario.", "https://learn.microsoft.com/entra/identity/managed-identities-azure-resources/overview", ix =>
            Each(ix, "identity", In("system", "user"), "no tiene managed identity.", "system", [.. Compute, "apim"]));
        yield return new Rule("SEC-005", "Secretos fuera de la configuración", Severity.Critical, Seguridad, "cryptography", "Elimina los secretos con managed identity o guárdalos en Key Vault.", L + "key-vault/general/best-practices", ix =>
            Each(ix, "secrets", In("none", "keyVault"), "guarda secretos en su configuración.", "keyVault"));
        yield return new Rule("SEC-006", "TLS 1.2 o superior", Severity.High, Seguridad, "cryptography", "Fija TLS 1.2 como mínimo.", L + "security/fundamentals/tls-certificate-changes", ix =>
            Each(ix, "minTls", Encrypts, "admite versiones de TLS retiradas.", "1.2"));
        yield return new Rule("SEC-007", "Solo HTTPS", Severity.High, Seguridad, "cryptography", "Activa «Solo HTTPS».", L + "app-service/configure-ssl-bindings", ix =>
            Each(ix, "httpsOnly", True, "acepta HTTP sin cifrar.", "true"));
        yield return new Rule("SEC-008", "Sin acceso anónimo a blobs", Severity.Critical, Seguridad, "dataProtection", "Deshabilita el acceso anónimo en la cuenta.", L + "storage/blobs/anonymous-read-access-prevent", ix =>
            Each(ix, "anonymousAccess", v => v == "false", "permite leer blobs sin identificarse.", "false"));
        yield return new Rule("SEC-009", "Protección contra purga en Key Vault", Severity.High, Seguridad, "cryptography", "Activa la protección contra purga.", L + "key-vault/general/soft-delete-overview", ix =>
            Each(ix, "purgeProtection", True, "un borrado puede destruir las claves de forma definitiva.", "true"));
        yield return new Rule("SEC-010", "Key Vault con Azure RBAC", Severity.Medium, Seguridad, "access", "Migra de access policies a RBAC.", L + "key-vault/general/rbac-guide", ix =>
            Each(ix, "authorization", In("rbac"), "usa access policies.", "rbac"));
        yield return new Rule("SEC-011", "Key Vault presente cuando hay secretos", Severity.High, Seguridad, "cryptography", "Añade un Key Vault.", L + "key-vault/general/overview", ix =>
            ix.Arch.Nodes.Any(n => n.Get("secrets") == "keyVault" || n.Get("customerManagedKey") == "true") ? [When(ix.Has("keyVault"), "Se declaran secretos o claves en Key Vault, pero no hay ninguno en el diagrama.")] : []);
        yield return new Rule("SEC-012", "Roles de mínimo privilegio", Severity.High, Seguridad, "access", "Sustituye el rol por uno específico de datos y limita el ámbito al recurso.", L + "role-based-access-control/best-practices", ix =>
            ix.Arch.Links.Where(l => l.Kind == LinkKind.Rbac).Select(l => l.Get("role") is not { } r
                ? new Check(RuleStatus.Unknown, [l.Id], $"{ix.Node(l.From)?.Name} -> {ix.Node(l.To)?.Name}: asignación sin rol.", null, "role")
                : new Check(Broad(r) && l.Get("conditional") != "true" ? RuleStatus.Fail : RuleStatus.Pass, [l.Id, l.From, l.To], $"{ix.Node(l.From)?.Name} tiene «{r}» sobre {ix.Node(l.To)?.Name}.")));
        yield return new Rule("SEC-013", "Claves propias para datos restringidos", Severity.Medium, Seguridad, "cryptography", "Activa CMK con Key Vault o Managed HSM si tu normativa lo exige.", L + "security/fundamentals/encryption-models", ix =>
            ix.Arch.Meta.DataClassification == "restricted" ? Each(ix, "customerManagedKey", True, "usa claves de Microsoft con datos restringidos.", "true") : []);
        yield return new Rule("SEC-014", "Cifrado en tránsito", Severity.High, Seguridad, "cryptography", "Usa TLS en todos los tramos, también en los internos.", L + "security/fundamentals/double-encryption", ix =>
            ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && l.Get("encrypted") is not null).Select(l =>
                new Check(l.Get("encrypted") == "true" ? RuleStatus.Pass : RuleStatus.Fail, [l.Id, l.From, l.To], $"{ix.Node(l.From)?.Name} -> {ix.Node(l.To)?.Name} viaja sin cifrar.", new(l.Id, "encrypted", "true"))));
        yield return new Rule("SEC-015", "MFA y Conditional Access", Severity.Critical, Seguridad, "authentication", "Exige MFA con directivas de Conditional Access.", "https://learn.microsoft.com/entra/identity/conditional-access/overview", ix =>
            Each(ix, "mfa", True, "no exige MFA.", "true").Concat(Each(ix, "conditionalAccess", True, "no usa Conditional Access.", "true")));
        yield return new Rule("SEC-016", "Privilegios temporales con PIM", Severity.High, Seguridad, "access", "Convierte los roles privilegiados en elegibles.", "https://learn.microsoft.com/entra/id-governance/privileged-identity-management/pim-configure", ix =>
            Each(ix, "pim", True, "los roles privilegiados son permanentes.", "true"));
        yield return new Rule("SEC-017", "Cuentas de emergencia", Severity.Medium, Seguridad, "continuity", "Mantén dos cuentas de emergencia vigiladas.", "https://learn.microsoft.com/entra/identity/role-based-access-control/security-emergency-access", ix =>
            Each(ix, "breakGlass", True, "no hay cuentas de emergencia.", "true"));
        yield return new Rule("SEC-018", "Entra ID en el diseño", Severity.High, Seguridad, "authentication", "Añade Entra ID e indica sus controles.", "https://learn.microsoft.com/entra/fundamentals/what-is-entra", ix =>
            HasWorkload(ix) ? [When(ix.Has("entraId"), "El diseño no indica cómo se gobiernan las identidades.")] : []);
        yield return new Rule("SEC-019", "Publicación sin autenticación básica", Severity.Medium, Seguridad, "authentication", "Deshabilita las credenciales básicas de FTP y SCM.", L + "app-service/configure-basic-auth-disable", ix =>
            Each(ix, "basicAuthPublishing", v => v == "false", "permite publicar con usuario y contraseña.", "false"));
        yield return new Rule("SEC-020", "Imágenes analizadas", Severity.Medium, Seguridad, "vulnerability", "Activa Defender for Containers.", L + "defender-for-cloud/defender-for-containers-introduction", ix =>
            Each(ix, "imageScanning", True, "no analiza las imágenes.", "true"));
        yield return new Rule("SEC-021", "Workload identity en AKS", Severity.High, Seguridad, "authentication", "Activa workload identity y retira los secretos de los pods.", L + "aks/workload-identity-overview", ix =>
            Each(ix, "workloadIdentity", True, "los pods no tienen identidad propia.", "true"));
        yield return new Rule("SEC-022", "Network policies en AKS", Severity.High, Seguridad, "network", "Usa Azure CNI con Cilium.", L + "aks/use-network-policies", ix =>
            Each(ix, "networkPolicy", v => v != "none", "todos los pods pueden comunicarse entre sí.", "cilium"));
        yield return new Rule("SEC-023", "Cifrado de discos en el host", Severity.Medium, Seguridad, "cryptography", "Activa el cifrado en el host.", L + "virtual-machines/disk-encryption-overview", ix =>
            Each(ix, "diskEncryption", True, "los discos temporales y cachés no se cifran.", "true"));
        yield return new Rule("SEC-024", "Actualización automática del sistema", Severity.High, Seguridad, "vulnerability", "Usa Azure Update Manager.", L + "update-manager/overview", ix =>
            Each(ix, "patching", In("automatic"), "se actualiza a mano.", "automatic"));
        yield return new Rule("SEC-025", "Auditoría en SQL", Severity.High, Seguridad, "logging", "Envía la auditoría a Log Analytics.", L + "azure-sql/database/auditing-overview", ix =>
            Each(ix, "auditing", True, "no audita los accesos.", "true"));
        yield return new Rule("SEC-026", "API con validación de tokens", Severity.High, Seguridad, "authentication", "Aplica la directiva validate-azure-ad-token o validate-jwt.", L + "api-management/api-management-howto-protect-backend-with-aad", ix =>
            Each(ix, "jwtValidation", True, "acepta peticiones sin validar el token.", "true"));
        yield return new Rule("SEC-027", "API con límites de peticiones", Severity.Medium, Seguridad, "webProtection", "Aplica rate-limit y quota.", L + "api-management/api-management-sample-flexible-throttling", ix =>
            Each(ix, "rateLimiting", True, "no limita el consumo.", "true"));
        yield return new Rule("SEC-028", "Trusted launch en máquinas virtuales", Severity.Low, Seguridad, "vulnerability", "Activa trusted launch.", L + "virtual-machines/trusted-launch", ix =>
            Each(ix, "trustedLaunch", True, "no protege el arranque.", "true"));
        yield return new Rule("SEC-029", "Terceros con contrato de tratamiento", Severity.High, Seguridad, "supplier", "Formaliza el encargo de tratamiento antes de enviar datos.", L + "well-architected/security/data-classification", ix =>
            Sensitive(ix) ? Each(ix, "dataProcessingAgreement", True, "recibe datos sin contrato de tratamiento.", null) : []);
    }

    private static bool Broad(string role) => role.Trim().ToLowerInvariant() is "owner" or "contributor" or "user access administrator" or "role based access control administrator" or "db_owner" or "azure_pg_admin" or "key vault administrator";

    // ================================================================= FIABILIDAD
    private static IEnumerable<IRule> Reliability()
    {
        yield return new Rule("REL-001", "Redundancia de zona", Severity.High, Fiabilidad, "availability", "Activa la redundancia de zona. En muchos servicios solo se elige al crearlos.", L + "reliability/availability-zones-overview", ix =>
            Each(ix, "zoneRedundant", True, "no resiste la caída de una zona.", "true"));
        yield return new Rule("REL-002", "Cómputo repartido en zonas", Severity.High, Fiabilidad, "availability", "Reparte las instancias en tres zonas.", L + "reliability/availability-zones-overview", ix =>
            Each(ix, "zones", AtLeast(2), "todas las instancias están en una zona.", "3"));
        yield return new Rule("REL-003", "SKU de producción", Severity.High, Fiabilidad, "availability", "Cambia a un nivel con SLA y redundancia.", L + "well-architected/reliability/redundancy", ix =>
            ix.Arch.Nodes.Where(n => ix.Def(n)?.Prop("sku") is not null && n.Service != "storage" && n.Service is not ("azureFirewall" or "bastion" or "keyVault" or "vm" or "vmss")).Select(n =>
                Prop(ix, n, "sku", v => !NonProd(n.Service, v), $"«{n.Get("sku")}» no es un nivel de producción.")));
        yield return new Rule("REL-004", "Más de una instancia", Severity.High, Fiabilidad, "availability", "Usa al menos dos instancias, o tres si repartes en zonas.", L + "well-architected/reliability/redundancy", ix =>
            Each(ix, "instances", AtLeast(2), "una sola instancia es un punto único de fallo.", "3"));
        yield return new Rule("REL-005", "Copias de seguridad", Severity.Critical, Fiabilidad, "backup", "Define la retención según el RPO.", L + "well-architected/reliability/disaster-recovery", ix =>
            Each(ix, "backup", True, "no tiene copia de seguridad.", "true"));
        yield return new Rule("REL-006", "Objetivos de recuperación declarados", Severity.High, Fiabilidad, "continuity", "Acuerda RTO y RPO con negocio y decláralos en la arquitectura.", L + "well-architected/reliability/metrics", ix =>
            HasWorkload(ix) ? [ix.Arch.Meta is { RtoHours: not null, RpoHours: not null } ? Ok() : Dunno("La arquitectura no declara RTO y RPO.", "meta.rto")] : []);
        yield return new Rule("REL-007", "Segunda región para cargas críticas", Severity.High, Fiabilidad, "continuity", "Define una región secundaria y el procedimiento de conmutación.", L + "well-architected/reliability/regions-availability-zones", ix =>
            ix.Arch.Meta is { Criticality: "missionCritical" } or { RtoHours: < 4 } && HasWorkload(ix) ? [When(!string.IsNullOrWhiteSpace(ix.Arch.Meta.SecondaryRegion), "La criticidad o el RTO exigen una región secundaria y no hay ninguna.")] : []);
        yield return new Rule("REL-008", "Datos replicados en otra región", Severity.High, Fiabilidad, "continuity", "Activa la geo-replicación del servicio.", L + "well-architected/reliability/disaster-recovery", ix =>
            Critical(ix) || ix.Arch.Meta.RpoHours is < 1 || !string.IsNullOrWhiteSpace(ix.Arch.Meta.SecondaryRegion) ? Each(ix, "geoReplication", True, "una caída regional deja los datos inaccesibles.", "true", "sqlDatabase", "postgres", "cosmosDb") : []);
        yield return new Rule("REL-009", "Redundancia de Storage", Severity.High, Fiabilidad, "availability", "Usa ZRS o GZRS.", L + "storage/common/storage-redundancy", ix =>
            Each(ix, "sku", v => v is "ZRS" or "GZRS" or "RA-GZRS", "no resiste la caída de una zona.", "ZRS", "storage"));
        yield return new Rule("REL-010", "Sondas de estado", Severity.Medium, Fiabilidad, "monitoring", "Configura el health check.", L + "app-service/monitor-instances-health-check", ix =>
            Each(ix, "healthCheck", True, "no detecta instancias averiadas.", "true"));
        yield return new Rule("REL-011", "Copias inmutables", Severity.High, Seguridad, "backup", "Activa la inmutabilidad para resistir ransomware.", L + "backup/backup-azure-immutable-vault-concept", ix =>
            Each(ix, "immutability", True, "las copias se pueden alterar o borrar.", "true"));
        yield return new Rule("REL-012", "Restauración probada", Severity.High, Fiabilidad, "backup", "Programa pruebas de restauración y mide el tiempo real.", L + "well-architected/reliability/testing-strategy", ix =>
            Each(ix, "restoreTested", True, "nadie ha comprobado que las copias se restauran.", null));
        yield return new Rule("REL-013", "Vault para máquinas virtuales", Severity.High, Fiabilidad, "backup", "Añade un Recovery Services vault.", L + "backup/backup-azure-vms-introduction", ix =>
            ix.Has("vm") ? [When(ix.Has("recoveryVault"), "Hay máquinas virtuales sin Recovery Services vault.", [.. ix.Of("vm")])] : []);
        yield return new Rule("REL-014", "VPN activo-activo", Severity.Medium, Fiabilidad, "availability", "Configura el gateway en activo-activo.", L + "vpn-gateway/vpn-gateway-highlyavailable", ix =>
            Each(ix, "activeActive", True, "una avería interrumpe la conexión híbrida.", "true"));
        yield return new Rule("REL-015", "ExpressRoute resistente", Severity.High, Fiabilidad, "availability", "Contrata dos circuitos en ubicaciones distintas o añade VPN de respaldo.", L + "expressroute/design-architecture-for-resiliency", ix =>
            ix.Of("expressRouteGateway").Select(g => ix.Has("vpnGateway") ? Ok(g) : Prop(ix, g, "circuits", AtLeast(2), "depende de un único circuito.")));
        yield return new Rule("REL-016", "Mensajes fallidos gestionados", Severity.Medium, Fiabilidad, "availability", "Configura dead-letter y su procesamiento.", L + "service-bus-messaging/service-bus-dead-letter-queues", ix =>
            Each(ix, "deadLettering", True, "los mensajes fallidos se pierden o bloquean la cola.", "true"));
        yield return new Rule("REL-017", "Borrado reversible", Severity.High, Fiabilidad, "backup", "Activa el borrado reversible.", L + "storage/blobs/soft-delete-blob-overview", ix =>
            Each(ix, "softDelete", True, "un borrado accidental es definitivo.", "true"));
        yield return new Rule("PERF-001", "Autoescalado", Severity.Medium, Rendimiento, "availability", "Define reglas de autoescalado con mínimo y máximo.", L + "well-architected/performance-efficiency/scale-partition", ix =>
            Each(ix, "autoscale", True, "no se adapta a la demanda.", "true"));
        yield return new Rule("PERF-002", "Recursos comunicados en la misma región", Severity.Medium, Rendimiento, "availability", "Coloca juntos los recursos que se llaman entre sí.", L + "well-architected/performance-efficiency/select-services", ix =>
            ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic).Select(l => (A: ix.Node(l.From)!, B: ix.Node(l.To)!)).Where(x => x.A is not null && x.B is not null && Regional(ix, x.A) && Regional(ix, x.B) && ix.Region(x.A) is not null && ix.Region(x.B) is not null)
                .Select(x => When(ix.Region(x.A) == ix.Region(x.B), $"{x.A.Name} ({ix.Region(x.A)}) llama a {x.B.Name} ({ix.Region(x.B)}): añade latencia y coste.", x.A, x.B)));
    }

    private static bool Regional(ArchIndex ix, Node n) => ix.Def(n)?.Placement is Placement.Injected or Placement.Paas;
    private static bool NonProd(string service, string sku)
    {
        var s = sku.Trim().ToLowerInvariant();
        return s is "basic" or "free" or "developer" or "shared" or "consumption" or "basicv2" || s.StartsWith("burstable") || s is "f1" or "d1" or "b1" or "b2" or "b3" || service == "vpnGateway" && !s.EndsWith("az") || service == "expressRouteGateway" && !s.EndsWith("az");
    }

    // ================================================================= PLATAFORMA
    private static IEnumerable<IRule> Platform()
    {
        yield return new Rule("GOV-001", "Conectividad separada de las cargas", Severity.High, Operacion, "governance", "Pon el hub en una suscripción de conectividad.", L + "cloud-adoption-framework/ready/landing-zone/design-area/resource-org-subscriptions", ix =>
            ix.Of("azureFirewall", "vpnGateway", "expressRouteGateway").Select(n => ix.Governance(n, "subscription") is not { } s ? Dunno($"{n.Name} no está en ninguna suscripción del diagrama.", null, n)
                : Prop(ix, s, "purpose", In("connectivity"), $"aloja {n.Name} junto a otras cargas.")));
        yield return new Rule("GOV-002", "Jerarquía de management groups", Severity.Medium, Operacion, "governance", "Coloca las suscripciones bajo management groups.", L + "cloud-adoption-framework/ready/landing-zone/design-area/resource-org-management-groups", ix =>
            ix.Of("subscription").Select(s => When(ix.Ancestor(s, "managementGroup") is not null, $"{s.Name} no hereda políticas de ningún management group.", s)));
        yield return new Rule("GOV-003", "Recursos en resource groups", Severity.Low, Operacion, "governance", "Asigna un resource group en el campo «Ámbito» o colócalo dentro.", L + "azure-resource-manager/management/overview", ix =>
            Evaluator.Workload(ix).Where(n => ix.Def(n)!.Placement is Placement.Injected or Placement.Paas).Select(n => When(ix.Governance(n, "resourceGroup") is not null, $"{n.Name} no tiene resource group.", n)));
        yield return new Rule("GOV-004", "Azure Policy", Severity.High, Operacion, "governance", "Asigna iniciativas con efecto deny en los management groups.", L + "governance/policy/overview", ix =>
            HasWorkload(ix) ? ix.Has("policy") ? Each(ix, "effect", In("deny"), "solo audita: no impide despliegues incorrectos.", "deny", "policy") : [Bad("Nada impide desplegar recursos que incumplan el diseño: falta Azure Policy.")] : []);
        yield return new Rule("GOV-005", "Región declarada", Severity.High, Operacion, "governance", "Indica la región principal de la arquitectura.", L + "cloud-adoption-framework/ready/azure-setup-guide/regions", ix =>
            HasWorkload(ix) ? [ix.Arch.Meta.PrimaryRegion is { Length: > 0 } || Evaluator.Workload(ix).Where(n => Regional(ix, n)).All(n => ix.Region(n) is not null) ? Ok() : Dunno("No se ha declarado la región principal.", "meta.region")] : []);
        yield return new Rule("GOV-006", "Criticidad y clasificación declaradas", Severity.High, Operacion, "governance", "Decláralas: varias reglas dependen de ellas.", L + "well-architected/security/data-classification", ix =>
            HasWorkload(ix) ? [ix.Arch.Meta is { Criticality: not null, DataClassification: not null } ? Ok() : Dunno("Faltan la criticidad o la clasificación de los datos.", "meta.criticality")] : []);
        yield return new Rule("GOV-007", "Defender for Cloud", Severity.High, Seguridad, "monitoring", "Activa los planes de todos los servicios usados.", L + "defender-for-cloud/defender-for-cloud-introduction", ix =>
            HasWorkload(ix) ? ix.Has("defender") ? Each(ix, "allPlans", True, "hay servicios sin plan de protección.", "true") : [Bad("Falta Defender for Cloud.")] : []);
        yield return new Rule("GOV-008", "Logs centralizados", Severity.Critical, Operacion, "logging", "Añade un workspace de Log Analytics.", L + "azure-monitor/logs/workspace-design", ix =>
            HasWorkload(ix) ? [When(ix.Has("logAnalytics"), "No hay un destino central para los logs.")] : []);
        yield return new Rule("GOV-009", "Diagnósticos enviados al workspace", Severity.High, Operacion, "logging", "Conecta cada recurso con Log Analytics o asígnalo por Azure Policy.", L + "azure-monitor/essentials/diagnostic-settings", ix =>
        {
            // Una iniciativa de diagnóstico en Policy cubre todos los recursos.
            var byPolicy = ix.Of("policy").Any(p => (p.Get("initiatives") ?? "").Contains("diagn", StringComparison.OrdinalIgnoreCase));
            return ix.Has("logAnalytics") ? Evaluator.Workload(ix).Where(n => ix.Def(n) is { Placement: Placement.Paas } or { Id: "azureFirewall" or "applicationGateway" or "frontDoor" or "aks" }).Select(n =>
                When(byPolicy || ix.Linked(n, LinkKind.Diagnostics).Any(), $"{n.Name} no envía sus logs.", n)) : [];
        });
        yield return new Rule("GOV-010", "Alertas operativas", Severity.High, Operacion, "monitoring", "Define alertas con action groups y responsables.", L + "well-architected/operational-excellence/observability", ix =>
            HasWorkload(ix) ? ix.Has("monitor") ? Each(ix, "alerts", True, "no avisa a nadie cuando algo falla.", "true").Concat(Each(ix, "serviceHealth", True, "no avisa de incidentes de Azure.", "true")) : [Bad("No hay alertas definidas.")] : []);
        yield return new Rule("GOV-011", "SIEM para datos sensibles", Severity.Medium, Seguridad, "monitoring", "Conecta el workspace a Microsoft Sentinel.", L + "sentinel/overview", ix =>
            Sensitive(ix) && HasWorkload(ix) ? [When(ix.Has("sentinel"), "La arquitectura trata datos sensibles sin SIEM.")] : []);
        yield return new Rule("GOV-012", "Retención de logs", Severity.Medium, Operacion, "logging", "Conserva al menos 90 días interactivos y archiva según tu normativa.", L + "azure-monitor/logs/data-retention-configure", ix =>
            Each(ix, "retentionDays", AtLeast(90), "conserva los logs menos de 90 días.", "90"));
        yield return new Rule("GOV-013", "Telemetría de aplicación", Severity.Medium, Operacion, "monitoring", "Instrumenta con OpenTelemetry y Application Insights.", L + "azure-monitor/app/opentelemetry-overview", ix =>
            ix.Of("appService", "functionApp", "containerApps", "aks", "agentService").Any() ? [When(ix.Has("appInsights"), "Las aplicaciones no emiten trazas a Application Insights.")] : []);
        yield return new Rule("GOV-014", "Presupuestos con alertas", Severity.Medium, Coste, "governance", "Crea un presupuesto por suscripción.", L + "cost-management-billing/costs/tutorial-acm-create-budgets", ix =>
            Each(ix, "budget", True, "no tiene presupuesto.", "true"));
        yield return new Rule("GOV-015", "Etiquetas", Severity.Low, Coste, "governance", "Etiqueta con propietario, entorno y centro de coste.", L + "cloud-adoption-framework/ready/azure-best-practices/resource-tagging", ix =>
            Each(ix, "tags", v => v.Length > 0, "", null));
        yield return new Rule("GOV-016", "Bloqueo contra borrado", Severity.Low, Operacion, "governance", "Aplica un bloqueo CanNotDelete en los grupos con datos o red.", L + "azure-resource-manager/management/lock-resources", ix =>
            Each(ix, "deleteLock", True, "se puede borrar por accidente.", "true"));
        yield return new Rule("GOV-017", "Elementos conectados", Severity.Low, Operacion, "governance", "Conéctalo o elimínalo.", L + "well-architected/architect-role/design-diagrams", ix =>
            Evaluator.Workload(ix).Where(n => ix.Def(n)!.Placement is Placement.Injected or Placement.Paas or Placement.None && !ix.Children(n).Any()).Select(n => When(ix.LinksOf(n).Any(), $"{n.Name} no se relaciona con nada.", n)));
        yield return new Rule("GOV-018", "Despliegue sin interrupción", Severity.Medium, Operacion, "change", "Despliega en un slot e intercambia tras validar.", L + "app-service/deploy-staging-slots", ix =>
            Each(ix, "deploymentSlots", True, "cada despliegue interrumpe el servicio.", "true"));
        yield return new Rule("GOV-019", "Azure Policy en AKS", Severity.Medium, Operacion, "governance", "Activa el add-on y la línea base de seguridad de pods.", L + "governance/policy/concepts/policy-for-kubernetes", ix =>
            Each(ix, "policyAddon", True, "admite pods sin restricciones.", "true"));
    }

    // ================================================================= IA
    private static IEnumerable<IRule> Ai()
    {
        yield return new Rule("AI-001", "Identidad propia de cada agente", Severity.High, Seguridad, "ai", "Asigna una identidad dedicada con Microsoft Entra Agent ID.", "https://learn.microsoft.com/entra/agent-id/", ix =>
            Each(ix, "agentIdentity", In("dedicated"), "comparte identidad: no se puede limitar ni auditar por separado.", "dedicated"));
        yield return new Rule("AI-002", "Servidores MCP autenticados", Severity.Critical, Seguridad, "ai", "Usa OAuth con Entra ID, mejor en nombre del usuario.", L + "foundry/agents/how-to/mcp-authentication", ix =>
            Each(ix, "auth", v => v is not ("none" or "apiKey"), "no identifica a quien lo llama.", "entraObo", "mcpServer"));
        yield return new Rule("AI-003", "Herramientas MCP en lista permitida", Severity.High, Seguridad, "ai", "Declara solo las herramientas que el agente necesita.", L + "foundry/agents/how-to/tools/model-context-protocol", ix =>
            Each(ix, "toolScope", In("allowlist"), "expone todas las herramientas del servidor.", "allowlist"));
        yield return new Rule("AI-004", "Aprobación humana de escrituras", Severity.Critical, Seguridad, "ai", "Exige aprobación para las acciones que modifican sistemas.", L + "cloud-adoption-framework/ai-agents/governance-security-across-organization", ix =>
            ix.Of("agentService").Where(a => a.Get("canWrite") == "true" || ix.LinksOf(a, LinkKind.AgentTool).Any(l => l.Get("access") == "write")).Select(a =>
                ix.LinksOf(a, LinkKind.AgentTool).Where(l => l.Get("access") == "write").ToList() is { Count: > 0 } w && w.All(l => l.Get("requiresApproval") == "true") ? Ok(a)
                : Prop(ix, a, "humanApproval", In("writeActions", "always"), "puede modificar sistemas sin supervisión.", "writeActions")));
        yield return new Rule("AI-005", "Capacidad de escritura declarada", Severity.High, Seguridad, "ai", "Indica si el agente o la herramienta pueden modificar datos.", L + "cloud-adoption-framework/ai-agents/governance-security-across-organization", ix =>
            Each(ix, "canWrite", _ => true, "", null));
        yield return new Rule("AI-006", "RAG con permisos del usuario", Severity.Critical, Seguridad, "ai", "Aplica control de acceso por documento o filtros de seguridad.", L + "search/search-document-level-access-overview", ix =>
            HasAi(ix) ? Each(ix, "documentAccess", In("native", "securityFilter"), "el agente puede revelar documentos que el usuario no puede ver.", "native", "aiSearch") : []);
        yield return new Rule("AI-007", "Guardrails de contenido", Severity.Critical, Seguridad, "ai", "Activa los guardrails en cada despliegue.", L + "foundry/guardrails/guardrails-overview", ix =>
            Each(ix, "contentFilter", v => v != "off", "no filtra contenido dañino.", "default"));
        yield return new Rule("AI-008", "Protección contra prompt injection", Severity.High, Seguridad, "ai", "Activa Prompt Shields para ataques directos y en documentos.", L + "ai-services/content-safety/concepts/jailbreak-detection", ix =>
            Each(ix, "promptShields", True, "obedece instrucciones ocultas en documentos o herramientas.", "true"));
        yield return new Rule("AI-009", "Límite de tokens por modelo", Severity.Medium, Coste, "ai", "Fija una cuota de TPM por despliegue.", L + "foundry/openai/how-to/quota", ix =>
            Each(ix, "tpmLimit", AtLeast(1), "el gasto no tiene límite.", null));
        yield return new Rule("AI-010", "AI Gateway entre consumidores y modelos", Severity.Medium, Operacion, "ai", "Centraliza cuotas, métricas y conmutación con API Management.", L + "api-management/genai-gateway-capabilities", ix =>
            ix.Of("foundryModel").Count() + ix.Arch.Links.Where(l => l.Kind == LinkKind.Traffic && ix.Node(l.To) is { } t && ix.Host(t).Service == "foundryAccount").Select(l => l.From).Distinct().Count() >= 4
                ? [When(ix.Has("aiGateway"), "Varios consumidores usan los modelos sin un punto común de control.", [.. ix.Of("foundryModel")])] : []);
        yield return new Rule("AI-011", "Límites de tokens en el gateway", Severity.High, Coste, "ai", "Aplica la directiva llm-token-limit.", L + "api-management/llm-token-limit-policy", ix =>
            Each(ix, "tokenLimits", True, "un consumidor puede agotar la capacidad.", "true"));
        yield return new Rule("AI-012", "Evaluación antes de publicar", Severity.High, Operacion, "ai", "Evalúa calidad, seguridad y uso de herramientas en cada versión.", L + "foundry/concepts/observability", ix =>
            Each(ix, "evaluations", True, "se publica sin medir calidad ni seguridad.", "true"));
        yield return new Rule("AI-013", "Trazas de agentes", Severity.High, Operacion, "logging", "Envía las trazas a Application Insights.", L + "foundry/observability/concepts/trace-agent-concept", ix =>
            Each(ix, "tracing", True, "no se puede reconstruir qué hizo ni por qué.", "true"));
        yield return new Rule("AI-014", "Pasos por ejecución limitados", Severity.Medium, Coste, "ai", "Fija un máximo de iteraciones y un tiempo límite.", L + "cloud-adoption-framework/ai-agents/governance-security-across-organization", ix =>
            Each(ix, "maxSteps", AtLeast(1), "un bucle puede consumir sin límite.", null));
        yield return new Rule("AI-015", "Agentes sin roles amplios", Severity.Critical, Seguridad, "ai", "Concede solo roles de datos sobre recursos concretos.", L + "role-based-access-control/best-practices", ix =>
            ix.Of("agentService").SelectMany(a => ix.Linked(a, LinkKind.Association, "managedIdentity").Prepend(a).SelectMany(p => ix.LinksOf(p, LinkKind.Rbac).Where(l => l.From == p.Id && l.Get("role") is not null))
                .Select(l => new Check(Broad(l.Get("role")!) || ix.Node(l.To)?.Service is "subscription" or "managementGroup" or "tenant" ? RuleStatus.Fail : RuleStatus.Pass, [a.Id, l.Id], $"{a.Name} tiene «{l.Get("role")}» sobre {ix.Node(l.To)?.Name}."))));
        yield return new Rule("AI-016", "Estado del agente en recursos propios", Severity.High, Seguridad, "dataProtection", "Usa la configuración estándar con tu Cosmos DB, Storage y AI Search.", L + "foundry/agents/concepts/standard-agent-setup", ix =>
            Sensitive(ix) ? Each(ix, "setup", In("customerOwned"), "guarda conversaciones en almacenamiento gestionado por Microsoft.", "customerOwned", "agentService") : []);
        yield return new Rule("AI-017", "Agentes dentro de la red privada", Severity.High, Seguridad, "network", "Integra Agent Service con una subnet delegada en Microsoft.App/environments.", L + "foundry/agents/how-to/virtual-networks", ix =>
            Sensitive(ix) || ix.Has("privateEndpoint") ? ix.Of("agentService").Select(a => When(ix.IntegrationSubnet(a) is not null, $"{a.Name} no está integrado en la VNet: no alcanza los private endpoints.", a)) : []);
        yield return new Rule("AI-018", "Residencia de datos en la inferencia", Severity.High, Seguridad, "dataProtection", "Usa despliegues regionales o Data Zone.", L + "foundry/foundry-models/concepts/deployment-types", ix =>
            Sensitive(ix) ? Each(ix, "deploymentType", v => !v.StartsWith("global", StringComparison.OrdinalIgnoreCase), "puede procesar datos sensibles en cualquier región del mundo.", "dataZoneStandard") : []);
        yield return new Rule("AI-019", "Versión de modelo controlada", Severity.Medium, Operacion, "change", "Fija la versión y actualiza después de evaluar.", L + "foundry/foundry-models/concepts/model-versions", ix =>
            Each(ix, "upgradePolicy", v => v != "auto", "el modelo puede cambiar sin pasar por evaluación.", "onExpiry"));
        yield return new Rule("AI-020", "Procedencia de los servidores MCP", Severity.High, Seguridad, "supplier", "Usa servidores propios o verificados y revisa sus cambios.", L + "foundry/agents/how-to/tools/model-context-protocol", ix =>
            Each(ix, "trust", In("firstParty", "verifiedThirdParty"), "su código y sus descripciones no están verificados.", null));
        yield return new Rule("AI-021", "Registro de llamadas MCP", Severity.High, Operacion, "logging", "Registra identidad, herramienta, argumentos y resultado.", L + "api-management/mcp-server-overview", ix =>
            Each(ix, "logging", True, "no deja rastro de las acciones de los agentes.", "true", "mcpServer"));
        yield return new Rule("AI-022", "Acceso a datos en nombre del usuario", Severity.High, Seguridad, "ai", "Usa OBO para que se apliquen los permisos del usuario.", "https://learn.microsoft.com/entra/agent-id/agent-on-behalf-of-oauth-flow", ix =>
            ix.Of("agentService").Where(a => a.Get("handlesSensitiveData") == "true").Select(a => Prop(ix, a, "userContext", In("obo"), "accede a datos sensibles con permisos propios, no con los del usuario.", "obo")));
        yield return new Rule("AI-023", "Defender para cargas de IA", Severity.Medium, Seguridad, "monitoring", "Activa la protección contra amenazas de IA.", L + "defender-for-cloud/ai-threat-protection", ix =>
            HasAi(ix) ? Each(ix, "aiThreatProtection", True, "no detecta ataques contra modelos y agentes.", "true") : []);
    }
}
