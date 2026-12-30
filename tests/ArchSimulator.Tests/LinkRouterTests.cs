using System.Diagnostics;
using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;
using P = (double X, double Y);

namespace ArchSimulator.Tests;

/// <summary>Mide tiempos: con otras pruebas a la vez, el resultado dependería del equipo.</summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public class Timed;

[Collection(nameof(Timed))]
public class LinkRouterTests
{
    private static Node At(string id, double x, double y, string service = "vm", string? parent = null) =>
        new()
        {
            Id = id,
            Service = service,
            Name = id,
            Parent = parent,
            X = x,
            Y = y,
            W = AutoLayout.NodeW,
            H = AutoLayout.NodeH,
        };

    private static Link L(string from, string to, LinkRoute? route = null) =>
        new()
        {
            Id = $"{from}-{to}",
            Kind = LinkKind.Traffic,
            From = from,
            To = to,
            Route = route,
        };

    private static IEnumerable<(P A, P B)> Segments(List<P> path) => path.Zip(path.Skip(1));

    private static bool Hits((P A, P B) s, Node n) =>
        Math.Max(s.A.X, s.B.X) > n.X + 1
        && Math.Min(s.A.X, s.B.X) < n.X + n.W - 1
        && Math.Max(s.A.Y, s.B.Y) > n.Y + 1
        && Math.Min(s.A.Y, s.B.Y) < n.Y + n.H - 1;

    /// <summary>Píxeles que dos tramos recorren uno encima del otro.</summary>
    private static double Shared((P A, P B) s, (P A, P B) t)
    {
        static double Common(double a0, double a1, double b0, double b1) =>
            Math.Min(Math.Max(a0, a1), Math.Max(b0, b1)) - Math.Max(Math.Min(a0, a1), Math.Min(b0, b1));
        bool h1 = Math.Abs(s.A.Y - s.B.Y) < .01,
            h2 = Math.Abs(t.A.Y - t.B.Y) < .01;
        if (h1 != h2)
            return 0;
        return h1
            ? Math.Abs(s.A.Y - t.A.Y) < 2
                ? Common(s.A.X, s.B.X, t.A.X, t.B.X)
                : 0
            : Math.Abs(s.A.X - t.A.X) < 2
                ? Common(s.A.Y, s.B.Y, t.A.Y, t.B.Y)
                : 0;
    }

