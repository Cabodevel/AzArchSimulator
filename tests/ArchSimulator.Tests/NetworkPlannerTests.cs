using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Tests;

public class NetworkPlannerTests
{
    /// <summary>Una web con SQL y Key Vault, sin nada de red.</summary>
    private static ArchBuilder Web() =>
        new ArchBuilder("t")
            .Meta("spaincentral", "medium", "internal", 8, 4)
            .Node("rg", "resourceGroup", null, "rg-web")
            .Node("net", "internet", null, "Usuarios")
            .Node("app", "appService", "rg", "app-web", "sku=P1V3")
            .Node("sql", "sqlDatabase", "rg", "sql-web")
            .Node("kv", "keyVault", "rg", "kv-web")
            .Link(LinkKind.Traffic, "net", "app", "port=443")
            .Link(LinkKind.Traffic, "app", "sql", "port=1433")
            .Link(LinkKind.Traffic, "app", "kv", "port=443");

    private static Architecture Apply(Architecture a, Proposal p)
    {
        var r = ProposalApplier.Apply(a, p);
        Assert.Empty(r.Errors);
        return r.Result;
    }

    private static Report Check(Architecture a) => new Evaluator().Evaluate(a, new(2026, 1, 1));

    private static List<string> Failures(Architecture a) =>
        [
            .. Check(a)
                .Findings.Where(f => f.Rule.Id.StartsWith("NET-", StringComparison.Ordinal) && f.Check.Status == RuleStatus.Fail)
                .Select(f => $"{f.Rule.Id} {f.Check.Message}"),
        ];

    private static TraceResult Trace(Architecture a, string from, string to, int port) => new TraceEngine(a).Trace(new(from, to, "Tcp", port, false));

    private static void Private(Architecture a, string from, string to, int port)
    {
        var t = Trace(a, from, to, port);
        Assert.True(t.Outcome == TraceOutcome.Allowed, string.Join(" | ", t.Hops.Select(h => $"{h.Stage}: {h.Status} {h.Detail}")));
        Assert.Contains(t.Hops, h => h.Stage == "DNS" && h.Title.Contains("privatelink", StringComparison.Ordinal));
        Assert.Equal("disabled", a.Find(to)!.Get("publicNetworkAccess"));
    }

    [Theory]
    [InlineData(false, NetworkExit.NatGateway)]
    [InlineData(false, NetworkExit.Firewall)]
    [InlineData(true, NetworkExit.NatGateway)]
    [InlineData(true, NetworkExit.Firewall)]
    public void De_no_tener_red_a_una_que_funciona(bool hub, NetworkExit exit)
    {
        var a = Web().Arch;
        var before = ArchJson.Serialize(a);
        var after = Apply(a, NetworkPlanner.Plan(a, NetworkPlanner.Recommended(a) with { Hub = hub, Exit = exit }));
        Assert.Equal(before, ArchJson.Serialize(a));
        Private(after, "app", "sql", 1433);
        Private(after, "app", "kv", 443);
        Assert.Null(after.Find("app")!.Get("publicNetworkAccess"));
        Assert.Equal(hub ? 2 : 1, after.Nodes.Count(n => n.Service == "vnet"));
        // Con una IP pública, la protección DDoS es una decisión de coste que no se toma sola.
        Assert.DoesNotContain(Failures(after), f => !f.StartsWith("NET-019", StringComparison.Ordinal) && !f.StartsWith("NET-017", StringComparison.Ordinal));
    }

    [Fact]
    public void Reutiliza_las_piezas_comunes()
    {
        var after = Apply(Web().Arch, NetworkPlanner.Plan(Web().Arch));
        var ix = new ArchIndex(after);
        Assert.Single(ix.Of("privateEndpoint").Select(ix.Subnet).Distinct());
        Assert.Single(ix.Of("natGateway"));
        Assert.Equal(2, ix.Of("privateDnsZone").Count());
        Assert.All(ix.Of("vnet"), v => Assert.Equal("rg", v.Parent));
    }

