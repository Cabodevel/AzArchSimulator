using ArchSimulator.Core.Model;

namespace ArchSimulator.Shared.Editor;

public enum AlignTo
{
    Left,
    Center,
    Right,
    Top,
    Middle,
    Bottom,
}

/// <summary>Línea que se dibuja al coincidir dos elementos.</summary>
public sealed record Guide(double X1, double Y1, double X2, double Y2);

/// <summary>Alinear, repartir, igualar tamaños y ajustar al arrastrar.</summary>
public static class Alignment
{
    /// <summary>Lado de la cuadrícula.</summary>
    public const double Cell = 24;

    /// <summary>Los elegidos que no están dentro de otro elegido: al mover el contenedor ya se mueve su contenido.</summary>
    public static List<Node> Roots(Architecture a, IEnumerable<string> ids)
    {
        var set = ids.ToHashSet();
        bool Covered(Node n)
        {
            for (var p = a.Find(n.Parent); p is not null; p = a.Find(p.Parent))
                if (set.Contains(p.Id))
                    return true;
            return false;
        }
        return [.. set.Select(a.Find).OfType<Node>().Where(n => !Covered(n))];
    }

    /// <summary>Centro que se alinea: el del dibujo en los iconos, para que cuadren aunque midan distinto.</summary>
    public static (double X, double Y) Center(Node n) =>
        (n.X + n.W / 2, n.Y + (AutoLayout.IsContainer(n) ? n.H / 2 : Geometry.PortY(n.H, AutoLayout.TextSize(n))));

    /// <summary>Punto que cae en la cuadrícula: el centro de los iconos y la esquina de los contenedores.</summary>
    private static (double X, double Y) Origin(Node n) => AutoLayout.IsContainer(n) ? (n.X, n.Y) : Center(n);

    public static double Round(double v) => Math.Round(v / Cell) * Cell;

    /// <summary>Desplazamiento que lleva el elemento a la cuadrícula.</summary>
    public static (double X, double Y) ToGrid(Node n, double dx = 0, double dy = 0)
    {
        var o = Origin(n);
        return (Round(o.X + dx) - o.X, Round(o.Y + dy) - o.Y);
    }

    public static void Align(Architecture a, IEnumerable<string> ids, AlignTo to)
    {
        var nodes = Roots(a, ids);
        if (nodes.Count < 2)
            return;
        double x0 = nodes.Min(n => n.X),
            x1 = nodes.Max(n => n.X + n.W),
            y0 = nodes.Min(n => n.Y),
            y1 = nodes.Max(n => n.Y + n.H),
            cx = (nodes.Min(n => Center(n).X) + nodes.Max(n => Center(n).X)) / 2,
            cy = (nodes.Min(n => Center(n).Y) + nodes.Max(n => Center(n).Y)) / 2;
        Shift(
            a,
            nodes.Select(n =>
                (
                    n,
                    to switch
                    {
                        AlignTo.Left => (x0 - n.X, 0d),
                        AlignTo.Center => (cx - Center(n).X, 0d),
                        AlignTo.Right => (x1 - n.X - n.W, 0d),
                        AlignTo.Top => (0d, y0 - n.Y),
                        AlignTo.Middle => (0d, cy - Center(n).Y),
                        _ => (0d, y1 - n.Y - n.H),
                    }
                )
            )
        );
    }

    /// <summary>Deja el mismo hueco entre elementos. Los de los extremos no se mueven.</summary>
    public static void Distribute(Architecture a, IEnumerable<string> ids, bool horizontal)
    {
        double At(Node n) => horizontal ? n.X : n.Y;
        double Size(Node n) => horizontal ? n.W : n.H;
        var nodes = Roots(a, ids).OrderBy(n => At(n) + Size(n) / 2).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
        if (nodes.Count < 3)
            return;
        var gap = (At(nodes[^1]) - At(nodes[0]) - nodes.SkipLast(1).Sum(Size)) / (nodes.Count - 1);
        var moves = new List<(Node, (double, double))>();
        var next = At(nodes[0]);
        foreach (var n in nodes)
        {
            moves.Add((n, horizontal ? (next - n.X, 0) : (0, next - n.Y)));
            next += Size(n) + gap;
        }
        Shift(a, moves);
    }

