using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Iac;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class RegionTests
{
    private static ArchBuilder Build() => new ArchBuilder("t").Meta("spaincentral", "medium", "internal", 8, 4);

    private static (string? Code, string? From) Of(ArchBuilder b, string id)
    {
        var ix = new ArchIndex(b.Arch);
        var r = ix.RegionOf(ix.Node(id)!);
        Assert.Equal(r?.Code, ix.Region(ix.Node(id)!));
        return (r?.Code, r?.From?.Id);
    }

    [Fact]
    public void Todo_lo_que_se_despliega_en_una_region_la_puede_declarar()
    {
        string[] inherit =
        [
            .. ServiceCatalog.Worldwide,
            "tenant",
            "managementGroup",
            "subscription",
            "subnet",
            "privateEndpoint",
            "internet",
            "onPremises",
            "externalApi",
            "pod",
            "containerApp",
            "foundryProject",
            "foundryModel",
            "agentService",
            "sentinel",
        ];
        Assert.Equal(inherit.Order(), ServiceCatalog.All.Where(s => s.Prop("region") is null).Select(s => s.Id).Order());
    }

    [Fact]
    public void Sin_nada_declarado_usa_la_de_la_arquitectura()
    {
        Assert.Equal(("spaincentral", null), Of(Build().Node("app", "appService", null, "app"), "app"));
        Assert.Equal((null, null), Of(new ArchBuilder("t").Node("app", "appService", null, "app"), "app"));
    }

    [Fact]
    public void Manda_lo_propio_y_despues_el_contenedor_mas_cercano()
    {
        var b = Build()
            .Node("reg", "region", null, "Europa", "region=westeurope")
            .Node("rg", "resourceGroup", "reg", "rg-ia", "region=Sweden Central")
            .Node("a", "aiSearch", "rg", "a")
            .Node("b", "aiSearch", "rg", "b", "region=francecentral")
            .Node("c", "aiSearch", "reg", "c");
        Assert.Equal(("swedencentral", "rg"), Of(b, "a"));
        Assert.Equal(("francecentral", "b"), Of(b, "b"));
        Assert.Equal(("westeurope", "reg"), Of(b, "c"));
    }

    [Fact]
    public void El_grupo_asignado_como_ambito_tambien_cuenta()
    {
        var b = Build().Node("rg", "resourceGroup", null, "rg-ia", "region=swedencentral").Node("a", "aiSearch", null, "a");
        b.Arch.Find("a")!.Scope = "rg";
        Assert.Equal(("swedencentral", "rg"), Of(b, "a"));
    }

    [Fact]
    public void Lo_que_esta_en_una_VNet_tiene_la_region_de_la_VNet_y_no_la_de_su_grupo()
    {
        var b = Build()
            .Node("rg", "resourceGroup", null, "rg-ia", "region=swedencentral")
            .Node("v", "vnet", null, "v")
            .Node("s", "subnet", "v", "s")
            .Node("vm", "vm", "s", "vm");
        b.Arch.Find("vm")!.Scope = "rg";
        Assert.Equal(("spaincentral", null), Of(b, "vm"));
        b.Arch.Find("v")!.Props["region"] = "westeurope";
        Assert.Equal(("westeurope", "v"), Of(b, "vm"));
    }

    [Fact]
    public void Un_modelo_y_un_agente_estan_donde_su_cuenta()
    {
        var b = Build().Node("f", "foundryAccount", null, "f", "region=swedencentral").Node("m", "foundryModel", "f", "m").Node("g", "agentService", "f", "g");
        Assert.Equal(("swedencentral", "f"), Of(b, "m"));
        Assert.Equal(("swedencentral", "f"), Of(b, "g"));
    }

    [Theory]
    [InlineData("Spain Central", "spaincentral")]
    [InlineData(" spaincentral ", "spaincentral")]
    [InlineData("East US 2", "eastus2")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void El_nombre_y_el_codigo_son_la_misma_region(string? text, string? code) => Assert.Equal(code, RegionCatalog.Code(text));

    [Fact]
    public void La_lista_de_regiones_esta_completa()
    {
        Assert.True(RegionCatalog.All.Count >= 59);
        Assert.All(RegionCatalog.All, r => Assert.Equal(r.Code, RegionCatalog.Code(r.Name)));
        Assert.Equal(("España", "eu"), (RegionCatalog.Find("spaincentral")!.Country, RegionCatalog.Find("spaincentral")!.Zone));
        // El Reino Unido no está en la zona de datos de la UE.
        Assert.Null(RegionCatalog.Find("uksouth")!.Zone);
    }

    [Fact]
    public void Se_ofrecen_primero_las_del_diseno_y_ninguna_se_repite()
    {
        var b = Build().Node("f", "foundryAccount", null, "f", "region=swedencentral");
        foreach (
            var (id, prop) in new[]
            {
                ("f", ServiceCatalog.Get("foundryAccount").Prop("region")!),
                (Guidance.Meta, Guidance.Field(b.Arch, Guidance.Meta, "primaryRegion")!),
            }
        )
        {
            var groups = Suggestions.For(b.Arch, id, prop);
            Assert.Equal(["spaincentral", "swedencentral"], groups[0].Values);
            var all = groups.SelectMany(g => g.Values).ToList();
            Assert.Equal(RegionCatalog.All.Count, all.Count);
            Assert.Equal(all.Distinct(), all);
            Assert.Equal("Sweden Central, Suecia", groups[0].Note("swedencentral"));
        }
    }

    [Fact]
    public void Dice_de_donde_viene_y_avisa_de_lo_raro()
    {
        var b = Build().Node("rg", "resourceGroup", null, "rg-ia", "region=swedencentral").Node("a", "aiSearch", "rg", "a").Node("x", "aiSearch", null, "x");
        string Note(string id) => Suggestions.RegionNote(b.Arch, id);
        Assert.Equal("Heredada de rg-ia: Sweden Central.", Note("a"));
        Assert.Equal("La de la arquitectura: Spain Central.", Note("x"));
        b.Arch.Find("x")!.Props["region"] = "marte";
        Assert.Contains("no está en la lista", Note("x"));
        b.Arch.Find("x")!.Props["region"] = "francesouth";
        Assert.Contains("acceso restringido", Note("x"));
        b.Arch.Find("x")!.Props.Remove("region");
        b.Arch.Meta.PrimaryRegion = null;
        Assert.Contains("Sin declarar", Note("x"));
    }

    [Theory]
    [InlineData(IacFormat.Bicep)]
    [InlineData(IacFormat.Terraform)]
    public void El_codigo_lleva_la_region_de_cada_grupo_y_recurso(IacFormat format)
    {
        var b = Build()
            .Node("rg", "resourceGroup", null, "rg-datos")
            .Node("rg2", "resourceGroup", null, "rg-ia", "region=Sweden Central")
            .Node("kv", "keyVault", "rg", "kv-uno")
            .Node("f", "aiSearch", "rg2", "srch-dos", "sku=S1")
            .Node("st", "storage", "rg2", "sttres", "region=francecentral");
        var r = IacExporter.Export(b.Arch, new(format));
        var code = string.Join('\n', r.Files.Select(f => f.Content));
        Assert.Contains("'swedencentral'".Replace('\'', format == IacFormat.Bicep ? '\'' : '"'), code);
        Assert.Contains("francecentral", code);
        Assert.DoesNotContain("sweden central", code, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(r.Notes, n => n.Text.Contains("Región", StringComparison.Ordinal));
    }

    [Fact]
    public void Las_plantillas_no_avisan_de_regiones_sin_generar()
    {
        foreach (var t in Templates.All)
        {
            var a = t.Create();
            foreach (var n in a.Nodes.Where(n => ServiceCatalog.Find(n.Service)?.Prop("region") is not null))
                n.Props["region"] = "spaincentral";
            Assert.DoesNotContain(IacExporter.Export(a, new(IacFormat.Bicep)).Notes, n => n.Text.Contains("sin generar: Región", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Elegir_por_nombre_guarda_el_codigo()
    {
        var st = new EditorState();
        st.Open(Build().Node("a", "aiSearch", null, "a").Arch, true);
        st.SetProp("a", "region", "Sweden Central");
        Assert.Equal("swedencentral", st.Arch.Find("a")!.Get("region"));
        st.SetProp("a", "region", "Mi región");
        Assert.Equal("Mi región", st.Arch.Find("a")!.Get("region"));
    }
}
