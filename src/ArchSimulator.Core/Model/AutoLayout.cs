using ArchSimulator.Core.Catalog;

namespace ArchSimulator.Core.Model;

/// <summary>Coloca los nodos en filas dentro de cada contenedor. Coordenadas absolutas. Determinista.</summary>
public static class AutoLayout
{
    public const double NodeW = 104,
        NodeH = 84,
        Gap = 24,
        Pad = 20;

    public static double TextSize(Node? n) => n?.Text?.Size ?? TextStyle.DefaultSize;

    /// <summary>Alto reservado al título del contenedor.</summary>
    public static double Header(Node? n) => Math.Max(34, 22 + TextSize(n));

    public static Architecture Arrange(Architecture a)
    {
        // Cada anotación acompaña al elemento que señala o, si no señala nada, al contenedor donde está.
        var owners = a
            .Annotations.Select(x => (Note: x, Owner: a.Find(x.End?.Target) ?? a.Find(x.Start?.Target) ?? Around(a, x)))
            .Where(t => t.Owner is not null)
            .Select(t => (t.Note, Owner: t.Owner!, t.Owner!.X, t.Owner.Y))
            .ToList();
        var kids = a.Nodes.ToLookup(n => a.Find(n.Parent) is null ? null : n.Parent);
        // Las líneas limpias necesitan pasillos entre los iconos.
        var (gap, pad) = a.CleanLines ? (48d, 36d) : (Gap, Pad);
        Size(kids, null, gap, pad, out var pos);
        foreach (var (n, x, y) in pos)
            Shift(kids, n, x, y);
        foreach (var (note, owner, x, y) in owners)
            note.Shift(owner.X - x, owner.Y - y);
        // Los puntos de curva estaban pensados para las posiciones anteriores; la forma y los lados siguen valiendo.
        foreach (var l in a.Links.Where(l => l.Route is { Bends.Count: > 0 }))
            l.Route = (l.Route! with { Bends = [] }).Clean();
        return a;
    }

    private static Node? Around(Architecture a, Annotation x)
    {
        var b = x.Bounds();
        return a.Nodes.Where(n => IsContainer(n) && b.X0 >= n.X && b.Y0 >= n.Y && b.X1 <= n.X + n.W && b.Y1 <= n.Y + n.H).MinBy(n => n.W * n.H);
    }

    /// <summary>¿Se dibuja como contenedor? AKS y Container Apps, solo cuando están abiertos.</summary>
    public static bool IsContainer(Node n) => ServiceCatalog.Find(n.Service) is { IsContainer: true } d && (!d.Expandable || n.Open);

    /// <summary>Calcula tamaños de abajo arriba y posiciones relativas al contenedor.</summary>
    private static (double W, double H) Size(ILookup<string?, Node> kids, Node? parent, double gap, double pad, out List<(Node, double, double)> pos)
    {
        pos = [];
        foreach (var n in kids[parent?.Id].Where(n => kids[n.Id].Any()))
            n.Open |= ServiceCatalog.Find(n.Service)?.Expandable == true;
        var items = kids[parent?.Id].OrderByDescending(IsContainer).ToList();
        foreach (var n in items)
        {
            if (IsContainer(n))
            {
                var (w, h) = Size(kids, n, gap, pad, out var inner);
                foreach (var (c, x, y) in inner)
                {
                    c.X = x;
                    c.Y = y;
                }
                n.W = Math.Max(w, TitleWidth(n));
                n.H = Math.Max(h, 120);
            }
            else if (n.W <= 0 || n.H <= 0)
            {
                n.W = NodeW;
                n.H = NodeH;
            } // conserva el tamaño elegido por el usuario
        }
        var area = items.Sum(n => (n.W + gap) * (n.H + gap));
        var target = Math.Max(items.Count == 0 ? 0 : items.Max(n => n.W), Math.Sqrt(area * 1.9));
        double cx = pad,
            cy = Header(parent) + pad - Pad,
            row = 0,
            maxW = 0;
        foreach (var n in items)
        {
            if (cx > pad && cx + n.W > pad + target)
            {
                cx = pad;
                cy += row + gap;
                row = 0;
            }
            pos.Add((n, cx, cy));
            cx += n.W + gap;
            row = Math.Max(row, n.H);
            maxW = Math.Max(maxW, cx - gap);
        }
        return (maxW + pad, cy + row + pad);
    }

    /// <summary>Ancho para que quepan el nombre y las direcciones en la cabecera.</summary>
    public static double TitleWidth(Node n) =>
        Math.Max(180, (60 + n.Name.Length * 7.2 + (n.Get("addressSpace") ?? n.Get("prefix") ?? "").Length * 6.4) * TextSize(n) / TextStyle.DefaultSize);

    private static void Shift(ILookup<string?, Node> kids, Node n, double x, double y)
    {
        n.X = x;
        n.Y = y;
        foreach (var c in kids[n.Id])
            Shift(kids, c, x + c.X, y + c.Y);
    }
}
