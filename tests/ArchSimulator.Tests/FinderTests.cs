using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class FinderTests
{
    private static EditorState Web()
    {
        var s = new EditorState();
        s.Open(Templates.All.First(t => t.Id == "web-paas").Create());
        return s;
    }

    private static FinderItem Action(string label, string words = "") => new(FinderKind.Actions, label, "", () => Task.CompletedTask, words);

    [Theory]
    [InlineData("linea", "Líneas limpias")]
    [InlineData("CUADRÍCULA", "Mostrar la cuadrícula")]
    [InlineData("limp lin", "Líneas limpias")]
    [InlineData("bicep", "Exportar")]
    public void Ignora_tildes_mayusculas_y_orden(string q, string expected)
    {
        var found = Finder.Search([Action("Líneas limpias"), Action("Mostrar la cuadrícula"), Action("Exportar", "Bicep Terraform")], q);
        Assert.Equal(expected, Assert.Single(Assert.Single(found).Items).Label);
    }

    [Fact]
    public void Lo_mas_parecido_va_primero()
    {
        var s = Web();
        var found = Finder.Search(Finder.Items(s), "sql-web");
        Assert.Equal((FinderKind.Elements, "sql-web"), (found[0].Kind, found[0].Items[0].Label));
        Assert.Equal(FinderKind.Services, Finder.Search(Finder.Items(s), "key vault")[0].Kind);
    }

    [Fact]
    public void Encuentra_por_servicio_direccion_y_conexion()
    {
        var items = Finder.Items(Web());
        Assert.Contains(Finder.Search(items, "front door")[0].Items.Concat(Finder.Search(items, "front door")[^1].Items), i => i.Label == "afd-web");
        Assert.Equal("snet-endpoints", Finder.Search(items, "10.10.2.0")[0].Items[0].Label);
        Assert.Contains(Finder.Search(items, "app-web sql-web")[0].Items, i => i.Label == "app-web → sql-web");
    }

    [Fact]
    public void Dice_cuantos_resultados_no_caben()
    {
        var found = Assert.Single(Finder.Search(Enumerable.Range(0, 30).Select(i => Action($"a{i}")), "a"));
        Assert.Equal((Finder.PerGroup, 30 - Finder.PerGroup), (found.Items.Count, found.More));
        Assert.Empty(Finder.Search([Action("a")], "zzz"));
    }

    [Fact]
    public async Task Elegir_un_elemento_lo_selecciona_y_muestra_su_capa()
    {
        var s = Web();
        var link = s.Arch.Links.First(l => l.Kind == LinkKind.DnsLink);
        var label = $"{s.Arch.Find(link.From)!.Name} → {s.Arch.Find(link.To)!.Name}";
        await Finder.Items(s).First(i => i.Label == label && i.Detail.Contains("DNS", StringComparison.Ordinal)).Run();
        Assert.Equal(link.Id, s.SelectedId);
        Assert.Equal((link.Id, true, 1), (s.Revealed.Id, s.Revealed.Center, s.Revealed.Turn));
        Assert.DoesNotContain(LinkKind.DnsLink, s.Hidden);
    }

    [Fact]
    public async Task Elegir_un_servicio_lo_deja_listo_salvo_en_una_comparacion()
    {
        var s = Web();
        await Finder.Items(s).First(i => i.Kind == FinderKind.Services && i.Icon == "keyVault").Run();
        Assert.Equal("keyVault", s.Armed);
        s.Compare(Web().Arch);
        Assert.DoesNotContain(Finder.Items(s), i => i.Kind == FinderKind.Services);
    }
}
