using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Tests;

/// <summary>Todo en Spain Central y Foundry en Sweden Central.</summary>
public class CrossRegionTests
{
    private static readonly string[] Attached = ["nsg", "routeTable", "natGateway"];

    private static ArchBuilder Base() =>
        new ArchBuilder("t")
            .Meta("spaincentral", "medium", "internal", 8, 4)
            .Node("rg", "resourceGroup", null, "rg-app")
            .Node("rgia", "resourceGroup", null, "rg-ia", "region=swedencentral")
            .Node("app", "appService", "rg", "app-chat", "sku=P1V3")
            .Node("kv", "keyVault", "rg", "kv-app")
            .Node("ai", "foundryAccount", "rgia", "aif-corp")
            .Link(LinkKind.Traffic, "app", "kv", "port=443");

    /// <summary>Solo se llama a un modelo.</summary>
    private static Architecture Models() => Base().Node("m", "foundryModel", "ai", "chat").Link(LinkKind.Traffic, "app", "m", "port=443").Arch;

    /// <summary>Un agente que busca en documentos de Spain Central, que la web también usa.</summary>
    private static ArchBuilder WithAgent() =>
        Base()
            .Node("g", "agentService", "ai", "agente")
            .Node("s", "aiSearch", "rg", "srch", "sku=S1")
            .Link(LinkKind.Traffic, "app", "g", "port=443")
            .Link(LinkKind.Traffic, "app", "s", "port=443")
            .Link(LinkKind.Traffic, "g", "s", "port=443")
            .Link(LinkKind.AgentTool, "g", "s", "access=read");

    private static Architecture Apply(Architecture a, Proposal p)
    {
        var r = ProposalApplier.Apply(a, p);
        Assert.Empty(r.Errors);
        return r.Result;
    }

    private static Architecture Prepare(Architecture a, bool hub = false, NetworkExit exit = NetworkExit.NatGateway) =>
        Apply(a, NetworkPlanner.Plan(a, NetworkPlanner.Recommended(a) with { Hub = hub, Exit = exit }));

    private static void AllPrivate(Architecture a)
    {
        foreach (var l in a.Links.Where(l => l.Kind == LinkKind.Traffic))
        {
            var t = new TraceEngine(a).Trace(new(l.From, l.To, "Tcp", 443, false));
            Assert.True(
                t.Outcome == TraceOutcome.Allowed,
                $"{l.From} -> {l.To}: " + string.Join(" | ", t.Hops.Select(h => $"{h.Stage}: {h.Status} {h.Detail}"))
            );
            Assert.Contains(t.Hops, h => h.Stage == "DNS" && h.Title.Contains("privatelink", StringComparison.Ordinal));
        }
    }

    private static List<string> NetworkFailures(Architecture a) =>
        [
            .. new Evaluator()
                .Evaluate(a, new(2026, 1, 1))
                .Findings.Where(f =>
                    f.Rule.Id is "NET-041" or "NET-006" or "NET-007" or "NET-008" or "NET-001" or "NET-002" && f.Check.Status == RuleStatus.Fail
                )
                .Select(f => $"{f.Rule.Id} {f.Check.Message}"),
        ];

    [Fact]
    public void Para_llamar_a_un_modelo_basta_un_endpoint_en_la_red_local()
    {
        var after = Prepare(Models());
        var ix = new ArchIndex(after);
        var vnet = Assert.Single(ix.Of("vnet"));
        Assert.Equal("spaincentral", ix.Region(vnet));
        Assert.Equal(vnet, ix.Vnet(ix.PrivateEndpointsOf(ix.Node("ai")!).Single()));
        Assert.DoesNotContain(after.Links, l => l.Kind == LinkKind.Peering);
        AllPrivate(after);
    }