    public static TheoryData<string, bool> Designs
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var t in Templates.All)
            {
                data.Add(t.Id, false);
                data.Add(t.Id, true);
            }
            return data;
        }
    }

    [Theory, MemberData(nameof(Designs))]
    public void Las_plantillas_quedan_limpias(string template, bool arranged)
    {
        var a = Templates.All.First(t => t.Id == template).Create();
        a.CleanLines = true;
        if (arranged)
            AutoLayout.Arrange(a);
        var routes = LinkRouter.Route(a, a.Links);
        Assert.Equal(a.Links.Count, routes.Count);
        var icons = a.Nodes.Where(n => !AutoLayout.IsContainer(n)).ToList();
        foreach (var l in a.Links)
        {
            var path = routes[l.Id];
            Assert.All(Segments(path), s => Assert.True(Math.Abs(s.A.X - s.B.X) < .01 || Math.Abs(s.A.Y - s.B.Y) < .01, $"{l.Id} tiene un tramo inclinado"));
            foreach (var n in icons.Where(n => n.Id != l.From && n.Id != l.To))
                Assert.DoesNotContain(Segments(path), s => Hits(s, n));
        }
        // Con sitio de sobra, ninguna línea va encima de otra.
        if (!arranged)
            return;
        var all = a.Links.ToList();
        for (var i = 0; i < all.Count; i++)
        for (var j = i + 1; j < all.Count; j++)
            foreach (var s in Segments(routes[all[i].Id]))
            foreach (var t in Segments(routes[all[j].Id]))
                Assert.True(Shared(s, t) < 2, $"{all[i].Id} y {all[j].Id} comparten {Shared(s, t):0} px");
    }

    [Fact]
    public void Rodea_un_icono_en_medio()
    {
        var a = new Architecture { Nodes = [At("a", 0, 0), At("m", 200, 0), At("b", 400, 0)], Links = [L("a", "b")] };
        var path = LinkRouter.Route(a, a.Links)["a-b"];
        Assert.DoesNotContain(Segments(path), s => Hits(s, a.Find("m")!));
        a.Nodes.RemoveAt(1);
        Assert.Equal(2, LinkRouter.Route(a, a.Links)["a-b"].Count); // sin nada en medio, una recta
    }

    [Fact]
    public void El_resultado_no_depende_del_orden_y_se_repite()
    {
        var a = Templates.HubSpoke();
        var one = LinkRouter.Route(a, a.Links);
        var two = LinkRouter.Route(a.Clone(), Enumerable.Reverse(a.Links));
        Assert.All(one, r => Assert.Equal(r.Value, two[r.Key]));
    }

    [Fact]
    public void Un_destino_encerrado_no_rompe_el_trazado()
    {
        var a = new Architecture { Nodes = [At("a", 0, 0), At("b", 400, 0), At("tapa", 400, 0)], Links = [L("a", "b")] };
        // Aquí no hay camino: quien dibuja usa entonces los ángulos rectos de siempre.
        a.Find("tapa")!.X = 380;
        a.Find("tapa")!.W = 200;
        a.Find("tapa")!.Y = -40;
        a.Find("tapa")!.H = 200;
        Assert.Empty(LinkRouter.Route(a, a.Links));
    }

    [Fact]
    public void Respeta_lo_trazado_a_mano_y_el_lado_elegido()
    {
        Assert.False(LinkRouter.IsAutomatic(L("a", "b", new LinkRoute { Bends = [new(1, 1)] })));
        Assert.False(LinkRouter.IsAutomatic(L("a", "b", new LinkRoute { Shape = LinkShape.Straight })));
        var a = new Architecture { Nodes = [At("a", 0, 0), At("b", 400, 0)], Links = [L("a", "b", new LinkRoute { Start = new(.5, 0) })] };
        var path = LinkRouter.Route(a, a.Links)["a-b"];
        Assert.Equal(LinkPath.Point(a.Find("a")!, new(.5, 0)), path[0]);
        Assert.True(path[1].Y < path[0].Y);
    }

    [Fact]
    public void Las_esquinas_redondeadas_conservan_los_extremos()
    {
        List<P> path = [(0, 0), (100, 0), (100, 50)];
        var legs = LinkRouter.Rounded(path);
        Assert.Equal(path[0], legs[0][0]);
        Assert.Equal(path[^1], legs[^1][^1]);
        Assert.Equal(1, legs[0].Count % 3);
        Assert.Equal((50, 0), LinkRouter.LabelAt(path));
    }

    [Fact]
    public void El_modo_se_guarda_y_un_archivo_antiguo_sigue_igual()
    {
        var a = Templates.HubSpoke();
        Assert.DoesNotContain("cleanLines", ArchJson.Serialize(a), StringComparison.Ordinal);
        a.CleanLines = true;
        Assert.True(a.Clone().CleanLines);
    }

    [Fact]
    public void Un_diagrama_grande_se_traza_en_poco_tiempo()
    {
        var a = new Architecture();
        for (var i = 0; i < 150; i++)
        {
            var (row, column) = Math.DivRem(i, 15);
            a.Nodes.Add(At("n" + i, column * 152d, row * 132d));
        }
        for (var i = 0; i < 200; i++)
        {
            var (f, t) = (i * 37 % 150, (i * 53 + 11 + i / 150 * 7) % 150);
            if (f != t && a.Links.All(l => l.Id != $"n{f}-n{t}"))
                a.Links.Add(L("n" + f, "n" + t));
        }
        LinkRouter.Route(a, a.Links.Take(5)); // la primera vez se compila
        var clock = Stopwatch.StartNew();
        var routes = LinkRouter.Route(a, a.Links);
        TestContext.Current.TestOutputHelper?.WriteLine($"{a.Links.Count} líneas en {clock.ElapsedMilliseconds} ms");
        Assert.Equal(a.Links.Count, routes.Count);
        Assert.True(clock.ElapsedMilliseconds < 3000, $"{clock.ElapsedMilliseconds} ms");
    }
}