    [Theory]
    [InlineData(false, NetworkExit.NatGateway)]
    [InlineData(true, NetworkExit.Firewall)]
    [InlineData(false, NetworkExit.None)]
    public void Repetirlo_no_anade_nada(bool hub, NetworkExit exit)
    {
        var a = Mixed().Arch;
        var choices = NetworkPlanner.Recommended(a) with { Hub = hub, Exit = exit };
        var after = Apply(a, NetworkPlanner.Plan(a, choices));
        var again = NetworkPlanner.Plan(after, choices);
        Assert.True(again.IsEmpty, Tell(again));
    }

    private static string Tell(Proposal p) =>
        string.Join(
            " | ",
            [
                .. p.Add.Select(x => $"+{x.Service} {x.Name}"),
                .. p.Set.Select(x => $"{x.Id}.{x.Key}={x.Value}"),
                .. p.Connect.Select(x => $"{x.Kind} {x.From}>{x.To}"),
            ]
        );

    /// <summary>Máquinas, balanceador, entrada y administración, todo suelto.</summary>
    private static ArchBuilder Mixed() =>
        Web()
            .Node("gw", "applicationGateway", "rg", "agw", "sku=WAF_v2", "wafMode=prevention")
            .Node("lb", "loadBalancer", "rg", "lb")
            .Node("vm1", "vm", "rg", "vm1", "listenPorts=8080")
            .Node("bas", "bastion", "rg", "bas")
            .Node("aks", "aks", "rg", "aks")
            .Link(LinkKind.Traffic, "gw", "lb", "port=8080")
            .Link(LinkKind.Traffic, "lb", "vm1", "port=8080")
            .Link(LinkKind.Traffic, "vm1", "sql", "port=1433");

    [Fact]
    public void Coloca_lo_suelto_en_su_subnet()
    {
        var a = Mixed().Arch;
        var p = NetworkPlanner.Plan(a);
        var after = Apply(a, p);
        var ix = new ArchIndex(after);
        foreach (var id in new[] { "gw", "lb", "vm1", "bas", "aks" })
            Assert.NotNull(ix.Subnet(after.Find(id)!));
        Assert.Equal("AzureBastionSubnet", ix.Subnet(after.Find("bas")!)!.Name);
        Assert.Equal(26, ix.Prefix(ix.Subnet(after.Find("bas")!)!)!.Value.Prefix);
        Assert.Equal(ix.Subnet(after.Find("vm1")!), ix.Subnet(after.Find("lb")!));
        Private(after, "vm1", "sql", 1433);
        Private(after, "app", "sql", 1433);
        Assert.DoesNotContain(Failures(after), f =>
            f.StartsWith("NET-00", StringComparison.Ordinal) || f.StartsWith("NET-01", StringComparison.Ordinal) && f[6] is '0' or '2' or '5'
        );
    }

    [Fact]
    public void Lo_que_funcionaba_en_las_plantillas_sigue_funcionando()
    {
        foreach (var t in Templates.All)
        {
            var a = t.Create();
            var after = Apply(a, NetworkPlanner.Plan(a));
            var (now, then) = (new TraceEngine(a), new TraceEngine(after));
            foreach (var l in a.Links.Where(l => l.Kind == LinkKind.Traffic))
            {
                var r = new TraceRequest(l.From, l.To, l.Get("protocol") ?? "Tcp", now.PortOf(l, 443), false);
                if (now.Trace(r).Outcome == TraceOutcome.Allowed)
                    Assert.True(then.Trace(r).Outcome == TraceOutcome.Allowed, $"{t.Name}: {l.From} -> {l.To}");
            }
            Assert.True(
                Check(after).Verdict >= Check(a).Verdict,
                $"{t.Name}: {Check(a).Verdict} -> {Check(after).Verdict}. {string.Join(" | ", Failures(after))}"
            );
        }
    }