    [Theory]
    [InlineData(false, NetworkExit.NatGateway)]
    [InlineData(false, NetworkExit.Firewall)]
    [InlineData(false, NetworkExit.None)]
    [InlineData(true, NetworkExit.NatGateway)]
    [InlineData(true, NetworkExit.Firewall)]
    public void Los_agentes_reciben_una_VNet_en_la_region_de_Foundry(bool hub, NetworkExit exit)
    {
        var a = WithAgent().Arch;
        var choices = NetworkPlanner.Recommended(a) with { Hub = hub, Exit = exit };
        var p = NetworkPlanner.Plan(a, choices);
        var after = Apply(a, p);
        var ix = new ArchIndex(after);
        var subnet = ix.IntegrationSubnet(ix.Node("g")!)!;
        var vnet = ix.Vnet(subnet)!;
        Assert.Equal(("vnet-swedencentral", "swedencentral", "rgia"), (vnet.Name, ix.Region(vnet), vnet.Parent));
        Assert.Equal("Microsoft.App/environments", subnet.Get("delegation"));
        Assert.Equal(24, ix.Prefix(subnet)!.Value.Prefix);
        Assert.Equal(hub ? 3 : 2, ix.Of("vnet").Count());
        AllPrivate(after);
        Assert.Empty(NetworkFailures(after));
        foreach (var id in new[] { "ai", "s", "kv" })
            Assert.Equal("disabled", after.Find(id)!.Get("publicNetworkAccess"));
        Assert.Contains(p.Assumptions, x =>
            x.Contains("vnet-swedencentral", StringComparison.Ordinal)
            && x.Contains("aif-corp", StringComparison.Ordinal)
            && x.Contains("se cobra", StringComparison.Ordinal)
        );
        // Azure exige que el NSG, las rutas y el NAT estén en la región de su VNet.
        foreach (var s in ix.Of("subnet"))
        {
            foreach (var x in Attached.Select(k => ix.Associated(s, k)).OfType<Node>())
                Assert.True(ix.Region(x) == ix.Region(ix.Vnet(s)!), $"{x.Name} está en {ix.Region(x)} y {s.Name} en {ix.Region(ix.Vnet(s)!)}");
        }
        var ranges = ix.Of("vnet").SelectMany(ix.AddressSpace).ToList();
        Assert.All(ranges, r => Assert.Single(ranges, o => o.Overlaps(r)));

        var again = NetworkPlanner.Plan(after, choices);
        Assert.True(
            again.IsEmpty,
            string.Join(
                " | ",
                again.Add.Select(x => x.Name).Concat(again.Set.Select(x => $"{x.Id}.{x.Key}")).Concat(again.Connect.Select(x => $"{x.Kind} {x.From}>{x.To}"))
            )
        );
    }

    [Fact]
    public void Lo_que_solo_usan_los_agentes_tiene_su_endpoint_junto_a_ellos()
    {
        var b = Base().Node("g", "agentService", "ai", "agente").Node("s", "aiSearch", "rg", "srch", "sku=S1");
        var after = Prepare(b.Link(LinkKind.Traffic, "app", "g", "port=443").Link(LinkKind.Traffic, "g", "s", "port=443").Arch);
        var ix = new ArchIndex(after);
        Assert.Equal("vnet-swedencentral", ix.Vnet(ix.PrivateEndpointsOf(ix.Node("s")!).Single())!.Name);
        AllPrivate(after);
    }

    [Fact]
    public void Con_una_VNet_ya_dibujada_solo_anade_la_que_falta()
    {
        var a = WithAgent().Node("v", "vnet", "rg", "vnet-mia", "addressSpace=10.0.0.0/16").Arch;
        var after = Prepare(a);
        var ix = new ArchIndex(after);
        Assert.Equal(["vnet-mia", "vnet-swedencentral"], ix.Of("vnet").Select(v => v.Name));
        Assert.Contains(ix.Peers(ix.Node("v")!), x => x.Vnet.Name == "vnet-swedencentral");
        AllPrivate(after);
    }

    [Fact]
    public void Si_ya_hay_una_VNet_en_la_region_la_usa()
    {
        var a = WithAgent()
            .Node("v", "vnet", "rg", "vnet-mia", "addressSpace=10.0.0.0/16")
            .Node("w", "vnet", "rgia", "vnet-ia", "addressSpace=10.1.0.0/16")
            .Arch;
        var after = Prepare(a);
        var ix = new ArchIndex(after);
        Assert.Equal(2, ix.Of("vnet").Count());
        Assert.Equal("w", ix.Vnet(ix.IntegrationSubnet(ix.Node("g")!)!)!.Id);
        AllPrivate(after);
    }

    [Fact]
    public void Si_todo_esta_con_Foundry_no_hace_falta_otra()
    {
        var b = WithAgent();
        b.Arch.Meta.PrimaryRegion = "swedencentral";
        var after = Prepare(b.Arch);
        Assert.Single(after.Nodes, n => n.Service == "vnet");
        AllPrivate(after);
    }

    [Fact]
    public void Si_no_cabe_un_24_usa_lo_minimo_que_admite()
    {
        var a = WithAgent()
            .Node("v", "vnet", "rg", "vnet-mia", "addressSpace=10.0.0.0/16")
            .Node("w", "vnet", "rgia", "vnet-ia", "addressSpace=10.1.0.0/25")
            .Arch;
        var ix = new ArchIndex(Prepare(a));
        Assert.InRange(ix.Prefix(ix.IntegrationSubnet(ix.Node("g")!)!)!.Value.Prefix, 26, 27);
    }

    [Fact]
    public void El_agente_ofrece_su_VNet_sin_preparar_lo_demas()
    {
        var a = WithAgent().Node("v", "vnet", "rg", "vnet-mia", "addressSpace=10.0.0.0/16").Arch;
        var hint = Assert.Single(ConnectAdvisor.Hints(a, "g"));
        Assert.Contains("Sweden Central", hint.Text, StringComparison.Ordinal);
        var after = Apply(a, hint.Proposal!);
        var ix = new ArchIndex(after);
        Assert.Equal("vnet-swedencentral", ix.Vnet(ix.IntegrationSubnet(ix.Node("g")!)!)!.Name);
        Assert.Contains(ix.Peers(ix.Node("v")!), x => x.Vnet.Name == "vnet-swedencentral");
        Assert.Empty(ix.Of("privateEndpoint"));
        Assert.DoesNotContain(NetworkFailures(after), f => f.StartsWith("NET-041", StringComparison.Ordinal));
    }

