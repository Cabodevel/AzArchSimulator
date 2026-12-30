using ArchSimulator.Core.Availability;
using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;
using static ArchSimulator.Core.Model.LinkKind;

namespace ArchSimulator.Tests;

public class AvailabilityTests
{
    private static Architecture Web(Action<Architecture>? change = null)
    {
        var a = Templates.All.First(t => t.Id == "web-paas").Create();
        change?.Invoke(a);
        return a;
    }

    private static Sla Sla(string service, params string[] props)
    {
        var b = new ArchBuilder("t").Node("n", service, null, "n", props);
        return SlaCatalog.Of(new ArchIndex(b.Arch), b.Arch.Nodes[0]);
    }

    /// <summary>Dos regiones detrás de Front Door.</summary>
    private static Architecture TwoRegions() =>
        new ArchBuilder("t")
            .Node("u", "internet")
            .Node("afd", "frontDoor", null, "afd", "sku=Premium")
            .Node("one", "appService", null, "one", "sku=P1v4", "region=spaincentral", "publicNetworkAccess=enabled", "zoneRedundant=false")
            .Node("two", "appService", null, "two", "sku=P1v4", "region=swedencentral", "publicNetworkAccess=enabled", "zoneRedundant=false")
            .Link(Traffic, "u", "afd", "port=443", "encrypted=true", "auth=anonymous")
            .Link(Traffic, "afd", "one", "port=443", "encrypted=true", "auth=anonymous")
            .Link(Traffic, "afd", "two", "port=443", "encrypted=true", "auth=anonymous")
            .Arch;

    // Ejemplos de learn.microsoft.com: Cloud Adoption Framework («Manage reliability») y Well-Architected («Example»).
    [Theory]
    [InlineData(99.84, 99.99, 99.95, 99.9)]
    [InlineData(99.72, 99.98, 99.95, 99.8, 99.99)]
    public void Da_lo_mismo_que_los_ejemplos_de_Microsoft(double expected, params double[] parts) =>
        Assert.Equal(expected, AvailabilityReport.Composite(parts), 2);

    [Theory]
    [InlineData(99.9, "99,9 %", "43,2 minutos al mes")]
    [InlineData(99, "99 %", "7,2 horas al mes")]
    [InlineData(99.999, "99,999 %", "25,9 segundos al mes")]
    [InlineData(99.9996, "99,999 %", "10,4 segundos al mes")]
    public void Escribe_el_porcentaje_sin_redondear_hacia_arriba(double p, string text, string down) =>
        Assert.Equal((text, down), (AvailabilityReport.Percent(p), AvailabilityReport.Downtime(p)));

    [Theory]
    [InlineData(99.99, "appService", "sku=P1v4", "zoneRedundant=true")]
    [InlineData(99.95, "appService", "sku=P1v4", "zoneRedundant=false")]
    [InlineData(null, "appService", "sku=P1v4")]
    [InlineData(null, "appService", "sku=F1", "zoneRedundant=false")]
    [InlineData(99.995, "sqlDatabase", "zoneRedundant=true")]
    [InlineData(null, "vm", "instances=1", "zones=1")]
    [InlineData(99.99, "vm", "instances=2", "zones=2")]
    [InlineData(null, "aiSearch", "instances=1")]
    [InlineData(null, "apim", "sku=Developer")]
    [InlineData(null, "apim", "sku=PremiumV2")]
    [InlineData(99.9, "serviceBus", "sku=Standard", "zoneRedundant=false")]
    [InlineData(null, "nsg")]
    public void El_SLA_depende_de_lo_declarado(double? expected, string service, params string[] props)
    {
        var sla = Sla(service, props);
        Assert.Equal(expected, sla.Percent);
        Assert.True(expected is not null || sla.Note.Length > 0);
    }

    [Fact]
    public void Cada_flujo_cuenta_los_servicios_de_su_traza()
    {
        var r = AvailabilityReport.Of(Web());
        Assert.Equal(["Usuarios → kv-web", "Usuarios → sql-web"], r.Flows.Select(f => f.Name).Order());
        var sql = r.Flows.Single(f => f.Name.EndsWith("sql-web", StringComparison.Ordinal));
        Assert.Null(sql.Problem);
        Assert.Contains(sql.Parts, p => p.Node.Id == "pe-sql");
        Assert.DoesNotContain(sql.Parts, p => p.Node.Id == "kv" || p.Node.Service == "internet");
        Assert.Equal(AvailabilityReport.Composite(sql.Parts.Select(p => p.Sla.Percent!.Value)), sql.Ceiling);
        Assert.InRange(sql.Ceiling!.Value, 99.9, 99.99);
    }

    [Fact]
    public void Sin_un_dato_no_hay_cifra()
    {
        var r = AvailabilityReport.Of(Web(a => a.Find("app")!.Props.Remove("zoneRedundant")));
        Assert.All(r.Flows, f => Assert.Null(f.Ceiling));
        Assert.Equal("zoneRedundant", Assert.Single(r.Flows[0].Unknown).Sla.Missing);
    }

    [Fact]
    public void Un_flujo_que_no_llega_no_tiene_disponibilidad()
    {
        var r = AvailabilityReport.Of(Web(a => a.Remove("dns-sql")));
        var broken = Assert.Single(r.Flows, f => f.Problem is not null);
        Assert.EndsWith("sql-web", broken.Name, StringComparison.Ordinal);
        Assert.Null(broken.Ceiling);
    }