    /// <summary>Da a los iconos la escala de uno de ellos, o la normal si no se indica. Cada uno conserva su centro.</summary>
    public static void SameSize(Architecture a, IEnumerable<string> ids, Node? model)
    {
        var scale = model is null ? 1 : Geometry.Scale(model);
        foreach (var n in ids.Select(a.Find).OfType<Node>().Where(n => !AutoLayout.IsContainer(n)).ToList())
        {
            Geometry.WithLinks(a, a.Links.Where(l => l.From == n.Id || l.To == n.Id), () =>
            {
                var before = Center(n);
                (n.W, n.H) = Geometry.Scaled(n, scale);
                var after = Center(n);
                n.X += before.X - after.X;
                n.Y += before.Y - after.Y;
            });
            Geometry.FitAncestors(a, n);
        }
    }

    private static void Shift(Architecture a, IEnumerable<(Node Node, (double X, double Y) By)> moves)
    {
        var list = moves.ToList();
        foreach (var (n, by) in list)
            Geometry.Move(a, n, by.X, by.Y, AnnotationGeometry.Inside(a, n));
        foreach (var (n, _) in list)
            Geometry.FitAncestors(a, n);
        Geometry.TidyLinks(a, [.. list.SelectMany(x => Geometry.Descendants(a, x.Node).Append(x.Node)).Select(n => n.Id)]);
    }

    /// <summary>
    /// Corrige un desplazamiento para que el elemento coincida con otro cercano o, si no hay ninguno, con la cuadrícula.
    /// </summary>
    /// <param name="moving">Todo lo que se mueve: no sirve de referencia.</param>
    public static (double Dx, double Dy, List<Guide> Guides) Snap(
        Architecture a,
        Node n,
        IReadOnlySet<string> moving,
        double dx,
        double dy,
        double tolerance,
        bool grid
    )
    {
        var container = AutoLayout.IsContainer(n);
        // Iconos con iconos y contenedores con contenedores: lo demás coincide por casualidad.
        var others = a.Nodes.Where(o => !moving.Contains(o.Id) && AutoLayout.IsContainer(o) == container && !Around(a, n, o)).ToList();
        static double[] Xs(Node o) => AutoLayout.IsContainer(o) ? [o.X, Center(o).X, o.X + o.W] : [Center(o).X];
        static double[] Ys(Node o) => AutoLayout.IsContainer(o) ? [o.Y, Center(o).Y, o.Y + o.H] : [Center(o).Y];

        static (double By, double At, Node Other)? Best(double[] mine, double by, IEnumerable<(Node Other, double[] Lines)> theirs, double tolerance)
        {
            (double By, double At, Node Other)? best = null;
            foreach (var (other, lines) in theirs)
                for (var i = 0; i < lines.Length; i++)
                for (var k = 0; k < mine.Length; k++)
                {
                    // Centro con centro y borde con borde.
                    if (i == 1 != (k == 1))
                        continue;
                    var fix = lines[i] - mine[k];
                    if (Math.Abs(fix - by) <= tolerance && (best is not { } b || Math.Abs(fix - by) < Math.Abs(b.By - by)))
                        best = (fix, lines[i], other);
                }
            return best;
        }

        var toGrid = ToGrid(n, dx, dy);
        var sx = Best(Xs(n), dx, others.Select(o => (o, Xs(o))), tolerance);
        var sy = Best(Ys(n), dy, others.Select(o => (o, Ys(o))), tolerance);
        var (rx, ry) = (sx?.By ?? (grid ? toGrid.X : dx), sy?.By ?? (grid ? toGrid.Y : dy));
        var guides = new List<Guide>();
        if (sx is { } v)
            guides.Add(new(v.At, Math.Min(n.Y + ry, v.Other.Y), v.At, Math.Max(n.Y + ry + n.H, v.Other.Y + v.Other.H)));
        if (sy is { } h)
            guides.Add(new(Math.Min(n.X + rx, h.Other.X), h.At, Math.Max(n.X + rx + n.W, h.Other.X + h.Other.W), h.At));
        return (rx, ry, guides);
    }

    private static bool Around(Architecture a, Node n, Node container)
    {
        for (var p = a.Find(n.Parent); p is not null; p = a.Find(p.Parent))
            if (p == container)
                return true;
        return false;
    }
}
