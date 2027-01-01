using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Tests;

public class RuleTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);

    // regla | servicio | propiedad | correcto | incorrecto | metadatos
    private const string Table = """
        NET-016|vm|publicIp|false|true
        NET-018|frontDoor|wafMode|prevention|detection
        NET-023|azureFirewall|threatIntel|deny|alert
        NET-024|azureFirewall|idps|deny|off|confidential
        NET-026|vnet|flowLogs|true|false
        NET-027|aks|privateCluster|true|false
        NET-028|frontDoor|privateOrigin|true|false
        NET-001|vnet|addressSpace|10.0.0.0/16|10.0.0.1/16
        SEC-001|sqlDatabase|publicNetworkAccess|disabled|enabled
        SEC-001|storage|publicNetworkAccess|disabled|selected|confidential
        SEC-002|cosmosDb|localAuth|disabled|enabled
        SEC-004|appService|identity|system|none
        SEC-005|functionApp|secrets|keyVault|appSettings
        SEC-006|storage|minTls|1.2|1.0
        SEC-007|appService|httpsOnly|true|false
        SEC-008|storage|anonymousAccess|false|true
        SEC-009|keyVault|purgeProtection|true|false
        SEC-010|keyVault|authorization|rbac|accessPolicies
        SEC-013|storage|customerManagedKey|true|false|restricted
        SEC-016|entraId|pim|true|false
        SEC-017|entraId|breakGlass|true|false
        SEC-019|appService|basicAuthPublishing|false|true
        SEC-020|acr|imageScanning|true|false
        SEC-021|aks|workloadIdentity|true|false
        SEC-022|aks|networkPolicy|cilium|none
        SEC-023|vm|diskEncryption|true|false
        SEC-024|vm|patching|automatic|manual
        SEC-025|sqlDatabase|auditing|true|false
        SEC-026|apim|jwtValidation|true|false
        SEC-027|apim|rateLimiting|true|false
        SEC-028|vm|trustedLaunch|true|false
        SEC-029|externalApi|dataProcessingAgreement|true|false|confidential
        REL-001|sqlDatabase|zoneRedundant|true|false
        REL-002|vm|zones|3|1
        REL-003|apim|sku|Premium|Developer
        REL-003|vpnGateway|sku|VpnGw2AZ|VpnGw2
        REL-003|expressRouteGateway|sku|ErGwScale|Standard
        REL-004|appService|instances|3|1
        REL-005|postgres|backup|true|false
        REL-008|sqlDatabase|geoReplication|true|false|crit
        REL-009|storage|sku|GZRS|LRS
        REL-010|appService|healthCheck|true|false
        REL-011|recoveryVault|immutability|true|false
        REL-012|recoveryVault|restoreTested|true|false
        REL-014|vpnGateway|activeActive|true|false
        REL-015|expressRouteGateway|circuits|2|1
        REL-016|serviceBus|deadLettering|true|false
        REL-017|storage|softDelete|true|false
        PERF-001|vmss|autoscale|true|false
        GOV-004|policy|effect|deny|audit
        GOV-007|defender|allPlans|true|false
        GOV-012|logAnalytics|retentionDays|90|30
        GOV-014|subscription|budget|true|false
        GOV-016|resourceGroup|deleteLock|true|false
        GOV-018|appService|deploymentSlots|true|false
        GOV-019|aks|policyAddon|true|false
        SEC-030|pod|privileged|false|true
        SEC-031|sqlManagedInstance|publicEndpoint|false|true
        SEC-032|databricks|noPublicIp|true|false
        REL-018|pod|resourceLimits|true|false
        REL-003|iotHub|sku|B1|F1
        REL-003|mysql|sku|GP_Standard_D4ads_v5|B_Standard_B1ms
        NET-034|virtualHub|addressPrefix|10.100.0.0/23|10.100.0.0/25
        AI-001|agentService|agentIdentity|dedicated|shared
        AI-002|mcpServer|auth|entraObo|apiKey
        AI-003|mcpServer|toolScope|allowlist|all
        AI-007|foundryModel|contentFilter|default|off
        AI-008|agentService|promptShields|true|false
        AI-009|foundryModel|tpmLimit|100|0
        AI-011|aiGateway|tokenLimits|true|false
        AI-012|agentService|evaluations|true|false
        AI-013|agentService|tracing|true|false
        AI-014|agentService|maxSteps|10|0
        AI-016|agentService|setup|customerOwned|microsoftManaged|confidential
        AI-018|foundryModel|deploymentType|dataZoneStandard|globalStandard|confidential
        AI-019|foundryModel|upgradePolicy|manual|auto
        AI-020|mcpServer|trust|firstParty|unverified
        AI-021|mcpServer|logging|true|false
        """;

    public static TheoryData<string> Rows => [.. Table.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    private static List<RuleStatus> Status(Architecture a, string id) =>
        BuiltInRules.All.Single(r => r.Id == id).Evaluate(new ArchIndex(a)).Select(c => c.Status).ToList();

    [Theory, MemberData(nameof(Rows))]
    public void Propiedad_cumple_falla_o_desconocida(string row)
    {
        var f = row.Split('|');
        Architecture With(string? value)
        {
            var b = new ArchBuilder("t").Node("n", f[1], null, null, value is null ? [] : [$"{f[2]}={value}"]);
            if (f.Length > 5)
            {
                if (f[5] == "crit")
                    b.Arch.Meta.Criticality = "missionCritical";
                else
                    b.Arch.Meta.DataClassification = f[5];
            }
            return b.Arch;
        }
        Assert.Equal([RuleStatus.Pass], Status(With(f[3]), f[0]));
        Assert.Equal([RuleStatus.Fail], Status(With(f[4]), f[0]));
        Assert.Equal([RuleStatus.Unknown], Status(With(null), f[0]));
        var def = ServiceCatalog.Get(f[1]).Prop(f[2]);
        Assert.NotNull(def);
        if (def.Options is not null)
            Assert.All(new[] { f[3], f[4] }, v => Assert.Contains(v, def.Options));
    }

    // Cada rotura parte de una plantilla sin gaps graves y debe hacer fallar exactamente estas reglas (de severidad alta o crítica).
    public static TheoryData<string, string, string> Breaks =>
        new()
        {
            { "web-paas", "unlink dnslink-3", "NET-011 TRC-001" }, // zona SQL sin VNet
            { "web-paas", "unlink dnslink-1", "NET-010 TRC-001" }, // endpoint SQL sin registro
            { "web-paas", "del logs", "GOV-008" },
            { "web-paas", "del policy", "GOV-004 GOV-009" },
            { "web-paas", "del entra", "SEC-018" },
            { "web-paas", "del alerts", "GOV-010" },
            { "web-paas", "set s-int prefix 10.10.2.0/26", "NET-004 TRC-001" },
            { "web-paas", "set s-int prefix 10.10.1.0/29", "NET-006" },
            { "web-paas", "set s-int prefix 10.99.1.0/26", "NET-003 TRC-001" },
            { "web-paas", "set s-int delegation Microsoft.Sql/x", "NET-007" },
            { "web-paas", "set nsg-pe rules 100 Allow", "NET-020" },
            { "web-paas", "set nsg-pe rules 100 Allow Inbound * * * *", "NET-013 NET-014" },
            { "web-paas", "unlink association-3", "NET-012" },
            { "web-paas", "unlink association-4", "NET-015" },
            { "web-paas", "role sql db_owner", "SEC-012" },
            { "web-paas", "role sql Reader", "TRC-001" },
            { "web-paas", "auth sql password", "SEC-003 TRC-001" },
            { "web-paas", "unencrypt sql", "SEC-014" },
            { "web-paas", "set entra mfa false", "SEC-015" },
            { "web-paas", "traffic users app", "NET-017 TRC-001" },
            { "web-paas", "set app secrets keyVault|del kv", "NET-009 SEC-011" },
            { "hub-spoke", "set spoke2 addressSpace 10.1.0.0/16|set s-api prefix 10.1.1.0/24", "NET-002 TRC-001" },
            { "hub-spoke", "name s-fw snet-firewall", "NET-005 NET-012" },
            { "hub-spoke", "move api s-bas", "NET-008 NET-015" },
            { "hub-spoke", "set rt-web routes 0.0.0.0/0 VirtualAppliance 10.0.0.9", "NET-021 TRC-001" },
            { "hub-spoke", "set sub-conn purpose workload", "GOV-001" },
            { "hub-spoke", "addvm", "REL-013" },
            { "agent-rag", "set search documentAccess none", "AI-006" },
            { "agent-rag", "set agent humanApproval never|noapproval", "AI-004" },
            { "agent-rag", "role search Owner", "AI-015 SEC-012 TRC-001" },
            { "agent-rag", "unlink vnetintegration-1", "AI-017 TRC-001" },
            { "agent-rag", "set agent userContext application", "AI-022" },
        };

    [Theory, MemberData(nameof(Breaks))]
    public void Rotura_produce_exactamente_los_gaps_esperados(string template, string ops, string expected)
    {
        var a = Templates.All.First(t => t.Id == template).Create();
        foreach (var op in ops.Split('|'))
            Apply(a, op);
        var got = new Evaluator()
            .Evaluate(a, Today)
            .Gaps.Where(g => g.Rule.Severity >= Severity.High && g.Check.Status == RuleStatus.Fail)
            .Select(g => g.Rule.Id)
            .Distinct()
            .Order();
        Assert.Equal(expected, string.Join(' ', got));
    }

    private static void Apply(Architecture a, string op)
    {
        var f = op.Split(' ', 4);
        switch (f[0])
        {
            case "set":
                a.Find(f[1])!.Props[f[2]] = f[3];
                break;
            case "name":
                a.Find(f[1])!.Name = f[2];
                break;
            case "move":
                a.Find(f[1])!.Parent = f[2];
                break;
            case "del":
                a.Remove(f[1]);
                break;
            case "unlink":
                Assert.Equal(1, a.Links.RemoveAll(l => l.Id == f[1]));
                break;
            case "role":
                a.Links.First(l => l.Kind == LinkKind.Rbac && l.To == f[1]).Props["role"] = f[2];
                break;
            case "auth":
                a.Links.First(l => l.Kind == LinkKind.Traffic && l.To == f[1]).Props["auth"] = f[2];
                break;
            case "unencrypt":
                a.Links.First(l => l.Kind == LinkKind.Traffic && l.To == f[1]).Props["encrypted"] = "false";
                break;
            case "traffic":
                a.Links.Add(
                    new()
                    {
                        Id = "extra",
                        Kind = LinkKind.Traffic,
                        From = f[1],
                        To = f[2],
                    }
                );
                break;
            case "noapproval":
                foreach (var l in a.Links.Where(l => l.Kind == LinkKind.AgentTool))
                    l.Props.Remove("requiresApproval");
                break;
            case "addvm":
                a.Nodes.Add(
                    new()
                    {
                        Id = "vmx",
                        Service = "vm",
                        Name = "vmx",
                        Parent = "s-api",
                    }
                );
                break;
            default:
                throw new ArgumentException(op);
        }
    }

    /// <summary>Reglas estructurales que ni la tabla ni las roturas ejercitan en ambos sentidos.</summary>
    private static IEnumerable<Architecture> Extra()
    {
        ArchBuilder B() => new("t");
        yield return B().Node("pe", "privateEndpoint").Arch; // NET-009
        yield return B().Node("a", "vnet").Node("b", "vnet").Node("c", "vnet").Arch; // NET-022
        yield return B().Node("a", "vnet").Node("b", "vnet").Node("c", "vnet").Node("f", "azureFirewall").Arch;
        yield return B().Node("v", "vnet", null, null, "addressSpace=20.0.0.0/16").Node("f", "azureFirewall", "v", null, "publicIp=true").Arch; // NET-019, 029
        yield return B().Node("v", "vm").Arch; // NET-025
        yield return B().Node("v", "vm").Node("b", "bastion").Node("r", "recoveryVault").Arch;
        yield return B().Node("v", "storage").Meta("x", "missionCritical", "restricted", 1, 1).Arch; // REL-007, GOV-011
        yield return B().Node("v", "storage").Meta("x", "missionCritical", "restricted", 1, 1, "y").Arch;
        yield return B().Node("g", "resourceGroup").Node("m", "mcpServer", "g").Arch; // GOV-015, AI-005 sin declarar
        yield return B().Node("s", "subscription").Node("g", "resourceGroup", "s", null, "tags=owner=x").Node("a", "appService", "g").Arch; // GOV-002, 013, 015
        yield return B()
            .Node("a", "appService", null, null, "region=uno")
            .Node("q", "sqlDatabase", null, null, "region=dos")
            .Link(LinkKind.Traffic, "a", "q")
            .Arch; // PERF-002
        var many = B().Node("f", "foundryAccount");
        for (var i = 0; i < 4; i++)
            many.Node("m" + i, "foundryModel", "f");
        yield return many.Arch; // AI-010
        yield return (
            (Func<Architecture>)(
                () =>
                {
                    var g = B().Node("f", "foundryAccount").Node("gw", "aiGateway");
                    for (var i = 0; i < 4; i++)
                        g.Node("m" + i, "foundryModel", "f");
                    return g.Arch;
                }
            )
        )();
        yield return B().Node("f", "foundryAccount").Node("d", "defender", null, null, "aiThreatProtection=false").Arch; // AI-023
        yield return B().Node("f", "foundryAccount").Node("d", "defender", null, null, "aiThreatProtection=true").Arch;
        yield return B().Node("a", "agentService", null, null, "canWrite=true").Arch; // AI-005
        yield return B().Node("kv", "keyVault").Node("a", "appService", null, null, "secrets=keyVault").Arch; // SEC-011
        yield return B().Node("k", "aks").Node("p", "pod", "k").Arch; // NET-031
        yield return B().Node("p", "pod").Arch;
        foreach (var access in new[] { "enabled", "disabled" })
        {
            var req = B()
                .Node("i", "internet")
                .Node("q", "sqlDatabase", null, null, "publicNetworkAccess=" + access, "localAuth=enabled")
                .Link(LinkKind.Traffic, "i", "q", "auth=password")
                .Arch;
            foreach (var kind in Enum.GetValues<RequirementKind>())
                req.Requirements.Add(
                    new()
                    {
                        Kind = kind,
                        From = "i",
                        To = "q",
                    }
                );
            yield return req; // REQ-001, 002
        }
        foreach (var sku in new[] { "PremiumV2", "Basic" })
        {
            yield return B()
                .Node("v", "vnet", null, null, "region=uno")
                .Node("s", "subnet", "v", null, "prefix=10.0.0.0/27")
                .Node("a", "apim", "s", null, "sku=" + sku)
                .Node("b", "apim", null, null, "sku=" + sku, "region=" + (sku == "Basic" ? "dos" : "uno"))
                .Link(LinkKind.VnetIntegration, "b", "s")
                .Arch; // NET-037, 038, 041, 043
            yield return B()
                .Node("p", "privateEndpoint")
                .Node("r", "acr", null, null, "sku=" + (sku == "Basic" ? sku : "Premium"))
                .Link(LinkKind.PrivateEndpoint, "p", "r")
                .Arch; // NET-039
        }
        foreach (var full in new[] { true, false })
        {
            var twice = B().Node("v", "vnet").Node("s", "subnet", "v").Node("s2", "subnet", "v").Node("a", "apim", full ? "s" : null, null, "sku=PremiumV2");
            yield return twice.Link(LinkKind.VnetIntegration, "a", "s2").Arch; // NET-040
            yield return B()
                .Node("v", "vnet")
                .Node("s", "subnet", "v")
                .Node("s2", "subnet", "v")
                .Node("a", "appService")
                .Link(LinkKind.VnetIntegration, "a", "s")
                .Link(LinkKind.VnetIntegration, "a", full ? "s2" : "v")
                .Arch; // NET-042, 044
            var shared = B().Node("p", "privateEndpoint").Node("a", "appService").Node("b", "appService").Link(LinkKind.PrivateEndpoint, "p", "a");
            yield return (full ? shared : shared.Link(LinkKind.PrivateEndpoint, "p", "b")).Arch; // NET-045
            var mi = B().Node("v", "vnet").Node("s", "subnet", "v").Node("m", "sqlManagedInstance", "s").Node("n", "nsg").Link(LinkKind.Association, "n", "s");
            yield return (full ? mi.Node("r", "routeTable").Link(LinkKind.Association, "r", "s") : mi).Arch; // NET-032
            var pls = B().Node("p", "privateLinkService").Node("lb", "loadBalancer", null, null, "sku=Standard");
            yield return (full ? pls.Link(LinkKind.Association, "p", "lb") : pls).Arch; // NET-033
            var hub = B().Node("w", "virtualWan").Node("h", "virtualHub", "w", null, "routingIntent=both");
            yield return (full ? hub.Node("f", "azureFirewall", "h") : hub).Arch; // NET-035
            var brick = B()
                .Node("d", "databricks")
                .Node("v", "vnet")
                .Node("a", "subnet", "v")
                .Node("b", "subnet", "v")
                .Link(LinkKind.VnetIntegration, "d", "a");
            yield return (full ? brick.Link(LinkKind.VnetIntegration, "d", "b") : brick).Arch; // NET-036
            var tm = B().Node("t", "trafficManager").Node("a", "appService").Node("b", "appService").Link(LinkKind.Traffic, "t", "a");
            yield return (full ? tm.Link(LinkKind.Traffic, "t", "b") : tm).Arch; // REL-019
        }
        yield return B().Node("s", "staticWebApp").Node("f", "functionApp").Link(LinkKind.Traffic, "s", "f").Arch; // NET-030
        yield return B().Node("s", "staticWebApp").Node("q", "sqlDatabase").Link(LinkKind.Traffic, "s", "q").Arch;
    }

    [Theory]
    [InlineData("selected", "AzureFrontDoor.Backend", RuleStatus.Pass)]
    [InlineData("selected", "AzureFrontDoor.Backend, 203.0.113.9", RuleStatus.Fail)]
    [InlineData("selected", null, RuleStatus.Unknown)]
    [InlineData("enabled", null, RuleStatus.Fail)]
    [InlineData(null, null, RuleStatus.Unknown)]
    public void Static_web_app_detras_de_front_door_se_protege_sin_private_link(string? access, string? nets, RuleStatus expected)
    {
        var b = new ArchBuilder("t").Node("fd", "frontDoor").Node("s", "staticWebApp").Link(LinkKind.Traffic, "fd", "s");
        if (access is not null)
            b.Arch.Find("s")!.Props["publicNetworkAccess"] = access;
        if (nets is not null)
            b.Arch.Find("s")!.Props["allowedNetworks"] = nets;
        Assert.Equal([expected], Status(b.Arch, "NET-028"));
    }

    [Fact]
    public void Con_aplicaciones_dentro_el_entorno_no_repite_sus_reglas()
    {
        var b = new ArchBuilder("t").Node("e", "containerApps", null, null, "identity=none");
        Assert.Equal([RuleStatus.Fail], Status(b.Arch, "SEC-004"));
        b.Node("a", "containerApp", "e", null, "identity=system");
        Assert.Equal([RuleStatus.Pass], Status(b.Arch, "SEC-004"));
    }

    [Fact]
    public void Traffic_manager_no_oculta_lo_que_expone()
    {
        var b = new ArchBuilder("t")
            .Node("i", "internet")
            .Node("t", "trafficManager")
            .Node("a", "appService")
            .Link(LinkKind.Traffic, "i", "t")
            .Link(LinkKind.Traffic, "t", "a");
        Assert.Contains(RuleStatus.Fail, Status(b.Arch, "NET-017"));
    }

    [Fact]
    public void Un_gateway_de_virtual_wan_no_tiene_sku_ni_zonas()
    {
        var b = new ArchBuilder("t").Node("w", "virtualWan").Node("h", "virtualHub", "w").Node("g", "vpnGateway", "h");
        foreach (var id in new[] { "REL-001", "REL-003", "REL-014" })
            Assert.DoesNotContain(BuiltInRules.All.Single(r => r.Id == id).Evaluate(new ArchIndex(b.Arch)), c => c.Elements.Contains("g"));
    }

    [Fact]
    public void Front_door_con_mas_origenes_sigue_necesitando_private_link()
    {
        var b = new ArchBuilder("t")
            .Node("fd", "frontDoor", null, null, "privateOrigin=false")
            .Node("s", "staticWebApp", null, null, "publicNetworkAccess=selected", "allowedNetworks=AzureFrontDoor.Backend")
            .Node("a", "appService")
            .Link(LinkKind.Traffic, "fd", "s")
            .Link(LinkKind.Traffic, "fd", "a");
        Assert.Equal([RuleStatus.Pass, RuleStatus.Fail], Status(b.Arch, "NET-028"));
    }

    [Theory]
    [InlineData("privatelink.3.azurestaticapps.net", RuleStatus.Pass)]
    [InlineData("privatelink.azurestaticapps.net", RuleStatus.Pass)]
    [InlineData("privatelink.x.azurestaticapps.net", RuleStatus.Fail)]
    [InlineData("privatelink..azurestaticapps.net", RuleStatus.Fail)]
    [InlineData("privatelink.azurewebsites.net", RuleStatus.Fail)]
    public void Zona_dns_de_static_web_apps_admite_cualquier_particion(string zone, RuleStatus expected)
    {
        var b = new ArchBuilder("t")
            .Node("pe", "privateEndpoint")
            .Node("s", "staticWebApp")
            .Node("z", "privateDnsZone", null, null, "zoneName=" + zone)
            .Link(LinkKind.PrivateEndpoint, "pe", "s")
            .Link(LinkKind.DnsLink, "pe", "z");
        Assert.Equal([expected], Status(b.Arch, "NET-010"));
    }

    [Theory]
    [InlineData("functionApp", RuleStatus.Pass)]
    [InlineData("apim", RuleStatus.Pass)]
    [InlineData("sqlDatabase", RuleStatus.Fail)]
    [InlineData("functionApp,apim", RuleStatus.Fail)]
    public void Static_web_app_enlaza_una_sola_api(string services, RuleStatus expected)
    {
        var b = new ArchBuilder("t").Node("s", "staticWebApp").Node("e", "entraId").Link(LinkKind.Traffic, "s", "e");
        foreach (var x in services.Split(','))
            b.Node(x, x).Link(LinkKind.Traffic, "s", x);
        Assert.Equal([expected], Status(b.Arch, "NET-030"));
    }

    [Fact]
    public void Toda_regla_se_ha_visto_cumplir_y_fallar()
    {
        // Estas solo distinguen "declarado" de "sin declarar".
        string[] declarative = ["REL-006", "GOV-005", "GOV-006", "GOV-015", "AI-005"];
        var seen = Table.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim().Split('|')[0]).ToHashSet();
        var pass = new HashSet<string>(seen);
        var fail = new HashSet<string>(seen);
        var archs = Templates
            .All.Select(t => t.Create())
            .Concat(Extra())
            .Concat(
                Breaks.Select(b =>
                {
                    var a = Templates.All.First(t => t.Id == b.Data.Item1).Create();
                    foreach (var op in b.Data.Item2.Split('|'))
                        Apply(a, op);
                    return a;
                })
            );
        foreach (var f in archs.SelectMany(a => new Evaluator().Evaluate(a, Today).Findings))
        {
            if (f.Check.Status == RuleStatus.Pass)
                pass.Add(f.Rule.Id);
            if (f.Check.Status == RuleStatus.Fail || declarative.Contains(f.Rule.Id) && f.Check.Status == RuleStatus.Unknown)
                fail.Add(f.Rule.Id);
        }
        Assert.Empty(
            BuiltInRules
                .All.Select(r => r.Id)
                .Except(pass)
                .Select(i => i + " nunca cumple")
                .Concat(BuiltInRules.All.Select(r => r.Id).Except(fail).Select(i => i + " nunca falla"))
        );
    }

    [Fact]
    public void Identificadores_unicos_y_catalogo_coherente()
    {
        Assert.Equal(BuiltInRules.All.Count, BuiltInRules.All.Select(r => r.Id).Distinct().Count());
        Assert.True(BuiltInRules.All.Count >= 80);
        Assert.All(ServiceCatalog.All, s => Assert.All(s.Parents.Where(p => p != "-"), p => Assert.True(ServiceCatalog.Get(p).IsContainer)));
        Assert.All(ServiceCatalog.All, s => Assert.Equal(s.Props.Length, s.Props.Select(p => p.Key).Distinct().Count()));
    }

    [Fact]
    public void Veredicto_y_excepciones()
    {
        Assert.Equal(Verdict.Vacia, new Evaluator().Evaluate(new(), Today).Verdict);
        var a = Templates.WebPaas();
        a.Find("sql")!.Props.Remove("backup");
        Assert.Equal(Verdict.Incompleta, new Evaluator().Evaluate(a, Today).Verdict);
        a.Find("sql")!.Props["backup"] = "false";
        Assert.Equal(Verdict.NoApta, new Evaluator().Evaluate(a, Today).Verdict);
        a.Exemptions.Add(
            new()
            {
                RuleId = "REL-005",
                ElementId = "sql",
                Justification = "Datos regenerables",
                Owner = "Ana",
                Expires = Today,
            }
        );
        Assert.Equal(Verdict.Apta, new Evaluator().Evaluate(a, Today).Verdict);
        Assert.Equal(Verdict.NoApta, new Evaluator().Evaluate(a, Today.AddDays(1)).Verdict); // caducada
        a.Exemptions[0].Owner = "";
        Assert.Equal(Verdict.NoApta, new Evaluator().Evaluate(a, Today).Verdict); // sin responsable
    }

    [Fact]
    public void Cidr_y_primer_hueco()
    {
        Assert.False(Cidr.TryParse("10.0.0.1/24", out _));
        Assert.False(Cidr.TryParse("10.0.0/24", out _));
        Assert.False(Cidr.TryParse("10.0.0.0/33", out _));
        Assert.True(Cidr.P("0.0.0.0/0").Contains(uint.MaxValue));
        Assert.Equal("10.0.1.0/24", Cidr.FirstFree([Cidr.P("10.0.0.0/16")], [Cidr.P("10.0.0.0/26")], 24).ToString());
        Assert.Null(Cidr.FirstFree([Cidr.P("10.0.0.0/24")], [Cidr.P("10.0.0.0/25")], 24));
    }

    [Fact]
    public void Archivo_con_ciclo_o_futuro_no_cuelga()
    {
        var a = ArchJson.Deserialize(
            """{"nodes":[{"id":"a","service":"vnet","name":"a","parent":"b"},{"id":"b","service":"vnet","name":"b","parent":"a"}],"links":[{"id":"l","kind":"traffic","from":"a","to":"zz"}]}"""
        );
        Assert.Empty(a.Links);
        _ = new Evaluator().Evaluate(a, Today);
        Assert.Throws<System.Text.Json.JsonException>(() => ArchJson.Deserialize("""{"schemaVersion":99}"""));
    }

    [Theory]
    [InlineData("vm-1", "vm-1")]
    [InlineData("vm-2", "vm-1")]
    public void Un_diseno_dentro_de_otra_peticion_tambien_se_limpia(string first, string second)
    {
        var json =
            $$$"""{"provider":"foundry","question":"","arch":{"nodes":[{"id":"vm-1","service":"vm","parent":"{{{first}}}"},{"id":"vm-2","service":"vm","parent":"{{{second}}}"}]}}""";
        var nodes = System.Text.Json.JsonSerializer.Deserialize<ArchSimulator.Core.Abstractions.AdviceRequest>(json, ArchJson.Options)!.Arch.Nodes;
        // Sin evaluarlo: con un ciclo no terminaría nunca.
        Assert.Contains(nodes, n => n.Parent is null);
        Assert.All(nodes, n => Assert.NotEqual(n.Id, n.Parent));
    }

    [Fact]
    public void Un_diseno_desmesurado_se_rechaza()
    {
        static string Chain(int count, int depth) =>
            ArchJson.Serialize(
                new()
                {
                    Nodes =
                    [
                        .. Enumerable
                            .Range(0, count)
                            .Select(i => new Node
                            {
                                Id = $"n{i}",
                                Service = "rg",
                                Parent = i % depth == 0 ? null : $"n{i - 1}",
                            }),
                    ],
                }
            );
        Assert.Equal(Architecture.MaxNodes, ArchJson.Deserialize(Chain(Architecture.MaxNodes, Architecture.MaxDepth)).Nodes.Count);
        Assert.Throws<System.Text.Json.JsonException>(() => ArchJson.Deserialize(Chain(Architecture.MaxNodes + 1, 1)));
        Assert.Throws<System.Text.Json.JsonException>(() => ArchJson.Deserialize(Chain(Architecture.MaxDepth + 1, Architecture.MaxDepth + 1)));
    }
}
