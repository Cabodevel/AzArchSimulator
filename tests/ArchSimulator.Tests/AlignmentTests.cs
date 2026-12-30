using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class AlignmentTests
{
    private static Node At(string id, double x, double y, double scale = 1, string service = "vm", string? parent = null) =>
        new()
        {
            Id = id,
            Service = service,
            Name = id,
            Parent = parent,
            X = x,
            Y = y,
            W = AutoLayout.NodeW * scale,
            H = AutoLayout.NodeH * scale,
        };

    private static Node Box(string id, double x, double y, double w, double h, string service = "vnet", string? parent = null) =>
        new()
        {
            Id = id,
            Service = service,
            Name = id,
            Parent = parent,
            X = x,
            Y = y,
            W = w,
            H = h,
        };

    private static EditorState Editor(params Node[] nodes)
    {
        var st = new EditorState();
        st.Open(new Architecture { Nodes = [.. nodes] });
        return st;
    }

    [Theory]
    [InlineData(AlignTo.Left)]
    [InlineData(AlignTo.Center)]
    [InlineData(AlignTo.Right)]
    [InlineData(AlignTo.Top)]
    [InlineData(AlignTo.Middle)]
    [InlineData(AlignTo.Bottom)]
    public void Alinea_iconos_de_distinto_tamano(AlignTo to)
    {
        var a = new Architecture { Nodes = [At("a", 0, 0), At("b", 300, 50, 2), At("c", 90, 400)] };
        Alignment.Align(a, ["a", "b", "c"], to);
        var values = a.Nodes.Select(n =>
            Math.Round(
                to switch
                {
                    AlignTo.Left => n.X,
                    AlignTo.Center => Alignment.Center(n).X,
                    AlignTo.Right => n.X + n.W,
                    AlignTo.Top => n.Y,
                    AlignTo.Middle => Alignment.Center(n).Y,
                    _ => n.Y + n.H,
                },
                6
            )
        );
        Assert.Single(values.Distinct());
    }

    [Fact]
    public void Repartir_iguala_los_huecos_y_respeta_los_extremos()
    {
        var a = new Architecture { Nodes = [At("a", 0, 0), At("b", 130, 0, 2), At("c", 900, 0), At("d", 500, 0)] };
        Alignment.Distribute(a, a.Nodes.Select(n => n.Id), true);
        var row = a.Nodes.OrderBy(n => n.X).ToList();
        var gaps = row.Zip(row.Skip(1), (l, r) => Math.Round(r.X - l.X - l.W, 6)).Distinct();
        Assert.Single(gaps);
        Assert.Equal(0, a.Find("a")!.X);
        Assert.Equal(900, a.Find("c")!.X, 6);
    }

    [Fact]
    public void Un_contenedor_elegido_se_mueve_con_su_contenido_una_sola_vez()
    {
        var a = new Architecture { Nodes = [Box("v", 100, 100, 300, 200), At("n", 130, 150, parent: "v"), Box("w", 0, 500, 300, 200)] };
        Assert.Equal(["v", "w"], Alignment.Roots(a, ["v", "n", "w"]).Select(n => n.Id));
        Alignment.Align(a, ["v", "n", "w"], AlignTo.Left);
        Assert.Equal(0, a.Find("v")!.X);
        Assert.Equal(30, a.Find("n")!.X);
    }

    [Fact]
    public void Igualar_tamano_conserva_el_centro_y_no_toca_contenedores()
    {
        var a = new Architecture { Nodes = [At("a", 0, 0, 2), At("b", 400, 0), Box("v", 0, 400, 300, 200)] };
        a.Find("b")!.Text = new() { Size = 20 };
        var before = Alignment.Center(a.Find("b")!);
        Alignment.SameSize(a, ["a", "b", "v"], a.Find("a"));
        Assert.Equal(2, Geometry.Scale(a.Find("b")!), 6);
        Assert.Equal(before.X, Alignment.Center(a.Find("b")!).X, 6);
        Assert.Equal(before.Y, Alignment.Center(a.Find("b")!).Y, 6);
        Assert.Equal(300, a.Find("v")!.W);
        Alignment.SameSize(a, ["a", "b"], null);
        Assert.All(a.Nodes.Where(n => !AutoLayout.IsContainer(n)), n => Assert.Equal(1, Geometry.Scale(n), 6));
    }

    [Fact]
    public void Al_arrastrar_encaja_con_un_icono_cercano_antes_que_con_la_cuadricula()
    {
        var a = new Architecture { Nodes = [At("a", 0, 0), At("b", 300, 207, 1.5)] };
        var n = a.Find("a")!;
        var moving = new HashSet<string> { "a" };
        var want = Alignment.Center(a.Find("b")!).Y - Alignment.Center(n).Y;
        var (dx, dy, guides) = Alignment.Snap(a, n, moving, 50, want + 4, 6, true);
        Assert.Equal(want, dy, 6);
        Assert.Single(guides);
        Assert.Equal(0, (Alignment.Center(n).X + dx) % Alignment.Cell, 6);
        // Lejos de todo y sin cuadrícula, no se corrige nada.
        (dx, dy, guides) = Alignment.Snap(a, n, moving, 50, 61, 6, false);
        Assert.Equal((50d, 61d), (dx, dy));
        Assert.Empty(guides);
    }

    [Fact]
    public void Un_contenedor_encaja_por_los_bordes()
    {
        var a = new Architecture { Nodes = [Box("v", 0, 0, 300, 200), Box("w", 500, 40, 400, 300)] };
        var (_, dy, _) = Alignment.Snap(a, a.Find("v")!, new HashSet<string> { "v" }, 0, 37, 6, false);
        Assert.Equal(40, dy);
    }

    [Fact]
    public void Colocar_con_cuadricula_centra_el_icono_en_ella()
    {
        var st = Editor();
        st.Grid = true;
        var c = Alignment.Center(st.Place("vm", 311, 207, null));
        Assert.Equal((0d, 0d), (Math.Round(c.X % Alignment.Cell, 6), Math.Round(c.Y % Alignment.Cell, 6)));
    }

    [Fact]
    public void La_seleccion_multiple_se_edita_en_un_paso_de_deshacer()
    {
        var st = Editor(At("a", 0, 0), At("b", 200, 40), At("c", 400, 90));
        st.Select("a");
        Assert.False(st.IsMultiple);
        st.ToggleSelect("b");
        st.ToggleSelect("c");
        Assert.Equal(["a", "b", "c"], st.Selection);
        st.ToggleSelect("a");
        Assert.Equal("b", st.SelectedId);
        st.AlignSelected(AlignTo.Top);
        Assert.Equal(40, st.Arch.Find("c")!.Y);
        st.DeleteSelected();
        Assert.Single(st.Arch.Nodes);
        st.Undo();
        Assert.Equal(3, st.Arch.Nodes.Count);
        st.Undo();
        Assert.Equal(90, st.Arch.Find("c")!.Y);
        st.Select("a");
        Assert.Equal(["a"], st.Selection);
    }

    [Fact]
    public void El_dibujo_no_cambia_el_veredicto()
    {
        foreach (var t in Templates.All)
        {
            var st = new EditorState();
            st.Open(t.Create());
            var before = st.Report.Gaps.Count();
            st.Mutate(a => a.CleanLines = true);
            st.SelectMany(st.Arch.Nodes.Select(n => n.Id));
            st.AlignSelected(AlignTo.Left);
            st.SpreadSize(null);
            Assert.Equal(before, st.Report.Gaps.Count());
        }
    }
}