    [Fact]
    public void Un_agente_en_la_VNet_de_otra_region_se_puede_arreglar()
    {
        var a = WithAgent()
            .Node("v", "vnet", "rg", "vnet-mia", "addressSpace=10.0.0.0/16")
            .Node("sn", "subnet", "v", "snet-agentes", "prefix=10.0.1.0/24", "delegation=Microsoft.App/environments")
            .Link(LinkKind.VnetIntegration, "g", "sn")
            .Arch;
        Assert.Contains(NetworkFailures(a), f => f.StartsWith("NET-041", StringComparison.Ordinal));
        var after = Apply(a, ConnectAdvisor.Hints(a, "g")[0].Proposal!);
        Assert.DoesNotContain(NetworkFailures(after), f => f.StartsWith("NET-041", StringComparison.Ordinal));
        Assert.Single(after.Links, l => l.Kind == LinkKind.VnetIntegration && l.From == "g");
    }

    [Fact]
    public void Sin_agentes_la_cuenta_dice_que_basta_el_endpoint()
    {
        var a = Models();
        a.Nodes.Add(
            new Node
            {
                Id = "v",
                Service = "vnet",
                Name = "vnet-mia",
                Parent = "rg",
                Props = { ["addressSpace"] = "10.0.0.0/16" },
            }
        );
        Assert.Contains(ConnectAdvisor.Hints(a, "ai"), h => h.Text.Contains("no hace falta peering", StringComparison.Ordinal));
    }

    [Fact]
    public void Foundry_y_la_VNet_de_sus_agentes_van_en_la_misma_suscripcion()
    {
        var b = new ArchBuilder("t")
            .Meta("swedencentral", "medium", "internal", 8, 4)
            .Node("s1", "subscription", null, "sub-red")
            .Node("s2", "subscription", null, "sub-ia")
            .Node("r1", "resourceGroup", "s1", "rg-red")
            .Node("r2", "resourceGroup", "s2", "rg-ia")
            .Node("v", "vnet", "r1", "vnet-red", "addressSpace=10.0.0.0/16")
            .Node("sn", "subnet", "v", "snet-agentes", "prefix=10.0.1.0/24", "delegation=Microsoft.App/environments")
            .Node("ai", "foundryAccount", "r2", "aif-corp")
            .Node("g", "agentService", "ai", "agente")
            .Link(LinkKind.VnetIntegration, "g", "sn");
        Assert.Contains(NetworkFailures(b.Arch), f => f.StartsWith("NET-041", StringComparison.Ordinal) && f.Contains("suscripci", StringComparison.Ordinal));
        b.Arch.Find("r1")!.Parent = "s2";
        Assert.Empty(NetworkFailures(b.Arch));
    }

    [Fact]
    public void El_asistente_sabe_que_VNets_haran_falta()
    {
        Assert.Equal(["swedencentral"], NetworkPlanner.ExtraRegions(WithAgent().Arch).Select(x => x.Region));
        Assert.Empty(NetworkPlanner.ExtraRegions(Models()));
    }

    /// <summary>Una VNet en España con un private endpoint hacia los servicios que se digan.</summary>
    private static ArchBuilder Endpoint(string region, params string[] targets)
    {
        var b = new ArchBuilder("x")
            .Meta("spaincentral", "low", "internal", 4, 4)
            .Node("v", "vnet", null, "vnet-1", "addressSpace=10.0.0.0/16")
            .Node("s", "subnet", "v", "snet-pe", "prefix=10.0.0.0/24")
            .Node("pe", "privateEndpoint", "s", "pe-1");
        foreach (var t in targets)
            b.Node(t, "foundryAccount", null, t, "region=" + region).Link(LinkKind.PrivateEndpoint, "pe", t);
        return b;
    }

    [Fact]
    public void Llegar_a_otra_region_por_private_endpoint_se_explica_y_no_falla()
    {
        var a = Endpoint("swedencentral", "aif").Arch;

        var (service, text) = Assert.Single(NetworkAdvisor.CrossRegion(a));

        Assert.Equal("aif", service.Id);
        Assert.Contains("aif está en Sweden Central y se llega a él por pe-1, en vnet-1 (Spain Central)", text);
        Assert.Contains("se cobra", text);
        Assert.DoesNotContain(new Evaluator().Evaluate(a, new(2026, 12, 31)).Gaps, g => g.Rule.Id is "NET-041" or "NET-045");
        Assert.Empty(NetworkAdvisor.CrossRegion(Endpoint("Spain Central", "aif").Arch));
    }

    [Fact]
    public void Un_private_endpoint_solo_admite_un_destino()
    {
        var gap = Assert.Single(new Evaluator().Evaluate(Endpoint("spaincentral", "uno", "dos").Arch, new(2026, 12, 31)).Gaps, g => g.Rule.Id == "NET-045");

        Assert.Equal(Severity.Critical, gap.Rule.Severity);
        Assert.Contains("pe-1 apunta a 2 servicios (uno, dos)", gap.Check.Message);
    }
}