    [Fact]
    public void No_cambia_ningun_valor_declarado_ni_quita_nada()
    {
        foreach (var a in Templates.All.Select(t => t.Create()))
        {
            var p = NetworkPlanner.Plan(a);
            Assert.Empty(p.Remove);
            Assert.All(p.Set.Where(s => a.Find(s.Id) is not null), s => Assert.True(s.Key == "rules" || a.Find(s.Id)!.Get(s.Key) is null, $"{s.Id}.{s.Key}"));
        }
    }

    [Fact]
    public void Sin_plan_declarado_pregunta_en_vez_de_suponer()
    {
        var b = Web();
        b.Arch.Find("app")!.Props.Remove("sku");
        var p = NetworkPlanner.Plan(b.Arch);
        Assert.Contains(p.Questions, q => q.Contains("app-web", StringComparison.Ordinal) && q.Contains("plan", StringComparison.Ordinal));
        // Sin salida privada para la web, cerrar SQL la dejaría fuera.
        Assert.DoesNotContain(p.Set, s => s.Id == "sql" && s.Key == "publicNetworkAccess");
    }

    [Fact]
    public void Un_diseno_sin_nada_que_conectar_no_recibe_una_VNet()
    {
        var a = new ArchBuilder("t").Node("logs", "logAnalytics").Node("web", "staticWebApp").Arch;
        Assert.True(NetworkPlanner.Plan(a).IsEmpty, Tell(NetworkPlanner.Plan(a)));
        Assert.True(NetworkPlanner.Plan(new Architecture()).IsEmpty);
    }

    [Fact]
    public void Usa_el_rango_elegido_y_rechaza_los_que_no_valen()
    {
        var a = Web().Node("sede", "onPremises", null, "Sede", "cidr=10.0.0.0/12").Arch;
        var after = Apply(a, NetworkPlanner.Plan(a, NetworkPlanner.Recommended(a) with { Range = "10.50.0.0/16" }));
        Assert.Equal("10.50.0.0/16", after.Nodes.Single(n => n.Service == "vnet").Get("addressSpace"));
        Assert.Null(NetworkPlanner.RangeError(a, "10.50.0.0/16"));
        foreach (var bad in new[] { "hola", "10.0.0.0/16", "10.60.0.0/27", "8.8.0.0/16" })
            Assert.NotNull(NetworkPlanner.RangeError(a, bad));
        var automatic = Apply(a, NetworkPlanner.Plan(a)).Nodes.Single(n => n.Service == "vnet").Get("addressSpace");
        Assert.False(Cidr.P(automatic!).Overlaps(Cidr.P("10.0.0.0/12")));
    }

    [Fact]
    public void Con_150_elementos_tarda_poco()
    {
        var b = new ArchBuilder("t").Meta("spaincentral", "medium", "internal", 8, 4);
        for (var i = 0; i < 50; i++)
            b.Node($"app{i}", "appService", null, $"app{i}", "sku=P1V3")
                .Node($"sql{i}", "sqlDatabase", null, $"sql{i}")
                .Node($"kv{i}", "keyVault", null, $"kv{i}")
                .Link(LinkKind.Traffic, $"app{i}", $"sql{i}", "port=1433")
                .Link(LinkKind.Traffic, $"app{i}", $"kv{i}", "port=443");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var p = NetworkPlanner.Plan(b.Arch);
        Assert.True(p.Set.Count(s => s.Key == "publicNetworkAccess") == 100, string.Join(" | ", p.Questions.Take(3)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public void Pregunta_quien_entra_por_un_gateway_sin_conexiones()
    {
        var p = NetworkPlanner.Plan(Mixed().Arch);
        Assert.Contains(p.Questions, q => q.Contains("agw", StringComparison.Ordinal));
        Assert.DoesNotContain(NetworkPlanner.Plan(Mixed().Link(LinkKind.Traffic, "net", "gw", "port=443").Arch).Questions, q =>
            q.Contains("agw", StringComparison.Ordinal)
        );
    }
}
