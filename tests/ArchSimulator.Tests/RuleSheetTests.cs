using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Network;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Tests;

public class RuleSheetTests
{
    private const string Sample =
        "# web\n100 Allow Inbound Tcp Internet * 443\nesto no vale\n\n200 allow inbound tcp 10.0.0.0/8 * 22\n4000 Deny Inbound * * * *\n150 Deny Outbound * * Internet *";

    private static Architecture Net()
    {
        var a = new ArchBuilder("t")
            .Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16", "region=spaincentral")
            .Node("subnet-1", "subnet", "v", "snet web", "prefix=10.0.1.0/24")
            .Node("subnet-2", "subnet", "v", "snet-datos", "prefix=10.0.2.0/24")
            .Node("vm-1", "vm", "subnet-1", "web", "ip=10.0.1.10", "listenPorts=8080")
            .Node("vm-2", "vm", "subnet-1", "otra")
            .Node("privateendpoint-1", "privateEndpoint", "subnet-2", "pe-sql")
            .Node("sql", "sqlDatabase", null, "ventas")
            .Node("op", "onPremises", null, "Oficina", "cidr=192.168.0.0/16, 172.16.0.0/12")
            .Node("nsg", "nsg", null, "nsg-datos")
            .Node("afw", "azureFirewall", null, "afw")
            .Link(LinkKind.PrivateEndpoint, "privateendpoint-1", "sql")
            .Link(LinkKind.Association, "nsg", "subnet-2")
            .Arch;
        a.Meta.PrimaryRegion = "spaincentral";
        return a;
    }

    private static RuleNames Names(Architecture a) => new(new ArchIndex(a));

    private static RuleFields Allow(string from, string to, string ports, bool inbound = true) => new(true, "Tcp", from, to, ports, inbound);

    // ---- texto
    [Fact]
    public void Reescribir_una_regla_igual_no_cambia_ninguna_plantilla()
    {
        foreach (var n in Templates.All.SelectMany(t => t.Create().Nodes))
        foreach (var key in new[] { "rules", "routes" })
            if (n.Get(key) is { } text)
            {
                var kind =
                    key == "routes" ? RuleKind.Routes
                    : n.Service == "nsg" ? RuleKind.Nsg
                    : RuleKind.Firewall;
                var rows = RuleSheet.Read(kind, text);
                Assert.All(rows, r => Assert.True(r.Rule is not null || r.Route is not null, r.Text));
                foreach (var r in rows.Where(r => r.Rule is not null))
                    Assert.Equal(text, RuleSheet.Put(kind, text, r.Rule!, r.Line));
            }
    }

    [Fact]
    public void Lee_en_orden_y_conserva_lo_que_no_entiende()
    {
        var rows = RuleSheet.Read(RuleKind.Nsg, Sample);
        Assert.Equal([100, 150, 200, 4000, null], rows.Select(r => r.Rule?.Priority));
        Assert.Equal("esto no vale", rows[^1].Text);
        var after = RuleSheet.Put(RuleKind.Nsg, Sample, Allow("Internet", "*", "80"));
        Assert.StartsWith(Sample, after, StringComparison.Ordinal);
        Assert.EndsWith("\n300 Allow Inbound Tcp Internet * 80", after, StringComparison.Ordinal);
    }

    [Fact]
    public void Una_prioridad_repetida_se_ve_como_error_una_sola_vez()
    {
        var rows = RuleSheet.Read(RuleKind.Nsg, "100 Allow Inbound Tcp * * 443\n100 Allow Inbound Tcp * * 443");
        Assert.Equal([true, false], rows.Select(r => r.Rule is not null));
    }

    [Theory]
    [InlineData("", 100)]
    [InlineData("4096 Deny Inbound * * * *", 100)]
    [InlineData("100 Allow Inbound Tcp * * 1\n150 Deny Inbound * * * *", 125)]
    [InlineData("100 Allow Outbound Tcp * * 1", 100)]
    [InlineData("4096 Allow Inbound Tcp * * 1", 200)]
    [InlineData("100 Deny Inbound * * * *", 100)]
    [InlineData("4095 Allow Inbound Tcp * * 1\n4096 Deny Inbound * * * *", 200)]
    public void Una_regla_nueva_va_delante_de_la_que_cierra(string text, int priority)
    {
        var rows = RuleSheet.Read(RuleKind.Nsg, RuleSheet.Put(RuleKind.Nsg, text, Allow("*", "*", "2")));
        Assert.All(rows, r => Assert.NotNull(r.Rule));
        Assert.Equal(priority, rows.Single(r => r.Rule!.Ports == "2").Rule!.Priority);
        var inbound = rows.Where(r => r.Rule!.Inbound).ToList();
        Assert.True(!inbound.Any(r => r.Rule!.Closes) || inbound[^1].Rule!.Closes);
    }

