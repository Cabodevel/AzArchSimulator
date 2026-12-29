using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class GeometryTests
{
    private static Architecture Arch() =>
        AutoLayout.Arrange(new ArchBuilder("t").Node("v", "vnet").Node("s", "subnet", "v").Node("a", "vm", "s").Node("b", "vm", "s").Arch);

    [Theory]
    [InlineData(208, 10, 2)]
    [InlineData(10, 168, 2)]
    [InlineData(1, 1, Geometry.MinScale)]
    [InlineData(9999, 9999, Geometry.MaxScale)]
    public void Icono_mantiene_la_proporcion_y_los_limites(double dx, double dy, double scale)
    {
        var a = Arch();
        var n = a.Find("a")!;
        Geometry.Resize(a, n, n.X + dx, n.Y + dy);
        Assert.Equal((AutoLayout.NodeW * scale, AutoLayout.NodeH * scale), (n.W, n.H));
    }

    [Fact]
    public void Contenedor_no_encoge_por_debajo_de_su_contenido()
    {
        var a = Arch();
        var s = a.Find("s")!;
        Geometry.Resize(a, s, s.X, s.Y);
        Assert.All(a.Nodes.Where(n => n.Parent == "s"), n => Assert.True(n.X + n.W <= s.X + s.W && n.Y + n.H <= s.Y + s.H));
    }

    [Fact]
    public void Ordenar_respeta_el_tamano_y_no_solapa()
    {
        var a = Arch();
        var n = a.Find("a")!;
        var b = a.Find("b")!;
        Geometry.Resize(a, n, n.X + 312, n.Y);
        AutoLayout.Arrange(a);
        Assert.Equal(312, n.W);
        Assert.True(b.X >= n.X + n.W || n.X >= b.X + b.W || b.Y >= n.Y + n.H || n.Y >= b.Y + b.H);
        Assert.True(n.X + n.W <= a.Find("s")!.X + a.Find("s")!.W);
    }

    [Fact]
    public void Texto_grande_en_icono_no_encoge_el_dibujo_y_se_puede_revertir()
    {
        var a = Arch();
        var n = a.Find("a")!;
        var (w, h) = (n.W, n.H);
        var icon = Geometry.IconSize(n.H, 12);
        Geometry.SetText(a, n, new() { Size = 24, Italic = true });
        Assert.Equal(icon, Geometry.IconSize(n.H, 24));
        Assert.Equal(w * 2, n.W);
        var s = a.Find("s")!;
        Assert.True(n.X >= s.X && n.X + n.W <= s.X + s.W && n.Y + n.H <= s.Y + s.H);
        Geometry.SetText(a, n, null);
        Assert.Equal((w, h), (n.W, n.H));
        Assert.Null(n.Text);
    }

    [Fact]
    public void Titulo_grande_de_contenedor_no_tapa_el_contenido()
    {
        var a = Arch();
        var s = a.Find("s")!;
        var v = a.Find("v")!;
        Geometry.SetText(a, s, new() { Size = 28 });
        Assert.All(a.Nodes.Where(n => n.Parent == "s"), n => Assert.True(n.Y >= s.Y + AutoLayout.Header(s)));
        Assert.True(s.Y >= v.Y + AutoLayout.Header(v));
        AutoLayout.Arrange(a);
        Assert.All(a.Nodes.Where(n => n.Parent == "s"), n => Assert.True(n.Y >= s.Y + 50));
    }

    [Fact]
    public void Formato_se_guarda_y_un_archivo_no_inyecta_css()
    {
        var a = Arch();
        Geometry.SetText(
            a,
            a.Find("a")!,
            new()
            {
                Size = 16,
                Bold = false,
                Color = "#b0271f",
            }
        );
        Assert.Equal(
            new TextStyle
            {
                Size = 16,
                Bold = false,
                Color = "#b0271f",
            },
            a.Clone().Find("a")!.Text
        );
        var bad = ArchJson
            .Deserialize("""{"nodes":[{"id":"a","service":"vm","name":"a","text":{"size":9999,"color":"red;background:url(//x)"}}]}""")
            .Find("a")!
            .Text!;
        Assert.Equal(TextStyle.MaxSize, bad.Size);
        Assert.Null(bad.Color);
        Assert.True(bad.Bold);
    }

    [Fact]
    public void Copiar_formato_solo_a_los_de_su_clase()
    {
        var st = new EditorState();
        st.Open(Arch());
        st.SetText("a", new() { Size = 18 });
        st.SpreadText("a");
        Assert.Equal(18, st.Arch.Find("b")!.Text!.Size);
        Assert.Null(st.Arch.Find("s")!.Text);
        st.Undo();
        Assert.Null(st.Arch.Find("b")!.Text);
    }

    [Fact]
    public void Tras_guardar_como_deshacer_no_vuelve_al_original()
    {
        var st = new EditorState();
        st.Open(Arch(), true);
        var original = st.Arch.Id;
        st.SetProp("a", "sku", "x");
        var copy = st.Arch.Clone();
        copy.Id = "copia";
        copy.Name = "t v2";
        st.BecomeCopy(copy);
        Assert.False(st.Dirty);
        st.Undo();
        Assert.Equal(("copia", "t v2"), (st.Arch.Id, st.Arch.Name));
        Assert.Null(st.Arch.Find("a")!.Get("sku"));
        st.Redo();
        Assert.NotEqual(original, st.Arch.Id);
    }

    [Theory]
    [InlineData("Portal", "Portal v2")]
    [InlineData("Portal v2", "Portal v4")]
    [InlineData("v2", "v2 v2")]
    public void Nombre_de_la_siguiente_version(string name, string expected) =>
        Assert.Equal(expected, ArchSimulator.Shared.Pages.Home.NextName(name, ["Portal v3"]));
}
