using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Tests;

public class RuleAdvisorTests
{
    /// <summary>Una subnet «web» que llama a otra «datos», protegida por un NSG.</summary>
    private static ArchBuilder Net(string rules = "") =>
        new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16", "region=spaincentral")
            .Node("s-web", "subnet", "v", "snet-web", "prefix=10.0.1.0/24", "defaultOutboundAccess=enabled")
            .Node("s-datos", "subnet", "v", "snet-datos", "prefix=10.0.2.0/24", "defaultOutboundAccess=enabled")
            .Node("web", "vm", "s-web", "web", "listenPorts=443")
            .Node("otra", "vm", "s-web", "otra", "listenPorts=443")
            .Node("nsg", "nsg", null, "nsg-datos", [.. new[] { "rules=" + rules }.Where(_ => rules.Length > 0)])
            .Link(LinkKind.Association, "nsg", "s-datos");

    private static ArchBuilder WithDb(string rules = "") =>
        Net(rules).Node("db", "vm", "s-datos", "db", "listenPorts=1433").Link(LinkKind.Traffic, "web", "db", "port=1433");

    private static Architecture Apply(Architecture a, Proposal p)
    {
        var r = ProposalApplier.Apply(a, p);
        Assert.Empty(r.Errors);
        return r.Result;
    }

    private static (Architecture After, RuleAdvice Advice, List<string> Rules) Advise(Architecture a, string guard = "nsg")
    {
        var advice = RuleAdvisor.For(a, guard);
        Assert.NotNull(advice.Proposal);
        var after = Apply(a, advice.Proposal);
        return (after, advice, [.. after.Find(guard)!.Get("rules")!.Split('\n')]);
    }

    private static TraceOutcome Reach(Architecture a, string from, string to, int port) => new TraceEngine(a).Trace(new(from, to, "Tcp", port, false)).Outcome;

    [Fact]
    public void Permite_lo_dibujado_y_cierra_el_resto()
    {
        var a = WithDb().Arch;
        var (after, _, rules) = Advise(a);
        Assert.Equal(["100 Allow Inbound Tcp s-web s-datos 1433", "200 Allow Inbound * AzureLoadBalancer * *", "4096 Deny Inbound * * * *"], rules);
        Assert.Equal(TraceOutcome.Allowed, Reach(after, "web", "db", 1433));
        Assert.Equal(TraceOutcome.Blocked, Reach(after, "web", "db", 22));
        Assert.Null(a.Find("nsg")!.Get("rules"));
    }