    [Fact]
    public void Mover_intercambia_solo_dos_prioridades()
    {
        var moved = RuleSheet.Move(RuleKind.Nsg, Sample, 4, true)!;
        Assert.Contains("200 Allow Inbound Tcp Internet * 443", moved, StringComparison.Ordinal);
        Assert.Contains("100 Allow Inbound tcp 10.0.0.0/8 * 22", moved, StringComparison.Ordinal);
        Assert.Contains("150 Deny Outbound * * Internet *", moved, StringComparison.Ordinal);
        // La primera no sube, y una dirección no se mezcla con la otra.
        Assert.Equal(Sample, RuleSheet.Move(RuleKind.Nsg, Sample, 1, true));
        Assert.Equal(Sample, RuleSheet.Move(RuleKind.Nsg, Sample, 6, false));
    }

    [Fact]
    public void En_un_firewall_se_mueve_dentro_de_su_tipo_y_cambiar_de_direccion_no_repite_prioridad()
    {
        const string fw = "Allow Https * a.com 443\nAllow Tcp * 10.0.0.1 443\nDeny * * * *";
        var rows = RuleSheet.Read(RuleKind.Firewall, fw);
        Assert.Equal([1, 2, 0], rows.Select(r => r.Line));
        Assert.Equal(fw, RuleSheet.Move(RuleKind.Firewall, fw, 0, false));
        Assert.Equal(
            "Allow Https * a.com 443\nAllow Tcp * 10.0.0.1 443\nAllow Tcp * 10.0.0.2 22\nDeny * * * *",
            RuleSheet.Put(RuleKind.Firewall, fw, Allow("*", "10.0.0.2", "22"))
        );
        const string both = "100 Allow Inbound Tcp * * 1\n100 Allow Outbound Tcp * * 2";
        var turned = RuleSheet.Put(RuleKind.Nsg, both, RuleSheet.Read(RuleKind.Nsg, both)[0].Rule! with { Inbound = false }, 0);
        Assert.Empty(RuleText.Nsg(turned).Errors);
    }

    [Fact]
    public void Quitar_la_ultima_deja_la_propiedad_sin_declarar()
    {
        Assert.Null(RuleSheet.Remove("100 Allow Inbound Tcp * * 443\n", 0));
        Assert.Equal("# nota", RuleSheet.Remove("# nota\n100 Allow Inbound Tcp * * 443", 1));
    }

    // ---- nombres
    [Theory]
    [InlineData("snet web", "subnet-1")]
    [InlineData("SNET WEB", "subnet-1")]
    [InlineData("web, snet-datos", "vm-1,subnet-2")]
    [InlineData("Cualquiera", "*")]
    [InlineData("internet", "Internet")]
    [InlineData("10.0.0.0/8; 192.168.1.1", "10.0.0.0/8,192.168.1.1")]
    [InlineData("AzureFrontDoor.Backend", "AzureFrontDoor.Backend")]
    [InlineData("snet-dtos", null)]
    [InlineData("10.0.0.1/8", null)]
    [InlineData("www.contoso.com", "www.contoso.com")]
    [InlineData("a-b.contoso.com", null)]
    [InlineData("", null)]
    public void Entiende_lo_que_se_escribe_en_un_nsg(string text, string? expected) => Assert.Equal(expected, Names(Net()).Read(text, false));

    [Fact]
    public void Todo_lo_que_se_ofrece_se_guarda_y_se_vuelve_a_ver_igual()
    {
        var a = Net();
        // Dos nombres iguales y uno que coincide con una etiqueta tienen que poder distinguirse.
        a.Find("vm-2")!.Name = "web";
        a.Find("subnet-2")!.Name = "Internet";
        var names = Names(a);
        foreach (var kind in new[] { RuleKind.Nsg, RuleKind.Firewall })
        foreach (var destination in new[] { false, true })
        foreach (var label in names.Options(kind, destination).SelectMany(g => g.Values))
        {
            var token = names.Read(label, kind == RuleKind.Firewall);
            Assert.NotNull(token);
            Assert.DoesNotContain(' ', token);
            Assert.Equal(label, names.Show(token));
        }
    }

    [Theory]
    [InlineData("vm-1", "8080")]
    [InlineData("privateendpoint-1", "1433")]
    [InlineData("subnet-2", "1433")]
    [InlineData("Sql", "1433")]
    [InlineData("*", null)]
    [InlineData("10.0.0.0/8", null)]
    public void Propone_el_puerto_del_destino(string token, string? ports) => Assert.Equal(ports, Names(Net()).Listens(token)?.Ports);

    [Fact]
    public void Los_puertos_se_leen_por_su_nombre()
    {
        foreach (var label in PortNames.Labels)
            Assert.Equal(label, PortNames.Show(PortNames.Read(label)!.Value.Ports));
        Assert.Equal("443,8000-8010", PortNames.Read("443, 8000-8010")!.Value.Ports);
        Assert.Null(PortNames.Read("web"));
        Assert.Null(PortNames.Read(""));
        Assert.Null(PortNames.Read("90-80"));
    }

