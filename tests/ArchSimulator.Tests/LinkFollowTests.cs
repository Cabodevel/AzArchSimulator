using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;
using P = (double X, double Y);

namespace ArchSimulator.Tests;

/// <summary>Las líneas con ángulos hechos a mano siguen al icono que se mueve.</summary>
public class LinkFollowTests
{
    /// <summary>La línea sale de «a» por arriba, cruza en horizontal y baja hasta «b».</summary>
    private static Architecture Arch(LinkAnchor? start, LinkAnchor? end, params LinkBend[] bends)
    {
        static Node At(string id, double x, double y) =>
            new()
            {
                Id = id,
                Service = "vm",
                Name = id,
                X = x,
                Y = y,
                W = 104,
                H = 84,
            };
        return new()
        {
            Nodes = [At("a", 200, 300), At("b", 700, 300)],
            Links =
            [
                new()
                {
                    Id = "l",
                    Kind = LinkKind.Traffic,
                    From = "a",
                    To = "b",
                    Route = new()
                    {
                        Shape = LinkShape.Elbow,
                        Start = start,
                        End = end,
                        Bends = bends,
                    },
                },
            ],
        };
    }

    private static Architecture Bridge(bool auto) =>
        auto ? Arch(null, null, new(252, 200), new(752, 200)) : Arch(new(.5, 0), new(.5, 0), new(252, 200), new(752, 200));

    private static List<P> Corners(Architecture a) => LinkPath.Corners(LinkPath.Legs(a.Find("a")!, a.Find("b")!, a.Links[0].Route));

    private static void NoSpur(List<P> way)
    {
        foreach (var (p, q) in way.Zip(way.Skip(1)))
            Assert.True(Math.Abs(p.X - q.X) < .5 || Math.Abs(p.Y - q.Y) < .5, $"Tramo inclinado: {string.Join(" ", way)}");
        for (var i = 2; i < way.Count; i++)
        {
            var (p, q, r) = (way[i - 2], way[i - 1], way[i]);
            Assert.True((q.X - p.X) * (r.X - q.X) + (q.Y - p.Y) * (r.Y - q.Y) >= -.01, $"Vuelve sobre sí misma: {string.Join(" ", way)}");
        }
    }

    public static TheoryData<bool, string, double, double> Moves()
    {
        var data = new TheoryData<bool, string, double, double>();
        foreach (var auto in new[] { false, true })
        {
            foreach (var id in new[] { "a", "b" })
            {
                foreach (var (dx, dy) in new (double, double)[] { (70, 0), (-90, 0), (0, 60), (0, -40), (70, 60), (-90, -30), (600, 20), (-600, 0) })
                    data.Add(auto, id, dx, dy);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Moves))]
    public void Mover_un_extremo_no_deja_un_pico_donde_estaba(bool auto, string id, double dx, double dy)
    {
        var a = Bridge(auto);
        Assert.Equal(4, Corners(a).Count);
        Geometry.Move(a, a.Find(id)!, dx, dy);
        var way = Corners(a);
        NoSpur(way);
        // El tramo largo sigue a su altura.
        Assert.Equal((200, 200), (way[1].Y, way[2].Y));
        Assert.Equal(4, way.Count);
    }

    [Theory]
    [MemberData(nameof(Moves))]
    public void Da_lo_mismo_en_un_paso_que_en_muchos(bool auto, string id, double dx, double dy)
    {
        var (once, many) = (Bridge(auto), Bridge(auto));
        Geometry.Move(once, once.Find(id)!, dx, dy);
        for (var i = 0; i < 100; i++)
            Geometry.Move(many, many.Find(id)!, dx / 100, dy / 100);
        Assert.All(Corners(once).Zip(Corners(many)), p => Assert.True(Math.Abs(p.First.X - p.Second.X) + Math.Abs(p.First.Y - p.Second.Y) < .01));
        Assert.Equal(Corners(once).Count, Corners(many).Count);
    }

    [Theory]
    [InlineData(200, 0)]
    [InlineData(-150, 0)]
    [InlineData(90, -100)]
    [InlineData(500, 40)]
    public void El_tramo_corto_que_sale_del_icono_lo_acompana(double dx, double dy)
    {
        // Sale por la derecha y sube enseguida: es lo que queda al mover un tramo pegado al icono.
        var a = Arch(new(1, .5), new(0, .5));
        var from = LinkPath.Point(a.Find("a")!, new(1, .5));
        var to = LinkPath.Point(a.Find("b")!, new(0, .5));
        a.Links[0].Route = a.Links[0].Route! with { Bends = [new(from.X + 16, 100), new(to.X - 16, 100)] };
        Assert.Equal(6, Corners(a).Count);
        Geometry.Move(a, a.Find("a")!, dx, dy);
        NoSpur(Corners(a));
        Assert.Contains(Corners(a), p => p.Y == 100);
    }

    [Fact]
    public void Un_icono_que_cruza_su_linea_la_aparta()
    {
        var a = Bridge(false);
        Geometry.Move(a, a.Find("a")!, 0, -200);
        NoSpur(Corners(a));
    }

    [Fact]
    public void Al_soltar_se_quita_el_pico_de_un_diagrama_guardado()
    {
        // El de la imagen: la línea llega a donde estaba el icono y retrocede.
        var a = Arch(new(.5, 0), new(.5, 0), new(180, 200), new(752, 200));
        Assert.Throws<Xunit.Sdk.TrueException>(() => NoSpur(Corners(a)));
        Geometry.TidyLinks(a, ["a"]);
        NoSpur(Corners(a));
        Assert.Equal([(252, 300), (252, 200), (752, 200), (752, 300)], Corners(a));
    }

    [Fact]
    public void Ordenar_no_toca_lo_que_esta_bien_ni_las_curvas()
    {
        var a = Bridge(false);
        var before = a.Links[0].Route;
        Geometry.TidyLinks(a, ["a", "b"]);
        Assert.Same(before, a.Links[0].Route);
        a.Links[0].Route = before! with { Shape = LinkShape.Curve };
        Geometry.Move(a, a.Find("a")!, 50, 50);
        Geometry.TidyLinks(a, ["a", "b"]);
        Assert.Equal(before!.Bends, a.Links[0].Route!.Bends);
    }

    [Fact]
    public void Con_los_dos_extremos_se_mueve_entera()
    {
        var a = Bridge(false);
        Geometry.Move(a, a.Nodes.ToList(), 30, 10);
        Assert.Equal([new(282, 210), new(782, 210)], a.Links[0].Route!.Bends);
    }

    [Fact]
    public void Al_cambiar_el_tamano_la_linea_sigue_centrada()
    {
        var a = Bridge(false);
        var n = a.Find("a")!;
        Geometry.Resize(a, n, n.X + 208, n.Y);
        NoSpur(Corners(a));
        Assert.Equal(4, Corners(a).Count);
    }
}