    [Fact]
    public void Repetirlo_no_anade_nada()
    {
        var (after, _, _) = Advise(WithDb().Arch);
        var again = RuleAdvisor.For(after, "nsg");
        Assert.Null(again.Proposal);
        Assert.Contains("ya permiten", again.Notes[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Conserva_las_reglas_y_las_notas_que_hay()
    {
        var (_, _, rules) = Advise(WithDb("# mía\n150 Allow Inbound Tcp 10.9.0.0/16 * 22\n4000 Deny Inbound * * * *").Arch);
        Assert.Equal("# mía", rules[0]);
        Assert.Equal("150 Allow Inbound Tcp 10.9.0.0/16 * 22", rules[1]);
        Assert.Contains("4000 Deny Inbound * * * *", rules);
        Assert.Single(rules, r => r.Contains("Deny", StringComparison.Ordinal));
        Assert.Contains(rules, r => r.EndsWith("Allow Inbound Tcp s-web s-datos 1433", StringComparison.Ordinal));
    }

    [Fact]
    public void Una_denegacion_tuya_manda_y_se_explica()
    {
        var (after, advice, rules) = Advise(WithDb("100 Deny Inbound Tcp 10.0.1.0/24 * 1433").Arch);
        Assert.Contains(advice.Notes, n => n.Contains("una regla tuya", StringComparison.Ordinal));
        Assert.DoesNotContain(rules, r => r.Contains("s-web", StringComparison.Ordinal));
        Assert.Equal(TraceOutcome.Blocked, Reach(after, "web", "db", 1433));
    }

    [Fact]
    public void Junta_los_puertos_del_mismo_camino()
    {
        var (_, _, rules) = Advise(WithDb().Link(LinkKind.Traffic, "otra", "db", "port=443").Arch);
        Assert.Contains("100 Allow Inbound Tcp s-web s-datos 443,1433", rules);
    }

    [Fact]
    public void Lo_exigido_cuenta_como_dibujado()
    {
        var b = WithDb();
        b.Arch.Requirements.Add(
            new()
            {
                Kind = RequirementKind.MustReach,
                From = "otra",
                To = "db",
                Port = 8080,
            }
        );
        b.Arch.Find("db")!.Props["listenPorts"] = "1433,8080";
        Assert.Contains("100 Allow Inbound Tcp s-web s-datos 1433,8080", Advise(b.Arch).Rules);
    }

    [Fact]
    public void Un_balanceador_no_cambia_el_origen()
    {
        var a = Net()
            .Node("db", "vm", "s-datos", "api", "listenPorts=443")
            .Node("lb", "loadBalancer", "s-web", "lb")
            .Node("op", "onPremises", null, "Oficina", "cidr=192.168.0.0/16")
            .Link(LinkKind.Traffic, "op", "lb", "port=443")
            .Link(LinkKind.Traffic, "lb", "db", "port=443")
            .Arch;
        Assert.Contains(Advise(a).Rules, r => r.EndsWith("Allow Inbound Tcp op s-datos 443", StringComparison.Ordinal));
    }

    [Fact]
    public void Sin_puerto_lo_dice()
    {
        var a = Net().Node("db", "vm", "s-datos", "db").Link(LinkKind.Traffic, "web", "db").Arch;
        Assert.Contains(Advise(a).Advice.Notes, n => n.Contains("no dice su puerto", StringComparison.Ordinal));
    }

    [Fact]
    public void Avisa_de_que_Bastion_dejara_de_entrar()
    {
        var b = WithDb().Node("s-bas", "subnet", "v", "AzureBastionSubnet", "prefix=10.0.9.0/26").Node("bas", "bastion", "s-bas", "bastion", "sku=Standard");
        Assert.Contains(Advise(b.Arch).Advice.Notes, n => n.Contains("no podrá entrar en db", StringComparison.Ordinal));
        b.Arch.Find("db")!.Props["listenPorts"] = "22,1433";
        b.Link(LinkKind.Traffic, "bas", "db", "port=22");
        var (after, advice, _) = Advise(b.Arch);
        Assert.DoesNotContain(advice.Notes, n => n.Contains("no podrá entrar", StringComparison.Ordinal));
        Assert.Equal(TraceOutcome.Allowed, Reach(after, "bas", "db", 22));
    }

    public static TheoryData<string, string[], string[]> Needs =>
        new()
        {
            { "applicationGateway", ["sku=WAF_v2"], ["Tcp GatewayManager s-datos 65200-65535"] },
            { "bastion", ["sku=Standard"], ["Tcp Internet s-datos 443", "Tcp GatewayManager s-datos 443", "* VirtualNetwork s-datos 8080,5701"] },
            { "apim", ["sku=Premium"], ["Tcp ApiManagement s-datos 3443"] },
            { "containerApps", [], ["Tcp s-datos s-datos *"] },
            { "postgres", ["sku=GeneralPurpose"], ["Tcp s-datos s-datos 5432"] },
            { "aks", ["networkPlugin=cni"], ["* s-datos s-datos *"] },
            { "sqlManagedInstance", [], [] },
            { "vmss", [], [] },
        };

    [Theory]
    [MemberData(nameof(Needs))]
    public void Antes_de_cerrar_conserva_lo_que_el_servicio_necesita(string service, string[] props, string[] expected)
    {
        var (_, _, rules) = Advise(Net().Node("x", service, "s-datos", "x", props).Arch);
        Assert.Contains("4096 Deny Inbound * * * *", rules);
        Assert.Contains(rules, r => r.EndsWith("Allow Inbound * AzureLoadBalancer * *", StringComparison.Ordinal));
        foreach (var e in expected)
            Assert.Contains(rules, r => r.EndsWith("Allow Inbound " + e, StringComparison.Ordinal));
        Assert.Equal(expected.Length + 2, rules.Count);
    }

    [Theory]
    [InlineData("mysql", "sku=GeneralPurpose", "no se conoce")]
    [InlineData("netAppFiles", "", "no se conoce")]
    [InlineData("aks", "networkPlugin=cni-overlay", "rango de sus pods")]
    [InlineData("aks", "", "plugin de red")]
    [InlineData("apim", "sku=PremiumV2", "no se conoce")]
    [InlineData("vm", "ipForwarding=true", "otras redes")]
    [InlineData("", "", "vacía")]
    public void Lo_que_no_se_conoce_no_se_cierra(string service, string prop, string why)
    {
        var b = Net();
        if (service.Length > 0)
            b.Node("x", service, "s-datos", "x", [.. new[] { prop }.Where(p => p.Length > 0)]);
        var advice = RuleAdvisor.For(b.Arch, "nsg");
        Assert.Contains(advice.Notes, n => n.Contains("No se cierra", StringComparison.Ordinal) && n.Contains(why, StringComparison.Ordinal));
        Assert.DoesNotContain("Deny", advice.Proposal?.Set[0].Value ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void Todo_servicio_que_cabe_en_una_subnet_tiene_respuesta()
    {
        foreach (var s in ServiceCatalog.All.Where(s => s.CanInject || s.CanIntegrate))
        {
            var p = InboundNeeds.Of(new() { Id = "x", Service = s.Id }, s.CanIntegrate && !s.CanInject);
            Assert.All(p.Rules, r => Assert.True(RuleText.ValidPorts(r.Ports), s.Id));
            Assert.True(p.Unknown is null || p.Rules.Length == 0, s.Id);
        }
    }

    [Fact]
    public void Los_private_endpoints_no_necesitan_sondas()
    {
        var (_, _, rules) = Advise(Net().Node("pe", "privateEndpoint", "s-datos", "pe").Arch);
        Assert.Equal(["4096 Deny Inbound * * * *"], rules);
    }

    [Fact]
    public void Un_NSG_suelto_no_propone_nada()
    {
        var a = new ArchBuilder("t").Node("nsg", "nsg").Arch;
        var advice = RuleAdvisor.For(a, "nsg");
        Assert.Null(advice.Proposal);
        Assert.Contains("no está asociado", advice.Notes[0], StringComparison.Ordinal);
        Assert.Empty(RuleAdvisor.For(a, "no-existe").Notes);
    }

    [Fact]
    public void En_las_plantillas_todo_lo_que_funcionaba_sigue_funcionando()
    {
        foreach (var t in Templates.All)
        {
            var a = t.Create();
            var after = a;
            foreach (var g in a.Nodes.Where(RuleAdvisor.Guards))
            {
                if (RuleAdvisor.For(after, g.Id).Proposal is { } p)
                    after = Apply(after, p);
                Assert.Null(RuleAdvisor.For(after, g.Id).Proposal);
            }
            var (was, now) = (new TraceEngine(a), new TraceEngine(after));
            foreach (var l in a.Links.Where(l => l.Kind == LinkKind.Traffic))
            {
                var r = new TraceRequest(l.From, l.To, l.Get("protocol") ?? "Tcp", was.PortOf(l, 443), false);
                if (was.Trace(r).Outcome == TraceOutcome.Allowed)
                    Assert.True(now.Trace(r).Outcome == TraceOutcome.Allowed, $"{t.Name}: {l.From} -> {l.To}");
            }
        }
    }

    [Fact]
    public void Lo_generado_se_exporta_sin_nombres_del_diagrama()
    {
        var a = WithDb().Arch;
        a.Meta.PrimaryRegion = "spaincentral";
        var (after, _, _) = Advise(a);
        foreach (var format in Enum.GetValues<IacFormat>())
        {
            var text = string.Join('\n', IacExporter.Export(after, new(format)).Files.Select(f => f.Content));
            Assert.Contains("10.0.1.0/24", text, StringComparison.Ordinal);
            Assert.DoesNotContain("'s-web'", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"s-web\"", text, StringComparison.Ordinal);
        }
    }

    // ---- firewall
    private static Architecture Hub(string rules)
    {
        var b = new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16", "region=spaincentral")
            .Node("s-fw", "subnet", "v", "AzureFirewallSubnet", "prefix=10.0.0.0/26")
            .Node("s-web", "subnet", "v", "snet-web", "prefix=10.0.1.0/24", "defaultOutboundAccess=disabled")
            .Node("web", "vm", "s-web", "web")
            .Node("fw", "azureFirewall", "s-fw", "fw", [.. new[] { "ip=10.0.0.4", "rules=" + rules }.Take(rules.Length > 0 ? 2 : 1)])
            .Node("rt", "routeTable", null, "rt", "routes=0.0.0.0/0 VirtualAppliance 10.0.0.4")
            .Node("api", "externalApi", null, "Pagos", "fqdn=api.pagos.example")
            .Link(LinkKind.Association, "rt", "s-web")
            .Link(LinkKind.Traffic, "web", "api", "port=443");
        return b.Arch;
    }

    [Theory]
    [InlineData("")]
    [InlineData("Allow Tcp 10.0.1.0/24 10.9.0.0/16 443")]
    public void El_firewall_permite_por_nombre_y_no_cierra(string rules)
    {
        var a = Hub(rules);
        var (after, _, text) = Advise(a, "fw");
        Assert.Contains("Allow Https s-web api.pagos.example 443", text);
        Assert.DoesNotContain(text, r => r.Contains("Deny", StringComparison.Ordinal));
        Assert.Equal(TraceOutcome.Allowed, Reach(after, "web", "api", 443));
        Assert.Null(RuleAdvisor.For(after, "fw").Proposal);
    }

    [Fact]
    public void Un_firewall_por_el_que_no_pasa_nada_lo_explica()
    {
        var a = Hub("");
        a.Links.RemoveAll(l => l.Kind == LinkKind.Association);
        var advice = RuleAdvisor.For(a, "fw");
        Assert.Null(advice.Proposal);
        Assert.Contains("tabla de rutas", advice.Notes[0], StringComparison.Ordinal);
    }

    // ---- desde la traza
    [Theory]
    [InlineData("4000 Deny Inbound * * * *", false)]
    [InlineData("100 Deny Inbound Tcp 10.0.1.0/24 * 1433\n200 Allow Inbound Tcp * * 22", true)]
    public void Permitir_este_trafico_lo_deja_pasar(string rules, bool jumps)
    {
        var a = WithDb(rules).Arch;
        var request = new TraceRequest("web", "db", "Tcp", 1433, false);
        var stop = new TraceEngine(a).Trace(request).Hops.Single(h => h.Status == HopStatus.Fail);
        var p = RuleAdvisor.Allow(a, request, stop)!;
        Assert.Equal(jumps, p.Assumptions.Count > 0);
        var after = Apply(a, p);
        Assert.Equal(TraceOutcome.Allowed, new TraceEngine(after).Trace(request).Outcome);
        Assert.Equal(TraceOutcome.Blocked, Reach(after, "web", "db", 3389));
    }

    [Fact]
    public void Solo_se_ofrece_en_lo_que_corta_un_filtro()
    {
        var hops = new TraceEngine(WithDb().Arch).Trace(new("web", "db", "Tcp", 1433, false)).Hops;
        Assert.All(hops, h => Assert.Null(h.Needs));
        Assert.Null(RuleAdvisor.Allow(WithDb().Arch, new("web", "db"), hops[0]));
    }
}