    [Fact]
    public void Un_ciclo_o_muchos_caminos_no_lo_bloquean()
    {
        var b = new ArchBuilder("t");
        for (var i = 0; i < 12; i++)
            b.Node($"n{i}", "appService");
        foreach (var (i, j) in Enumerable.Range(0, 144).Select(x => (x / 12, x % 12)).Where(x => x.Item1 != x.Item2))
            b.Link(Traffic, $"n{i}", $"n{j}");
        var r = AvailabilityReport.Of(b.Arch);
        Assert.Equal((AvailabilityReport.MaxFlows, true), (r.Flows.Count, r.Truncated));
    }

    [Fact]
    public void La_caida_de_una_zona_depende_de_la_redundancia_declarada()
    {
        Assert.All(OutageReport.Simulate(Web(), new(OutageKind.Zone)).Flows, f => Assert.Equal(Effect.Up, f.Effect));

        var one = OutageReport.Simulate(Web(a => a.Find("sql")!.Props["zoneRedundant"] = "false"), new(OutageKind.Zone));
        var down = Assert.Single(one.Flows, f => f.Effect == Effect.Down);
        Assert.Equal("sql", Assert.Single(down.Causes).Node.Id);

        var unknown = OutageReport.Simulate(Web(a => a.Find("sql")!.Props.Remove("zoneRedundant")), new(OutageKind.Zone));
        Assert.Equal("zoneRedundant", Assert.Single(unknown.Flows, f => f.Effect == Effect.Unknown).Causes[0].Missing);
    }

    [Fact]
    public void Si_cae_un_servicio_solo_se_corta_lo_que_pasa_por_el()
    {
        var r = OutageReport.Simulate(Web(), new(OutageKind.Service, "kv"));
        Assert.Equal("Usuarios → kv-web", Assert.Single(r.Flows, f => f.Effect == Effect.Down).Flow.Name);
        Assert.All(OutageReport.Simulate(Web(), new(OutageKind.Service, "afd")).Flows, f => Assert.Equal(Effect.Down, f.Effect));
    }

    [Fact]
    public void Otra_region_detras_de_un_proxy_mantiene_el_servicio()
    {
        var a = TwoRegions();
        Assert.Equal(["spaincentral", "swedencentral"], OutageReport.Regions(a));
        var r = OutageReport.Simulate(a, new(OutageKind.Region, "spaincentral"));
        Assert.All(r.Flows, f => Assert.Equal(Effect.Up, f.Effect));
        Assert.Equal("u → two", Assert.Single(r.Flows, f => f.Instead is not null).Instead!.Name);
        Assert.Equal(Effect.Down, r.Nodes["one"].Effect);
        // Si caen los dos a la vez, no queda ninguno.
        Assert.All(OutageReport.Simulate(a, new(OutageKind.Zone)).Flows, f => Assert.Equal(Effect.Down, f.Effect));
    }

    [Fact]
    public void Dos_bases_de_datos_de_una_aplicacion_no_se_sustituyen()
    {
        var a = TwoRegions();
        a.Find("afd")!.Service = "appService";
        a.Find("afd")!.Props.Clear();
        a.Find("afd")!.Props["publicNetworkAccess"] = "enabled";
        var r = OutageReport.Simulate(a, new(OutageKind.Service, "one"));
        Assert.NotEmpty(r.Flows);
        Assert.Contains(r.Flows, f => f.Effect == Effect.Down);
    }

    [Fact]
    public void El_objetivo_se_guarda_y_un_valor_imposible_se_descarta()
    {
        var a = Web(x => x.Meta.TargetSlo = 99.95);
        Assert.Equal(99.95, a.Clone().Meta.TargetSlo);
        a.Meta.TargetSlo = 500;
        Assert.Null(a.Clone().Meta.TargetSlo);
        Assert.DoesNotContain("targetSlo", ArchJson.Serialize(Web()), StringComparison.Ordinal);
    }

    [Fact]
    public void La_simulacion_sigue_los_cambios_del_diseno()
    {
        var s = new EditorState();
        s.Open(Web());
        s.SimulateOutage(new(OutageKind.Zone));
        Assert.DoesNotContain(s.Outage!.Flows, f => f.Effect == Effect.Down);
        s.SetProp("sql", "zoneRedundant", "false");
        Assert.Contains(s.Outage!.Flows, f => f.Effect == Effect.Down);
        s.SimulateOutage(new(OutageKind.Service, "sql"));
        s.Select("sql");
        s.DeleteSelected();
        Assert.Null(s.Outage);
        s.SimulateOutage(new(OutageKind.Zone));
        s.Open(new());
        Assert.Null(s.Outage);
    }

    [Fact]
    public void Una_replica_en_otra_region_exige_conmutar()
    {
        var r = OutageReport.Simulate(Web(), new(OutageKind.Region, "spaincentral"));
        Assert.Equal((Effect.Failover, Effect.Down, Effect.Up), (r.Nodes["sql"].Effect, r.Nodes["app"].Effect, r.Nodes["afd"].Effect));
        Assert.All(r.Flows, f => Assert.Equal(Effect.Down, f.Effect));
        // Las zonas DNS privadas son globales; Log Analytics no.
        Assert.Equal((Effect.Up, Effect.Unknown, Effect.Down), (r.Nodes["dns-sql"].Effect, r.Nodes["kv"].Effect, r.Nodes["logs"].Effect));
    }
}