    [Theory]
    [InlineData("*", "*", "*", "No actúa nunca")]
    [InlineData("10.0.0.0/16", "*", "400-500", "No actúa nunca")]
    [InlineData("subnet-1", "*", "443", "No actúa nunca")]
    [InlineData("10.0.1.0/25", "*", "443", null)]
    [InlineData("VirtualNetwork", "*", "443", null)]
    [InlineData("subnet-1", "*", "80", null)]
    public void Avisa_de_una_regla_tapada_solo_si_es_seguro(string from, string to, string ports, string? expected)
    {
        var warning = Names(Net()).Warning(RuleKind.Nsg, Allow("vm-1,subnet-1", "subnet-2", "443"), [new(false, "*", from, to, ports)]);
        if (expected is null)
            Assert.Null(warning);
        else
            Assert.StartsWith(expected, warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Avisa_de_internet_y_de_lo_que_ya_no_existe()
    {
        var names = Names(Net());
        Assert.Equal("Deja entrar desde todo Internet.", names.Warning(RuleKind.Nsg, Allow("Internet", "*", "443"), []));
        Assert.Null(names.Warning(RuleKind.Nsg, Allow("Internet", "*", "443", false), []));
        Assert.Contains("subnet-9", names.Warning(RuleKind.Nsg, Allow("subnet-9", "*", "443"), []), StringComparison.Ordinal);
    }

    // ---- traza y exportación
    [Fact]
    public void La_traza_ensena_el_nombre_y_no_el_identificador()
    {
        var a = Net();
        a.Find("subnet-2")!.Props["privateEndpointPolicies"] = "nsg";
        a.Find("nsg")!.Props["rules"] = "100 Allow Inbound Tcp vm-1 subnet-2 1433\n200 Deny Inbound * * * *";
        var hops = new TraceEngine(new ArchIndex(a)).Trace(new("vm-1", "privateendpoint-1", "Tcp", 1433)).Hops;
        Assert.Contains(hops, h => h.Title == "nsg-datos: 100 Allow Inbound Tcp web snet-datos 1433" && h.Status == HopStatus.Pass);
    }

    [Theory]
    [InlineData(IacFormat.Bicep)]
    [InlineData(IacFormat.Terraform)]
    public void Al_exportar_los_nombres_del_diagrama_son_direcciones(IacFormat format)
    {
        var a = Net();
        a.Find("nsg")!.Props["rules"] =
            "100 Allow Inbound Tcp vm-1 subnet-2 1433\n110 Allow Inbound Tcp op snet-datos 1433\n120 Allow Inbound Tcp vm-2 * 1433\n130 Allow Inbound Tcp subnet-9 * 1434\n200 Allow Inbound Tcp Internet * 443";
        var r = IacExporter.Export(a, new(format));
        var code = string.Join("\n", r.Files.Where(f => f.Path != "PENDIENTE.md").Select(f => f.Content));
        Assert.Contains("10.0.1.10", code, StringComparison.Ordinal);
        Assert.Contains("192.168.0.0/16", code, StringComparison.Ordinal);
        Assert.Contains("172.16.0.0/12", code, StringComparison.Ordinal);
        foreach (var id in new[] { "\"vm-1\"", "'vm-1'", "\"subnet-", "'subnet-", "1434" })
            Assert.DoesNotContain(id, code, StringComparison.Ordinal);
        Assert.Contains(r.Notes, n => n.Text.Contains("subnet-9", StringComparison.Ordinal));
        Assert.Contains(r.Notes, n => n.Text.Contains("otra, que no tiene una IP declarada", StringComparison.Ordinal));
    }

    [Fact]
    public void Pegar_una_copia_cambia_a_lo_copiado() =>
        Assert.Equal(
            "# subnet-1\n100 Allow Inbound Tcp subnet-7,10.0.0.0/8 subnet-2 443",
            RuleNames.Rename("# subnet-1\n100 Allow Inbound Tcp subnet-1,10.0.0.0/8 subnet-2 443", new Dictionary<string, string> { ["subnet-1"] = "subnet-7" })
        );

    // ---- rutas
    [Fact]
    public void Las_rutas_se_eligen_y_se_leen_por_su_nombre()
    {
        var a = Net();
        a.Find("vm-1")!.Props["ipForwarding"] = "true";
        var r = new RouteNames(new ArchIndex(a));
        foreach (var target in r.Targets.SelectMany(g => g.Values))
            Assert.True(Cidr.TryParse(r.ReadTarget(target), out _), target);
        foreach (var hop in r.Hops.SelectMany(g => g.Values))
        {
            var read = r.ReadHop(hop);
            Assert.NotNull(read);
            Assert.Empty(RuleText.Routes(RuleSheet.PutRoute(null, "0.0.0.0/0", read.Value.Hop, read.Value.Ip)).Errors);
        }
        Assert.Equal(("VirtualAppliance", "10.0.1.10"), r.ReadHop("10.0.1.10"));
        Assert.Null(r.ReadTarget("ninguna parte"));
        Assert.Null(r.ReadHop("ninguna parte"));
    }
}
