using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Network;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Model.LinkKind;

namespace ArchSimulator.Tests;

public class NetworkTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);

    private static List<RuleStatus> Status(Architecture a, string id) =>
        BuiltInRules.All.Single(r => r.Id == id).Evaluate(new ArchIndex(a)).Select(c => c.Status).ToList();

    private static Node N(string service, string? sku) =>
        new ArchBuilder("t").Node("n", service, null, null, sku is null ? [] : ["sku=" + sku]).Arch.Find("n")!;

    private static ArchBuilder Net(string delegation = "", string prefix = "10.0.1.0/24") =>
        new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16", "region=spaincentral")
            .Node("s", "subnet", "v", null, delegation.Length > 0 ? ["prefix=" + prefix, "delegation=" + delegation] : ["prefix=" + prefix]);

    // ---- matriz
    [Fact]
    public void La_matriz_es_coherente_con_el_catalogo()
    {
        foreach (var (service, modes) in NetworkProfiles.All)
        {
            Assert.NotNull(ServiceCatalog.Find(service));
            foreach (var m in modes)
            {
                Assert.StartsWith("https://learn.microsoft.com/azure/", m.Url, StringComparison.Ordinal);
                if (m is { MinPrefix: { } min, RecommendedPrefix: { } rec })
                    Assert.True(rec <= min, $"{service}: /{rec} es menor que el mínimo /{min}");
                if (m.Skus is null)
                    continue;
                Assert.NotEmpty(m.Skus);
                Assert.NotNull(ServiceCatalog.Get(service).Prop("sku"));
                // Un plan de la matriz que el resolutor no reconociera sería una fila muerta.
                if (service != "appService")
                    Assert.All(m.Skus, s => Assert.Equal(s, NetworkSupport.Tier(service, s)));
            }
            // Dos filas del mismo modo no pueden competir por un plan.
            foreach (var g in modes.GroupBy(m => m.Kind))
            {
                var skus = g.SelectMany(m => m.Skus ?? ["*"]).ToList();
                Assert.Equal(skus.Count, skus.Distinct().Count());
            }
        }
    }

    [Theory]
    [InlineData("F1", "Free")]
    [InlineData("D1", "Shared")]
    [InlineData("b1", "Basic")]
    [InlineData("S2", "Standard")]
    [InlineData("P1", "Premium")]
    [InlineData("P1v2", "PremiumV2")]
    [InlineData("P0v3", "PremiumV3")]
    [InlineData("P1 mv3", "PremiumV3")]
    [InlineData("P2mv4", "PremiumV4")]
    [InlineData("EP1", "ElasticPremium")]
    [InlineData("I1v2", "IsolatedV2")]
    [InlineData("I1", null)]
    [InlineData("grande", null)]
    public void El_plan_de_App_Service_se_reduce_a_su_familia(string sku, string? tier) => Assert.Equal(tier, NetworkSupport.Tier("appService", sku));

    [Theory]
    [InlineData("apim", "Premium", NetKind.Injection, NetState.Supported)]
    [InlineData("apim", "PremiumV2", NetKind.Injection, NetState.Supported)]
    [InlineData("apim", "StandardV2", NetKind.Injection, NetState.Unsupported)]
    [InlineData("apim", "StandardV2", NetKind.Integration, NetState.Supported)]
    [InlineData("apim", "Basic", NetKind.Integration, NetState.Unsupported)]
    [InlineData("apim", null, NetKind.Integration, NetState.Unknown)]
    [InlineData("appService", "F1", NetKind.Integration, NetState.Unsupported)]
    [InlineData("appService", "B1", NetKind.Integration, NetState.Supported)]
    [InlineData("appService", "grande", NetKind.Integration, NetState.Unknown)]
    [InlineData("functionApp", "Consumption", NetKind.Integration, NetState.Unsupported)]
    [InlineData("functionApp", "Consumption", NetKind.PrivateEndpoint, NetState.Unsupported)]
    [InlineData("functionApp", "FlexConsumption", NetKind.Integration, NetState.Supported)]
    [InlineData("logicApp", "Consumption", NetKind.Integration, NetState.Unsupported)]
    [InlineData("serviceBus", "Standard", NetKind.PrivateEndpoint, NetState.Unsupported)]
    [InlineData("serviceBus", "Premium", NetKind.PrivateEndpoint, NetState.Supported)]
    [InlineData("acr", "Basic", NetKind.PrivateEndpoint, NetState.Unsupported)]
    [InlineData("eventHubs", "Basic", NetKind.PrivateEndpoint, NetState.Unsupported)]
    [InlineData("aiSearch", "Free", NetKind.PrivateEndpoint, NetState.Unsupported)]
    [InlineData("aiSearch", "standard", NetKind.PrivateEndpoint, NetState.Supported)]
    [InlineData("staticWebApp", "Free", NetKind.PrivateEndpoint, NetState.Unsupported)]
    [InlineData("keyVault", null, NetKind.PrivateEndpoint, NetState.Supported)]
    [InlineData("keyVault", null, NetKind.Integration, NetState.Unsupported)]
    public void Cada_plan_admite_lo_que_dice_Learn(string service, string? sku, NetKind kind, NetState expected)
    {
        var a = NetworkSupport.Resolve(N(service, sku), kind);
        Assert.Equal(expected, a.State);
        if (expected == NetState.Unknown)
            Assert.NotEmpty(a.Allowed);
    }

    [Theory]
    [InlineData("FlexConsumption", "Microsoft.App/environments")]
    [InlineData("Premium", "Microsoft.Web/serverFarms")]
    [InlineData("Dedicated", "Microsoft.Web/serverFarms")]
    public void La_delegacion_de_Functions_depende_del_plan(string sku, string delegation)
    {
        Assert.Equal([RuleStatus.Pass], Status(Integrated("functionApp", sku, delegation), "NET-007"));
        Assert.Equal([RuleStatus.Fail], Status(Integrated("functionApp", sku, "Microsoft.Sql/managedInstances"), "NET-007"));
    }

    // ---- reglas
    private static Architecture Integrated(string service, string? sku, string delegation = "Microsoft.Web/serverFarms", string? region = "spaincentral")
    {
        string?[] props = [sku is null ? null : "sku=" + sku, region is null ? null : "region=" + region];
        return Net(delegation).Node("a", service, null, null, [.. props.OfType<string>()]).Link(VnetIntegration, "a", "s").Arch;
    }

    [Theory]
    [InlineData("P1v3", RuleStatus.Pass)]
    [InlineData("F1", RuleStatus.Fail)]
    [InlineData(null, RuleStatus.Unknown)]
    public void NET_037_integracion_segun_plan(string? sku, RuleStatus expected) => Assert.Equal([expected], Status(Integrated("appService", sku), "NET-037"));

    [Theory]
    [InlineData("PremiumV2", RuleStatus.Pass)]
    [InlineData("StandardV2", RuleStatus.Fail)]
    [InlineData(null, RuleStatus.Unknown)]
    public void NET_038_inyeccion_segun_plan(string? sku, RuleStatus expected) =>
        Assert.Equal([expected], Status(Net().Node("a", "apim", "s", null, sku is null ? [] : ["sku=" + sku]).Arch, "NET-038"));

    [Theory]
    [InlineData("Premium", RuleStatus.Pass)]
    [InlineData("Standard", RuleStatus.Fail)]
    [InlineData(null, RuleStatus.Unknown)]
    public void NET_039_private_endpoint_segun_plan(string? sku, RuleStatus expected) =>
        Assert.Equal([expected], Status(WithEndpoint("serviceBus", sku).Arch, "NET-039"));

    private static ArchBuilder WithEndpoint(string service, string? sku) =>
        Net().Node("pe", "privateEndpoint", "s").Node("d", service, null, null, sku is null ? [] : ["sku=" + sku]).Link(PrivateEndpoint, "pe", "d");

    [Fact]
    public void El_fallo_nombra_los_planes_que_valen_y_no_cambia_el_plan_solo()
    {
        var c = BuiltInRules.All.Single(r => r.Id == "NET-039").Evaluate(new ArchIndex(WithEndpoint("serviceBus", "Standard").Arch)).Single();
        Assert.Contains("Premium", c.Message, StringComparison.Ordinal);
        Assert.Null(c.Fix);
    }

    [Fact]
    public void NET_040_postgres_inyectado_no_admite_private_endpoint()
    {
        ArchBuilder B() => Net("Microsoft.DBforPostgreSQL/flexibleServers").Node("p", "subnet", "v", null, "prefix=10.0.2.0/24").Node("db", "postgres", "s");
        Assert.Equal([RuleStatus.Pass], Status(B().Arch, "NET-040"));
        Assert.Equal([RuleStatus.Fail], Status(B().Node("pe", "privateEndpoint", "p").Link(PrivateEndpoint, "pe", "db").Arch, "NET-040"));
    }

    [Fact]
    public void NET_040_no_se_inyecta_e_integra_a_la_vez()
    {
        var b = Net().Node("o", "subnet", "v").Node("a", "apim", "s", null, "sku=PremiumV2").Link(VnetIntegration, "a", "o");
        Assert.Equal([RuleStatus.Fail], Status(b.Arch, "NET-040"));
    }

    [Theory]
    [InlineData("spaincentral", RuleStatus.Pass)]
    [InlineData("westeurope", RuleStatus.Fail)]
    [InlineData(null, RuleStatus.Unknown)]
    public void NET_041_misma_region(string? region, RuleStatus expected) =>
        Assert.Equal([expected], Status(Integrated("appService", "B1", region: region), "NET-041"));

    [Fact]
    public void NET_042_una_integracion_por_servicio()
    {
        Assert.Equal([RuleStatus.Pass], Status(Integrated("appService", "B1"), "NET-042"));
        var b = Net().Node("s2", "subnet", "v").Node("a", "appService").Link(VnetIntegration, "a", "s").Link(VnetIntegration, "a", "s2");
        Assert.Equal([RuleStatus.Fail], Status(b.Arch, "NET-042"));
        // Databricks usa dos: una pública y otra privada.
        b = Net().Node("s2", "subnet", "v").Node("a", "databricks").Link(VnetIntegration, "a", "s").Link(VnetIntegration, "a", "s2");
        Assert.Equal([RuleStatus.Pass], Status(b.Arch, "NET-042"));
    }

    [Theory]
    [InlineData("10.0.1.0/26", RuleStatus.Pass, RuleStatus.Pass)]
    [InlineData("10.0.1.0/28", RuleStatus.Pass, RuleStatus.Fail)]
    [InlineData("10.0.1.0/29", RuleStatus.Fail, RuleStatus.Fail)]
    public void NET_006_y_043_tamano_minimo_y_recomendado(string prefix, RuleStatus min, RuleStatus recommended)
    {
        var a = Net("Microsoft.Web/serverFarms", prefix).Node("a", "appService", null, null, "sku=P1v3").Link(VnetIntegration, "a", "s").Arch;
        Assert.Equal([min], Status(a, "NET-006"));
        Assert.Equal([recommended], Status(a, "NET-043"));
    }

    [Fact]
    public void NET_044_conexiones_importadas_entre_extremos_invalidos()
    {
        var ok = Net().Node("a", "appService").Link(VnetIntegration, "a", "s");
        Assert.Equal([RuleStatus.Pass], Status(ok.Arch, "NET-044"));
        // El sentido no cambia lo que significa una integración.
        Assert.Equal([RuleStatus.Pass], Status(Net().Node("a", "appService").Link(VnetIntegration, "s", "a").Arch, "NET-044"));
        var bad = Net().Node("k", "keyVault").Link(VnetIntegration, "k", "s");
        Assert.Equal([RuleStatus.Fail], Status(bad.Arch, "NET-044"));
    }

    [Fact]
    public void NET_007_APIM_clasico_exige_una_subnet_sin_delegar()
    {
        Assert.Equal([RuleStatus.Pass], Status(Net().Node("a", "apim", "s", null, "sku=Premium").Arch, "NET-007"));
        Assert.Equal([RuleStatus.Fail], Status(Net("Microsoft.Web/serverFarms").Node("a", "apim", "s", null, "sku=Premium").Arch, "NET-007"));
    }

    [Theory]
    [InlineData("appService", "sku=B1", "logicApp", "sku=Standard", RuleStatus.Pass)] // misma delegación
    [InlineData("appService", "sku=B1", "functionApp", "sku=FlexConsumption", RuleStatus.Fail)]
    [InlineData("apim", "sku=StandardV2", "apim", "sku=StandardV2", RuleStatus.Fail)] // solo cabe una
    public void NET_008_quien_puede_compartir_subnet(string one, string skuOne, string two, string skuTwo, RuleStatus expected)
    {
        var b = Net().Node("a", one, null, null, skuOne).Node("b", two, null, null, skuTwo).Link(VnetIntegration, "a", "s").Link(VnetIntegration, "b", "s");
        Assert.Equal([expected], Status(b.Arch, "NET-008"));
    }

    [Fact]
    public void NET_008_no_admite_private_endpoints_en_la_subnet_de_integracion()
    {
        var a = Net().Node("a", "appService", null, null, "sku=B1").Node("pe", "privateEndpoint", "s").Link(VnetIntegration, "a", "s").Arch;
        Assert.Equal([RuleStatus.Fail], Status(a, "NET-008"));
    }

    [Fact]
    public void NET_008_los_agentes_de_una_cuenta_cuentan_como_uno()
    {
        var b = Net()
            .Node("f", "foundryAccount")
            .Node("a1", "agentService", "f")
            .Node("a2", "agentService", "f")
            .Link(VnetIntegration, "a1", "s")
            .Link(VnetIntegration, "a2", "s");
        Assert.Equal([RuleStatus.Pass], Status(b.Arch, "NET-008"));
    }

    // ---- trazador
    [Theory]
    [InlineData("StandardV2", TraceOutcome.Allowed)]
    [InlineData("Basic", TraceOutcome.Blocked)]
    [InlineData(null, TraceOutcome.Indeterminate)]
    public void Traza_desde_un_origen_integrado(string? sku, TraceOutcome expected)
    {
        var a = Net("Microsoft.Web/serverFarms")
            .Node("a", "apim", null, null, sku is null ? [] : ["sku=" + sku])
            .Node("vm", "vm", "s")
            .Link(VnetIntegration, "a", "s")
            .Arch;
        Assert.Equal(expected, new TraceEngine(a).Trace(new("a", "vm", CheckIdentity: false)).Outcome);
    }

    [Theory]
    [InlineData("Premium", TraceOutcome.Allowed)]
    [InlineData("Standard", TraceOutcome.Blocked)]
    [InlineData(null, TraceOutcome.Indeterminate)]
    public void Traza_hacia_un_private_endpoint(string? sku, TraceOutcome expected)
    {
        var a = WithEndpoint("serviceBus", sku)
            .Node("vm", "vm", "s")
            .Node("z", "privateDnsZone", null, null, "zoneName=privatelink.servicebus.windows.net")
            .Link(DnsLink, "z", "v")
            .Link(DnsLink, "pe", "z")
            .Arch;
        a.Find("d")!.Props["publicNetworkAccess"] = "disabled";
        Assert.Equal(expected, new TraceEngine(a).Trace(new("vm", "d", CheckIdentity: false)).Outcome);
    }

    [Theory]
    [InlineData("true", TraceOutcome.Blocked)]
    [InlineData("false", TraceOutcome.Allowed)]
    [InlineData(null, TraceOutcome.Indeterminate)]
    public void Sin_enrutar_todo_la_salida_publica_no_pasa_por_la_vnet(string? routeAll, TraceOutcome expected)
    {
        var a = Net("Microsoft.Web/serverFarms")
            .Node("a", "functionApp", null, null, "sku=Premium")
            .Node("r", "routeTable", null, null, "routes=0.0.0.0/0 None")
            .Node("x", "externalApi")
            .Link(Association, "r", "s")
            .Link(VnetIntegration, "a", "s", routeAll is null ? [] : ["routeAll=" + routeAll])
            .Arch;
        var r = new TraceEngine(a).Trace(new("a", "x", CheckIdentity: false));
        Assert.Equal(expected, r.Outcome);
        if (routeAll is null)
            Assert.Contains(r.Hops, h => h.Missing?.EndsWith(".routeAll", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void Sin_declarar_enrutar_todo_no_se_pregunta_si_da_igual()
    {
        var a = Net("Microsoft.Web/serverFarms")
            .Node("a", "functionApp", null, null, "sku=Premium")
            .Node("x", "externalApi")
            .Link(VnetIntegration, "a", "s")
            .Arch;
        Assert.Equal(TraceOutcome.Allowed, new TraceEngine(a).Trace(new("a", "x", CheckIdentity: false)).Outcome);
    }

    // ---- validador
    [Fact]
    public void El_validador_separa_las_conexiones_por_estado()
    {
        var a = Net("Microsoft.Web/serverFarms")
            .Node("ok", "appService", null, null, "sku=P1v3", "region=spaincentral")
            .Node("ko", "appService", null, null, "sku=F1", "region=spaincentral")
            .Node("no", "appService", null, null, "region=spaincentral")
            .Node("n", "nsg")
            .Node("nat", "natGateway")
            .Link(Association, "n", "s")
            .Link(Association, "nat", "s")
            .Link(VnetIntegration, "ok", "s")
            .Link(VnetIntegration, "ko", "s")
            .Link(VnetIntegration, "no", "s")
            .Arch;
        var rows = NetworkValidator.Validate(a, new Evaluator().Evaluate(a, Today)).Where(r => r.Link?.Kind == VnetIntegration).ToDictionary(r => r.From.Id);
        Assert.Equal(RuleStatus.Fail, rows["ko"].Status);
        Assert.Contains(rows["ko"].Problems, p => p.Rule.Id == "NET-037");
        Assert.Equal(RuleStatus.Unknown, rows["no"].Status);
        Assert.Equal(RuleStatus.Pass, rows["ok"].Status);
        Assert.DoesNotContain(rows["ok"].Problems, p => p.Rule.Id == "NET-037");
    }

    // ---- recomendaciones
    /// <summary>Todos los servicios y planes con algo que recomendar. El plan vacío es el de los que no dependen de él.</summary>
    public static TheoryData<string, string> Advisable
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var d in ServiceCatalog.All.Where(d => d.Placement == Placement.Paas || NetworkProfiles.All.ContainsKey(d.Id)))
            {
                var skus = NetworkProfiles.All.GetValueOrDefault(d.Id, []).SelectMany(m => m.Skus ?? []).Distinct().ToList();
                if (d.Id == "appService")
                    skus = ["B1", "P1v3", "EP1", "I1v2"];
                foreach (var sku in skus.DefaultIfEmpty(""))
                    data.Add(d.Id, sku);
            }
            return data;
        }
    }

    [Theory, MemberData(nameof(Advisable))]
    public void Aplicar_la_recomendacion_no_rompe_nada_y_la_completa(string service, string sku)
    {
        var b = new ArchBuilder("t").Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16", "region=spaincentral");
        string[] props = sku.Length > 0 ? ["region=spaincentral", "sku=" + sku] : ["region=spaincentral"];
        b.Node("n", service, null, null, props).Node("x", "externalApi");
        // Lo que solo existe dentro de una subnet, como un DNS Resolver, no llama a otros servicios.
        if (ServiceCatalog.Get(service).Placement == Placement.Paas)
            b.Link(Traffic, "n", "x");
        if (NetworkAdvisor.For(b.Arch, "n") is not { } advice)
            return;
        Assert.StartsWith("https://learn.microsoft.com/azure/", advice.Url, StringComparison.Ordinal);
        Assert.NotEmpty(advice.Steps);
        if (advice.Proposal is not { } p)
        {
            Assert.Contains(advice.Steps, s => s.State != StepState.Missing);
            return;
        }
        var before = Severe(b.Arch);
        var applied = ProposalApplier.Apply(b.Arch, p);
        Assert.Empty(applied.Errors);
        Assert.Empty(Severe(applied.Result).Except(before));
        var again = NetworkAdvisor.For(applied.Result, "n")!;
        Assert.Null(again.Proposal);
        Assert.DoesNotContain(again.Steps, s => s.State == StepState.Missing);

        static HashSet<string> Severe(Architecture a) =>
            [
                .. new Evaluator()
                    .Evaluate(a, Today)
                    .Gaps.Where(g =>
                        g.Rule.Severity >= Severity.High
                        && g.Check.Status == RuleStatus.Fail
                        && (g.Rule.Id.StartsWith("NET-", StringComparison.Ordinal) || g.Rule.Id == "TRC-001")
                    )
                    .Select(g => $"{g.Rule.Id}: {g.Check.Message}"),
            ];
    }

    [Fact]
    public void Con_un_plan_que_no_lo_admite_el_paso_queda_bloqueado()
    {
        var a = Net().Node("n", "serviceBus", null, null, "sku=Standard", "region=spaincentral").Arch;
        var advice = NetworkAdvisor.For(a, "n")!;
        Assert.Null(advice.Proposal);
        Assert.Contains(advice.Steps, s => s.State == StepState.Blocked && s.Detail.Contains("Premium", StringComparison.Ordinal));
    }

    [Fact]
    public void Con_varias_vnets_hay_que_elegir()
    {
        var a = new ArchBuilder("t")
            .Node("v1", "vnet", null, null, "addressSpace=10.0.0.0/16")
            .Node("v2", "vnet", null, null, "addressSpace=10.1.0.0/16")
            .Node("k", "keyVault")
            .Arch;
        var advice = NetworkAdvisor.For(a, "k")!;
        Assert.Equal(["v1", "v2"], advice.Vnets.Select(v => v.Id));
        Assert.Null(advice.Proposal);
        Assert.Contains(NetworkAdvisor.For(a, "k", "v2")!.Proposal!.Add, x => x.Service == "subnet" && x.Parent == "v2");
    }

    [Fact]
    public void Sin_vnet_se_explica_y_no_se_propone_nada()
    {
        var advice = NetworkAdvisor.For(new ArchBuilder("t").Node("k", "keyVault").Arch, "k")!;
        Assert.Null(advice.Proposal);
        Assert.Empty(advice.Vnets);
    }

    [Fact]
    public void No_cierra_el_acceso_publico_si_corta_trafico_que_funciona()
    {
        var a = Net()
            .Node("i", "internet")
            .Node("n", "appService", null, null, "sku=P1v3", "region=spaincentral", "publicNetworkAccess=enabled", "httpsOnly=true")
            .Link(Traffic, "i", "n", "port=443", "encrypted=true")
            .Arch;
        Assert.Equal(TraceOutcome.Allowed, new TraceEngine(a).Trace(new("i", "n")).Outcome);
        var advice = NetworkAdvisor.For(a, "n")!;
        Assert.Contains(advice.Steps, s => s.State == StepState.Blocked && s.Title == "Acceso público cerrado");
        Assert.DoesNotContain(advice.Proposal!.Set, s => s.Key == "publicNetworkAccess");
    }

    [Fact]
    public void Reutiliza_la_zona_dns_existente()
    {
        var a = Net().Node("z", "privateDnsZone", null, null, "zoneName=privatelink.vaultcore.azure.net").Node("k", "keyVault").Arch;
        var p = NetworkAdvisor.For(a, "k")!.Proposal!;
        Assert.DoesNotContain(p.Add, x => x.Service == "privateDnsZone");
        Assert.Contains(p.Connect, c => c.Kind == nameof(DnsLink) && c.From == "z" && c.To == "v");
    }
}
