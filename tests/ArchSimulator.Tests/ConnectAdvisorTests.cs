using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Trace;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class ConnectAdvisorTests
{
    /// <summary>Una VNet con un cliente y un private endpoint aún sin conectar, y varios servicios fuera.</summary>
    private static ArchBuilder Net(params string[] vnet) =>
        new ArchBuilder("t")
            .Node("v", "vnet", null, "vnet-app", ["addressSpace=10.0.0.0/16", "region=spaincentral", .. vnet])
            .Node("s-pe", "subnet", "v", "snet-pe", "prefix=10.0.1.0/24")
            .Node("s-vm", "subnet", "v", "snet-vm", "prefix=10.0.2.0/24")
            .Node("vm", "vm", "s-vm", "vm")
            .Node("pe", "privateEndpoint", "s-pe", "pe-1")
            .Node("app", "appService", null, "app-web", "sku=P1V3", "region=spaincentral")
            .Node("sql", "sqlDatabase", null, "sql-web")
            .Node("kv", "keyVault", null, "kv-web")
            .Node("st", "storage", null, "st-web");

    private static EditorState Open(ArchBuilder b)
    {
        AutoLayout.Arrange(b.Arch);
        var st = new EditorState();
        st.Open(b.Arch);
        return st;
    }

    private static List<Node> Zones(EditorState st) => [.. st.Arch.Nodes.Where(n => n.Service == "privateDnsZone")];

    private static void Works(EditorState st, string to, int port)
    {
        var t = new TraceEngine(st.Arch).Trace(new("vm", to, "Tcp", port, false));
        Assert.True(t.Outcome == TraceOutcome.Allowed, string.Join(" | ", t.Hops.Select(h => $"{h.Stage}: {h.Status} {h.Detail}")));
        Assert.Contains(t.Hops, h => h.Detail.Contains("pe-1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("app", 443, "privatelink.azurewebsites.net", false)]
    [InlineData("app", 443, "privatelink.azurewebsites.net", true)]
    [InlineData("sql", 1433, "privatelink.database.windows.net", false)]
    [InlineData("sql", 1433, "privatelink.database.windows.net", true)]
    [InlineData("kv", 443, "privatelink.vaultcore.azure.net", true)]
    public void Conectar_un_endpoint_en_cualquier_sentido_crea_su_DNS(string service, int port, string zone, bool backwards)
    {
        var st = Open(Net());
        var before = ArchJson.Serialize(st.Arch);
        if (backwards)
            st.Connect(service, "pe", LinkKind.PrivateEndpoint);
        else
            st.Connect("pe", service, LinkKind.PrivateEndpoint);

        var link = Assert.Single(st.Arch.Links, l => l.Kind == LinkKind.PrivateEndpoint);
        Assert.Equal(("pe", service), (link.From, link.To));
        Assert.Equal(zone, Assert.Single(Zones(st)).Get("zoneName"));
        Assert.Contains(zone, st.Notice, StringComparison.Ordinal);
        Assert.Contains("vnet-app", st.Notice, StringComparison.Ordinal);
        Works(st, service, port);

        st.Undo();
        Assert.Equal(before, ArchJson.Serialize(st.Arch));
        Assert.Equal("", st.Notice);
    }

    [Fact]
    public void Reutiliza_la_zona_que_ya_hay()
    {
        var st = Open(Net().Node("z", "privateDnsZone", null, "zona", "zoneName=privatelink.database.windows.net"));
        st.Connect("pe", "sql", LinkKind.PrivateEndpoint);
        Assert.Equal("z", Assert.Single(Zones(st)).Id);
        Works(st, "sql", 1433);
    }

    [Fact]
    public void Con_DNS_propio_enlaza_la_VNet_del_servidor()
    {
        var b = Net("dnsServers=10.9.0.4")
            .Node("hub", "vnet", null, "vnet-hub", "addressSpace=10.9.0.0/16", "region=spaincentral")
            .Node("s-dns", "subnet", "hub", "snet-dns", "prefix=10.9.0.0/24")
            .Node("dns", "vm", "s-dns", "dns", "ip=10.9.0.4");
        var st = Open(b);
        st.Connect("pe", "sql", LinkKind.PrivateEndpoint);
        var zone = Assert.Single(Zones(st));
        Assert.Contains(st.Arch.Links, l => l.From == zone.Id && l.To == "hub");
        Assert.DoesNotContain(st.Arch.Links, l => l.From == zone.Id && l.To == "v");
    }

    [Fact]
    public void Storage_espera_a_que_se_elija_el_subrecurso()
    {
        var st = Open(Net());
        st.Connect("pe", "st", LinkKind.PrivateEndpoint);
        Assert.Empty(Zones(st));
        Assert.Contains(ConnectAdvisor.Hints(st.Arch, "pe"), h => h.Text.Contains("subrecurso", StringComparison.Ordinal));
        st.SetProp("pe", "groupId", "file");
        Assert.Equal("privatelink.file.core.windows.net", Assert.Single(Zones(st)).Get("zoneName"));
        Assert.Empty(ConnectAdvisor.Hints(st.Arch, "pe"));
    }

    [Fact]
    public void El_endpoint_fuera_de_la_subnet_se_completa_al_meterlo()
    {
        var b = Net();
        b.Arch.Find("pe")!.Parent = null;
        var st = Open(b);
        st.Connect("app", "pe", LinkKind.PrivateEndpoint);
        var zone = Assert.Single(Zones(st));
        Assert.DoesNotContain(st.Arch.Links, l => l.From == zone.Id && l.To == "v");
        Assert.Contains(ConnectAdvisor.Hints(st.Arch, "pe"), h => h.Text.Contains("subnet", StringComparison.Ordinal));

        st.Snapshot();
        st.Arch.Find("pe")!.Parent = "s-pe";
        st.FinishMove(["pe"]);
        Assert.Equal(zone.Id, Assert.Single(Zones(st)).Id);
        Works(st, "app", 443);
    }

    [Fact]
    public void Sin_region_no_inventa_la_zona()
    {
        var b = new ArchBuilder("t").Node("pe", "privateEndpoint", null, "pe-1").Node("adx", "dataExplorer", null, "adx");
        if (Core.Catalog.ServiceCatalog.Find("dataExplorer") is null)
            b.Arch.Find("adx")!.Service = Core
                .Catalog.ServiceCatalog.All.First(s => s.PrivateDnsZones.Any(z => z.Contains("kusto", StringComparison.Ordinal)))
                .Id;
        b.Arch.Meta.PrimaryRegion = null;
        var st = Open(b);
        st.Connect("pe", "adx", LinkKind.PrivateEndpoint);
        Assert.Empty(Zones(st));
        Assert.Equal("", st.Notice);
    }

    [Fact]
    public void Lo_nuevo_no_tapa_nada_ni_mueve_nada()
    {
        var st = Open(Net());
        var before = st.Arch.Nodes.ToDictionary(n => n.Id, n => (n.X, n.Y));
        st.Connect("pe", "sql", LinkKind.PrivateEndpoint);
        var z = Assert.Single(Zones(st));
        Assert.All(before, b => Assert.Equal(b.Value, (st.Arch.Find(b.Key)!.X, st.Arch.Find(b.Key)!.Y)));
        Assert.DoesNotContain(st.Arch.Nodes, n => n != z && z.X < n.X + n.W && n.X < z.X + z.W && z.Y < n.Y + n.H && n.Y < z.Y + z.H);
    }

    [Fact]
    public void Integrar_en_una_subnet_vacia_la_delega_y_en_otra_no()
    {
        var st = Open(Net().Node("s-app", "subnet", "v", "snet-app", "prefix=10.0.3.0/24"));
        st.Connect("s-app", "app", LinkKind.VnetIntegration);
        Assert.Equal(("app", "s-app"), (st.Arch.Links[^1].From, st.Arch.Links[^1].To));
        Assert.Equal("Microsoft.Web/serverFarms", st.Arch.Find("s-app")!.Get("delegation"));

        st.Undo();
        st.Connect("app", "s-vm", LinkKind.VnetIntegration);
        Assert.Null(st.Arch.Find("s-vm")!.Get("delegation"));
    }

    [Fact]
    public void Una_VNet_y_una_subnet_nuevas_nacen_con_rango_libre()
    {
        var st = new EditorState();
        var v1 = st.Place("vnet", 400, 300, null).Id;
        var v2 = st.Place("vnet", 1400, 300, null).Id;
        var s1 = st.Place("subnet", 400, 300, v1).Id;
        var s2 = st.Place("subnet", 400, 300, v1).Id;
        Assert.Equal("10.0.0.0/16", st.Arch.Find(v1)!.Get("addressSpace"));
        Assert.Equal("10.1.0.0/16", st.Arch.Find(v2)!.Get("addressSpace"));
        Assert.Equal(["10.0.0.0/24", "10.0.1.0/24"], new[] { s1, s2 }.Select(s => st.Arch.Find(s)!.Get("prefix")));
    }

    [Fact]
    public void Una_subnet_suelta_recibe_rango_al_entrar_y_no_cambia_el_suyo()
    {
        var st = Open(Net().Node("suelta", "subnet", null, "suelta").Node("mia", "subnet", null, "mia", "prefix=10.0.77.0/24"));
        foreach (var id in new[] { "suelta", "mia" })
            st.Arch.Find(id)!.Parent = "v";
        st.FinishMove(["suelta", "mia"]);
        Assert.True(Cidr.TryParse(st.Arch.Find("suelta")!.Get("prefix"), out _));
        Assert.Equal("10.0.77.0/24", st.Arch.Find("mia")!.Get("prefix"));
    }

    [Theory]
    [InlineData("app", "pe", LinkKind.PrivateEndpoint, LinkKind.Traffic)]
    [InlineData("vm", "pe", LinkKind.Traffic)]
    [InlineData("pe", "st", LinkKind.PrivateEndpoint)]
    [InlineData("s-pe", "app", LinkKind.VnetIntegration)]
    [InlineData("s-pe", "nsg", LinkKind.Association)]
    [InlineData("nsg", "s-pe", LinkKind.Association)]
    [InlineData("vm", "nsg")]
    public void Ofrece_solo_lo_que_tiene_sentido(string from, string to, params LinkKind[] kinds)
    {
        var a = Net().Node("nsg", "nsg", null, "nsg").Arch;
        Assert.Equal(kinds, LinkRules.Suggest(a.Find(from)!, a.Find(to)!));
    }

    [Fact]
    public void La_pista_de_una_llamada_publica_propone_hacerla_privada()
    {
        var a = Net().Link(LinkKind.Traffic, "vm", "sql", "port=1433").Arch;
        var hint = Assert.Single(ConnectAdvisor.Hints(a, a.Links[^1].Id));
        Assert.Contains("dirección pública", hint.Text, StringComparison.Ordinal);
        var after = ProposalApplier.Apply(a, hint.Proposal!);
        Assert.Empty(after.Errors);
        Assert.Empty(ConnectAdvisor.Hints(after.Result, a.Links[^1].Id));
    }

    [Fact]
    public void Las_pistas_llevan_paso_a_paso_hasta_una_llamada_privada()
    {
        var a = new ArchBuilder("t")
            .Node("v", "vnet", null, "v", "addressSpace=10.0.0.0/16", "region=spaincentral")
            .Node("web", "appService", null, "web", "sku=P1V3", "region=spaincentral")
            .Node("sql", "sqlDatabase", null, "sql", "region=spaincentral")
            .Link(LinkKind.Traffic, "web", "sql", "port=1433")
            .Arch;
        var link = a.Links[0].Id;
        var steps = 0;
        while (ConnectAdvisor.Hints(a, link) is [{ Proposal: { } p }, ..])
        {
            Assert.True(++steps < 5);
            a = ProposalApplier.Apply(a, p).Result;
        }
        Assert.Equal(2, steps);
        Assert.Empty(ConnectAdvisor.Hints(a, link));
        var t = new TraceEngine(a).Trace(new("web", "sql", "Tcp", 1433, false));
        Assert.Contains(t.Hops, h => h.Detail.Contains("pe-sql", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sku=P1V3")]
    [InlineData("os=linux")]
    public void No_cierra_el_acceso_publico_a_quien_no_tiene_camino_privado(string app)
    {
        var b = new ArchBuilder("t")
            .Node("v", "vnet", null, "v", "addressSpace=10.0.0.0/16", "region=spaincentral")
            .Node("web", "appService", null, "web", app)
            .Node("sql", "sqlDatabase", null, "sql")
            .Link(LinkKind.Traffic, "web", "sql");
        var before = new TraceEngine(b.Arch).Trace(new("web", "sql", "Tcp", 1433, false));
        var p = NetworkAdvisor.For(b.Arch, "sql")!.Proposal!;
        Assert.True(
            p.Set.All(x => x.Key != "publicNetworkAccess"),
            $"antes: {before.Outcome} {string.Join(" | ", before.Hops.Select(h => $"{h.Stage}: {h.Status} {h.Detail}"))}"
        );
    }

    [Fact]
    public void Tras_la_propuesta_vuelve_a_la_conexion()
    {
        var st = Open(Net().Link(LinkKind.Traffic, "vm", "sql", "port=1433"));
        var link = st.Arch.Links[^1].Id;
        var p = ConnectAdvisor.Hints(st.Arch, link)[0].Proposal!;
        st.ShowProposal(p, link);
        st.DiscardProposal();
        Assert.Equal(link, st.SelectedId);
        st.ShowProposal(p, link);
        st.AcceptProposal();
        Assert.Equal(link, st.SelectedId);
    }

    [Fact]
    public void Una_VNet_sin_rango_ofrece_uno()
    {
        var a = new ArchBuilder("t").Node("v", "vnet", null, "v").Arch;
        var hint = Assert.Single(ConnectAdvisor.Hints(a, "v"));
        Assert.Equal("10.0.0.0/16", ProposalApplier.Apply(a, hint.Proposal!).Result.Find("v")!.Get("addressSpace"));
        Assert.Null(a.Find("v")!.Get("addressSpace"));
    }

    [Fact]
    public void Las_pistas_funcionan_en_todos_los_elementos_de_las_plantillas()
    {
        foreach (var a in Templates.All.Select(t => t.Create()))
        foreach (var id in a.Nodes.Select(n => n.Id).Concat(a.Links.Select(l => l.Id)))
            Assert.All(ConnectAdvisor.Hints(a, id), h =>
            {
                Assert.NotEmpty(h.Text);
                if (h.Proposal is { } p)
                    Assert.Empty(ProposalApplier.Apply(a, p).Errors);
            });
    }
}
