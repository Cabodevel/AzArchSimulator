using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class ResizeTests
{
    private const Edge TopLeft = Edge.Top | Edge.Left,
        TopRight = Edge.Top | Edge.Right,
        BottomLeft = Edge.Bottom | Edge.Left,
        BottomRight = Edge.Bottom | Edge.Right;

    public static TheoryData<Edge> Edges() => [Edge.Left, Edge.Top, Edge.Right, Edge.Bottom, TopLeft, TopRight, BottomLeft, BottomRight];

    private static Architecture Arch()
    {
        var a = AutoLayout.Arrange(new ArchBuilder("t").Node("v", "vnet").Node("s", "subnet", "v").Node("a", "vm", "s").Node("b", "vm", "s").Arch);
        // Sitio de sobra para encoger por cualquier lado.
        var s = a.Find("s")!;
        (s.X, s.Y, s.W, s.H) = (s.X - 200, s.Y - 200, s.W + 400, s.H + 400);
        return a;
    }

    /// <summary>Punto que aleja del centro (positivo) o acerca (negativo) los bordes indicados.</summary>
    private static (double X, double Y) Pull(Node n, Edge e, double by) =>
        (e.HasFlag(Edge.Left) ? n.X - by : n.X + n.W + by, e.HasFlag(Edge.Top) ? n.Y - by : n.Y + n.H + by);

    private static (double L, double T, double R, double B) Box(Node n) => (n.X, n.Y, n.X + n.W, n.Y + n.H);

    [Theory]
    [MemberData(nameof(Edges))]
    public void Un_contenedor_mueve_solo_los_bordes_arrastrados(Edge edge)
    {
        foreach (var by in new[] { 60d, -60 })
        {
            var a = Arch();
            var s = a.Find("s")!;
            var (l, t, r, b) = Box(s);
            var kids = a.Nodes.Where(n => n.Parent == "s").Select(n => (n.X, n.Y)).ToList();
            var (x, y) = Pull(s, edge, by);
            Geometry.Resize(a, s, x, y, edge);
            var now = Box(s);
            Assert.Equal(edge.HasFlag(Edge.Left) ? l - by : l, now.L, 6);
            Assert.Equal(edge.HasFlag(Edge.Top) ? t - by : t, now.T, 6);
            Assert.Equal(edge.HasFlag(Edge.Right) ? r + by : r, now.R, 6);
            Assert.Equal(edge.HasFlag(Edge.Bottom) ? b + by : b, now.B, 6);
            Assert.Equal(kids, a.Nodes.Where(n => n.Parent == "s").Select(n => (n.X, n.Y)));
        }
    }

    [Theory]
    [MemberData(nameof(Edges))]
    public void Un_contenedor_no_corta_su_contenido_ni_tapa_su_titulo(Edge edge)
    {
        var a = Arch();
        var s = a.Find("s")!;
        var (l, t, r, b) = Box(s);
        var (x, y) = Pull(s, edge, -5000);
        Geometry.Resize(a, s, x, y, edge);
        var now = Box(s);
        Assert.All(a.Nodes.Where(n => n.Parent == "s"), n =>
            Assert.True(n.X >= now.L + 8 && n.X + n.W <= now.R - 8 && n.Y >= now.T + AutoLayout.Header(s) && n.Y + n.H <= now.B - 8)
        );
        if (!edge.HasFlag(Edge.Left))
            Assert.Equal(l, now.L, 6);
        if (!edge.HasFlag(Edge.Top))
            Assert.Equal(t, now.T, 6);
        if (!edge.HasFlag(Edge.Right))
            Assert.Equal(r, now.R, 6);
        if (!edge.HasFlag(Edge.Bottom))
            Assert.Equal(b, now.B, 6);
    }

    [Theory]
    [MemberData(nameof(Edges))]
    public void Un_contenedor_vacio_conserva_un_minimo(Edge edge)
    {
        var a = new ArchBuilder("t").Node("v", "vnet").Arch;
        var v = a.Find("v")!;
        (v.X, v.Y, v.W, v.H) = (0, 0, 400, 300);
        var (x, y) = Pull(v, edge, -5000);
        Geometry.Resize(a, v, x, y, edge);
        Assert.Equal(edge is Edge.Top or Edge.Bottom ? 400 : 140, v.W);
        Assert.Equal(edge is Edge.Left or Edge.Right ? 300 : 80, v.H);
    }

    [Theory]
    [MemberData(nameof(Edges))]
    public void Un_icono_mantiene_la_proporcion_y_lo_opuesto_no_se_mueve(Edge edge)
    {
        foreach (var by in new[] { 80d, -9999, 9999 })
        {
            var a = Arch();
            var n = a.Find("a")!;
            var (l, t, r, b) = Box(n);
            var ratio = n.W / n.H;
            var (x, y) = Pull(n, edge, by);
            Geometry.Resize(a, n, x, y, edge);
            var now = Box(n);
            Assert.Equal(ratio, n.W / n.H, 6);
            Assert.InRange(Geometry.Scale(n), Geometry.MinScale, Geometry.MaxScale);
            if (by > 0)
                Assert.True(n.W > r - l);
            // Desde un lado, el icono crece por igual a los dos lados del otro eje.
            if (edge.HasFlag(Edge.Left))
                Assert.Equal(r, now.R, 6);
            else if (edge.HasFlag(Edge.Right))
                Assert.Equal(l, now.L, 6);
            else
                Assert.Equal((l + r) / 2, (now.L + now.R) / 2, 6);
            if (edge.HasFlag(Edge.Top))
                Assert.Equal(b, now.B, 6);
            else if (edge.HasFlag(Edge.Bottom))
                Assert.Equal(t, now.T, 6);
            else
                Assert.Equal((t + b) / 2, (now.T + now.B) / 2, 6);
        }
    }

    [Theory]
    [InlineData(0, 150, Edge.Left)]
    [InlineData(-5, 150, Edge.Left)]
    [InlineData(400, 150, Edge.Right)]
    [InlineData(200, 4, Edge.Top)]
    [InlineData(200, 304, Edge.Bottom)]
    [InlineData(3, 9, TopLeft)]
    [InlineData(392, -3, TopRight)]
    [InlineData(8, 295, BottomLeft)]
    [InlineData(385, 285, BottomRight)]
    [InlineData(200, 150, Edge.None)]
    [InlineData(-12, 150, Edge.None)]
    [InlineData(200, 312, Edge.None)]
    public void Que_borde_hay_bajo_el_puntero(double x, double y, Edge edge)
    {
        var n = new Node
        {
            Id = "v",
            Service = "vnet",
            W = 400,
            H = 300,
        };
        Assert.Equal(edge, Geometry.EdgeAt(n, x, y, 1));
    }

    [Fact]
    public void De_lejos_un_icono_se_puede_seguir_moviendo()
    {
        var n = new Node
        {
            Id = "a",
            Service = "vm",
            W = AutoLayout.NodeW,
            H = AutoLayout.NodeH,
        };
        Assert.Equal(Edge.None, Geometry.EdgeAt(n, n.W / 2, n.H / 2, 1 / .15));
        Assert.Equal(Edge.Left, Geometry.EdgeAt(n, 8, n.H / 2, 1 / .15));
        Assert.Equal(Edge.None, Geometry.EdgeAt(n, 8, n.H / 2, 1));
    }
}
