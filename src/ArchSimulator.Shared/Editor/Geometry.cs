using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Shared.Editor;

/// <summary>Bordes que se arrastran para cambiar el tamaño. Una esquina son dos.</summary>
[Flags]
public enum Edge
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
}

/// <summary>Posición, tamaño y contención de los elementos en el lienzo.</summary>
public static class Geometry
{
    public static bool Contains(Node n, double x, double y) => x >= n.X && x <= n.X + n.W && y >= n.Y && y <= n.Y + n.H;

    public static int Depth(Architecture a, Node n)
    {
        var d = 0;
        for (var p = a.Find(n.Parent); p is not null; p = a.Find(p.Parent))
            d++;
        return d;
    }

    public static IEnumerable<Node> Descendants(Architecture a, Node n)
    {
        foreach (var c in a.Nodes.Where(c => c.Parent == n.Id).ToList())
        {
            yield return c;
            foreach (var g in Descendants(a, c))
                yield return g;
        }
    }

    /// <summary>De atrás adelante: cada contenedor seguido de lo que tiene dentro. Entre hermanos manda el orden de la lista.</summary>
    public static List<Node> PaintOrder(Architecture a)
    {
        var ids = a.Nodes.Select(n => n.Id).ToHashSet();
        var kids = a.Nodes.ToLookup(n => n.Parent is { } p && ids.Contains(p) ? p : null);
        var order = new List<Node>(a.Nodes.Count);
        void Add(string? parent)
        {
            foreach (var n in kids[parent])
            {
                order.Add(n);
                Add(n.Id);
            }
        }
        Add(null);
        return order;
    }

    public static void Stack(Architecture a, string id, bool front)
    {
        if (a.Find(id) is { } n)
        {
            a.Nodes.Remove(n);
            a.Nodes.Insert(front ? a.Nodes.Count : 0, n);
        }
        else if (a.Annotations.FirstOrDefault(x => x.Id == id) is { } note)
        {
            note.Behind = !front;
            // El orden de los pasos es su número.
            if (note.Kind == AnnotationKind.Step)
                return;
            a.Annotations.Remove(note);
            a.Annotations.Insert(front ? a.Annotations.Count : 0, note);
        }
    }

    /// <summary>Un contenedor que solo agrupa se dibuja detrás de los hermanos sobre los que se coloca.</summary>
    public static void SendBehindCovered(Architecture a, Node n)
    {
        if (ServiceCatalog.Find(n.Service)?.IsGroup != true)
            return;
        var first = a.Nodes.FindIndex(s =>
            s != n && s.Parent == n.Parent && AutoLayout.IsContainer(s) && s.W * s.H < n.W * n.H && Contains(n, s.X + s.W / 2, s.Y + s.H / 2)
        );
        if (first < 0 || first > a.Nodes.IndexOf(n))
            return;
        a.Nodes.Remove(n);
        a.Nodes.Insert(first, n);
    }

    /// <summary>Contenedor más interno bajo el punto que admite el servicio.</summary>
    public static Node? DropTarget(Architecture a, string service, double x, double y, params IEnumerable<Node> moving)
    {
        var skip = moving.SelectMany(m => Descendants(a, m).Append(m)).ToHashSet();
        return a
            .Nodes.Where(n =>
                (AutoLayout.IsContainer(n) || Expandable(n)) && !skip.Contains(n) && Contains(n, x, y) && ServiceCatalog.CanContain(n.Service, service)
            )
            .OrderByDescending(n => Depth(a, n))
            .ThenBy(n => n.W * n.H)
            .FirstOrDefault();
    }

    public static void Move(Architecture a, Node n, double dx, double dy, IEnumerable<Annotation>? carried = null) => Move(a, [n], dx, dy, carried);

    /// <summary>Mueve varios elementos con su contenido y las curvas de sus líneas.</summary>
    /// <param name="roots">Ninguno puede estar dentro de otro.</param>
    public static void Move(Architecture a, IEnumerable<Node> roots, double dx, double dy, IEnumerable<Annotation>? carried = null)
    {
        foreach (var x in carried ?? [])
            x.Shift(dx, dy);
        var moved = roots.SelectMany(n => Descendants(a, n).Append(n)).ToList();
        var ids = moved.Select(c => c.Id).ToHashSet();
        WithLinks(a, a.Links.Where(l => ids.Contains(l.From) != ids.Contains(l.To)), () =>
        {
            foreach (var c in moved)
            {
                c.X += dx;
                c.Y += dy;
            }
        });
        // Una línea con los dos extremos dentro de lo que se mueve conserva su forma.
        foreach (var l in a.Links.Where(l => l.Route is { Bends.Count: > 0 } && ids.Contains(l.From) && ids.Contains(l.To)))
            l.Route = l.Route! with { Bends = [.. l.Route.Bends.Select(b => new LinkBend(b.X + dx, b.Y + dy))] };
    }

    /// <summary>Cambia elementos de sitio o de tamaño y adapta las líneas de ángulos rectos hechas a mano que llegan a ellos.</summary>
    public static void WithLinks(Architecture a, IEnumerable<Link> links, Action change)
    {
        var before = links
            .Where(LinkPath.Squared)
            .Select(l => (Link: l, From: a.Find(l.From), To: a.Find(l.To)))
            .Where(x => x.From is not null && x.To is not null)
            .Select(x =>
                (x.Link, From: x.From!, To: x.To!, Way: LinkPath.Corners(LinkPath.Legs(x.From!, x.To!, x.Link.Route)), Old: Tips(x.Link, x.From!, x.To!))
            )
            .ToList();
        change();
        foreach (var x in before.Where(x => x.Way.Count > 1))
        {
            var now = Tips(x.Link, x.From, x.To);
            (double, double) start = (now.Start.X - x.Old.Start.X, now.Start.Y - x.Old.Start.Y),
                end = (now.End.X - x.Old.End.X, now.End.Y - x.Old.End.Y);
            if (start != (0, 0) || end != (0, 0))
                x.Link.Route = LinkPath.Follow(x.From, x.To, x.Link.Route!, x.Way, (start, end));
        }

        static ((double X, double Y) Start, (double X, double Y) End) Tips(Link l, Node from, Node to) =>
            (l.Route!.Start is { } s ? LinkPath.Point(from, s) : Center(from), l.Route.End is { } e ? LinkPath.Point(to, e) : Center(to));
    }

    /// <summary>Al soltar: quita los picos de las líneas que llegan a estos elementos.</summary>
    public static void TidyLinks(Architecture a, IReadOnlyCollection<string> ids)
    {
        foreach (var l in a.Links.Where(l => LinkPath.Squared(l) && (ids.Contains(l.From) || ids.Contains(l.To))))
            if (a.Find(l.From) is { } from && a.Find(l.To) is { } to)
                l.Route = LinkPath.Tidy(from, to, l.Route!);
    }

    private static IEnumerable<Link> LinksOf(Architecture a, Node n) => a.Links.Where(l => l.From == n.Id || l.To == n.Id);

    /// <summary>Servicio que se abre para ver lo que ejecuta: AKS y Container Apps.</summary>
    public static bool Expandable(Node n) => ServiceCatalog.Find(n.Service)?.Expandable == true;

    /// <summary>Lo que ejecuta: pods o aplicaciones.</summary>
    public static string? ChildOf(Node host) => Expandable(host) ? ServiceCatalog.All.FirstOrDefault(s => s.Parents is [var p] && p == host.Service)?.Id : null;

    public const double OpenW = 320,
        OpenH = 190;

    /// <summary>Abre un servicio dibujado como icono y aparta lo que tiene a la derecha y debajo.</summary>
    public static void Open(Architecture a, Node n)
    {
        if (!Expandable(n) || n.Open)
            return;
        double w = n.W,
            h = n.H;
        n.Open = true;
        n.W = Math.Max(OpenW, AutoLayout.TitleWidth(n));
        n.H = OpenH;
        MakeRoom(a, n, w, h);
    }

    /// <summary>Vuelve a dibujar como icono un servicio vacío.</summary>
    public static void Close(Architecture a, Node n)
    {
        if (!Expandable(n) || a.Nodes.Any(c => c.Parent == n.Id))
            return;
        n.Open = false;
        (n.W, n.H) = BaseSize(AutoLayout.TextSize(n));
    }

    /// <summary>Un elemento ha crecido: sus vecinos se apartan lo mismo, y así con cada contenedor que lo rodea.</summary>
    private static void MakeRoom(Architecture a, Node n, double oldW, double oldH)
    {
        double dx = Math.Max(0, n.W - oldW),
            dy = Math.Max(0, n.H - oldH);
        foreach (var s in a.Nodes.Where(s => s != n && s.Parent == n.Parent).ToList())
            if (s.X >= n.X + oldW)
                Move(a, s, dx, 0);
            else if (s.Y >= n.Y + oldH)
                Move(a, s, 0, dy);
        if (a.Find(n.Parent) is not { } p)
            return;
        double pw = p.W,
            ph = p.H;
        foreach (var s in a.Nodes.Where(s => s.Parent == p.Id))
        {
            p.W = Math.Max(p.W, s.X + s.W + AutoLayout.Pad - p.X);
            p.H = Math.Max(p.H, s.Y + s.H + AutoLayout.Pad - p.Y);
        }
        MakeRoom(a, p, pw, ph);
    }

    /// <summary>Mete un elemento en un servicio abierto, en el primer hueco libre.</summary>
    public static void PutInside(Architecture a, Node host, Node n)
    {
        Open(a, host);
        var others = a.Nodes.Where(c => c.Parent == host.Id && c != n).ToList();
        double x = host.X + AutoLayout.Pad,
            y = host.Y + AutoLayout.Header(host);
        while (others.Find(o => o.X < x + n.W && x < o.X + o.W && o.Y < y + n.H && y < o.Y + o.H) is { } hit)
        {
            x = hit.X + hit.W + 12;
            if (x + n.W > host.X + host.W - 8)
                (x, y) = (host.X + AutoLayout.Pad, y + 12);
        }
        n.Parent = host.Id;
        Move(a, n, x - n.X, y - n.Y);
        double w = host.W,
            h = host.H;
        host.W = Math.Max(w, n.X + n.W + AutoLayout.Pad - host.X);
        host.H = Math.Max(h, n.Y + n.H + AutoLayout.Pad - host.Y);
        MakeRoom(a, host, w, h);
    }

    /// <summary>Punto desde el que se arrastra una conexión. Los contenedores que solo agrupan no tienen.</summary>
    public static (double X, double Y)? Port(Node n) =>
        !AutoLayout.IsContainer(n) ? (n.X + n.W, n.Y + PortY(n.H, AutoLayout.TextSize(n)))
        : ServiceCatalog.Find(n.Service)?.IsHost == true ? (n.X + n.W, n.Y + n.H / 2)
        : null;

    /// <summary>Cuánto crecen las zonas que se pulsan: un dedo es menos preciso que un ratón o un lápiz.</summary>
    public static double Reach(string pointerType) => pointerType == "touch" ? 2.2 : 1;

    /// <summary>El punto de conexión está bajo el puntero. Hacia dentro crece menos, para poder mover los elementos pequeños.</summary>
    public static bool OnPort(Node n, double x, double y, double reach)
    {
        const double size = 14;
        if (Port(n) is not { } p)
            return false;
        var inside = Math.Min(size * reach, Math.Max(size, n.W / 3));
        return x > p.X - inside && x < p.X + size * reach && Math.Abs(y - p.Y) < size * reach;
    }

    /// <summary>Coloca un elemento nuevo en el hueco libre más cercano a otro, sin mover nada.</summary>
    public static void PlaceNear(Architecture a, Node n, Node near)
    {
        const double step = AutoLayout.Gap;
        var inside = new HashSet<Node>();
        for (var p = a.Find(n.Parent); p is not null && inside.Add(p); )
            p = a.Find(p.Parent);
        var busy = a.Nodes.Where(x => x != n && !inside.Contains(x)).ToList();
        var host = a.Find(n.Parent);
        var best = (Score: double.MaxValue, X: a.Nodes.Where(x => x != n).Max(x => x.X + x.W) + step, Y: near.Y);
        for (var i = -40; i <= 40; i++)
        {
            for (var j = -40; j <= 40; j++)
            {
                var (x, y) = (near.X + i * step, near.Y + j * step);
                // Agrandar el contenedor cuesta más que alejarse un poco.
                var fits =
                    host is null
                    || x >= host.X + 12 && y >= host.Y + AutoLayout.Header(host) && x + n.W <= host.X + host.W - 12 && y + n.H <= host.Y + host.H - 12;
                var score = Math.Abs(i) + Math.Abs(j) + (fits ? 0 : 60);
                if (score < best.Score && !busy.Any(b => x < b.X + b.W + 12 && b.X < x + n.W + 12 && y < b.Y + b.H + 12 && b.Y < y + n.H + 12))
                    best = (score, x, y);
            }
        }
        (n.X, n.Y) = (best.X, best.Y);
        FitAncestors(a, n);
    }

    public static void FitAncestors(Architecture a, Node n)
    {
        for (var (c, p) = (n, a.Find(n.Parent)); p is not null; (c, p) = (p, a.Find(p.Parent)))
        {
            var x = Math.Min(p.X, c.X - AutoLayout.Pad);
            var y = Math.Min(p.Y, c.Y - AutoLayout.Header(p));
            p.W = Math.Max(p.X + p.W, c.X + c.W + AutoLayout.Pad) - x;
            p.H = Math.Max(p.Y + p.H, c.Y + c.H + AutoLayout.Pad) - y;
            p.X = x;
            p.Y = y;
        }
    }

    public const double MinScale = .8,
        MaxScale = 4;

    /// <summary>Lado del icono: lo que queda del nodo tras el margen y las dos líneas de texto.</summary>
    public static double IconSize(double h, double text) => Math.Max(16, h - 8 - 3 * text);

    /// <summary>Altura del centro del icono, donde está el punto de conexión.</summary>
    public static double PortY(double h, double text) => 8 + IconSize(h, text) / 2;

    /// <summary>Lado de la zona visible de la esquina inferior derecha.</summary>
    public const double GripSize = 18;

    /// <summary>Cuánto se separa el puntero de un borde y de una esquina. En elementos pequeños, menos: hay que poder moverlos.</summary>
    /// <param name="unit">Lo que mide en el diagrama un píxel de la pantalla.</param>
    public static (double Side, double Corner) EdgeReach(double w, double h, double unit)
    {
        var small = Math.Min(w, h);
        return (Math.Min(6 * unit, small / 6), Math.Min(10 * unit, small / 5));
    }

    /// <summary>Borde o esquina que hay en un punto.</summary>
    public static Edge EdgeAt(Node n, double x, double y, double unit)
    {
        var (side, corner) = EdgeReach(n.W, n.H, unit);
        double left = x - n.X,
            top = y - n.Y,
            right = left - n.W,
            bottom = top - n.H;
        if (right > -GripSize && bottom > -GripSize && right <= corner && bottom <= corner)
            return Edge.Right | Edge.Bottom;
        Edge Near(double reach) =>
            (
                Math.Abs(left) <= reach ? Edge.Left
                : Math.Abs(right) <= reach ? Edge.Right
                : Edge.None
            )
            | (
                Math.Abs(top) <= reach ? Edge.Top
                : Math.Abs(bottom) <= reach ? Edge.Bottom
                : Edge.None
            );
        var at = Near(corner);
        if ((at & (Edge.Left | Edge.Right)) != 0 && (at & (Edge.Top | Edge.Bottom)) != 0)
            return at;
        return left < -side || top < -side || right > side || bottom > side ? Edge.None : Near(side);
    }

    /// <summary>Lleva los bordes indicados hasta el punto; el opuesto no se mueve. Los iconos mantienen la proporción.</summary>
    public static void Resize(Architecture a, Node n, double x, double y, Edge edge = Edge.Right | Edge.Bottom) =>
        WithLinks(a, LinksOf(a, n), () => SetSize(a, n, x, y, edge));

    private static void SetSize(Architecture a, Node n, double x, double y, Edge edge)
    {
        bool left = edge.HasFlag(Edge.Left),
            top = edge.HasFlag(Edge.Top),
            right = edge.HasFlag(Edge.Right),
            bottom = edge.HasFlag(Edge.Bottom);
        double x0 = n.X,
            y0 = n.Y,
            x1 = n.X + n.W,
            y1 = n.Y + n.H;
        if (!AutoLayout.IsContainer(n))
        {
            var (w, h) = BaseSize(AutoLayout.TextSize(n));
            var across =
                left ? (x1 - x) / w
                : right ? (x - x0) / w
                : double.MinValue;
            var down =
                top ? (y1 - y) / h
                : bottom ? (y - y0) / h
                : double.MinValue;
            var s = Math.Clamp(Math.Max(across, down), MinScale, MaxScale);
            (n.W, n.H) = (w * s, h * s);
            // Desde un lado crece por igual hacia los dos del otro eje.
            n.X =
                left ? x1 - n.W
                : right ? x0
                : (x0 + x1 - n.W) / 2;
            n.Y =
                top ? y1 - n.H
                : bottom ? y0
                : (y0 + y1 - n.H) / 2;
            return;
        }
        // El contenido no se mueve: marca hasta dónde se puede encoger.
        const double MinW = 140,
            MinH = 80,
            Margin = 8;
        var kids = a.Nodes.Where(c => c.Parent == n.Id).ToList();
        if (left)
            x0 = kids.Select(c => c.X - Margin).Append(x1 - MinW).Append(x).Min();
        if (right)
            x1 = kids.Select(c => c.X + c.W + Margin).Append(x0 + MinW).Append(x).Max();
        if (top)
            y0 = kids.Select(c => c.Y - AutoLayout.Header(n)).Append(y1 - MinH).Append(y).Min();
        if (bottom)
            y1 = kids.Select(c => c.Y + c.H + Margin).Append(y0 + MinH).Append(y).Max();
        (n.X, n.Y, n.W, n.H) = (x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Tamaño de un icono sin escalar. Con más texto se ensancha para que el nombre siga cabiendo.</summary>
    private static (double W, double H) BaseSize(double text) =>
        (AutoLayout.NodeW * Math.Max(1, text / TextStyle.DefaultSize), AutoLayout.NodeH + 3 * (text - TextStyle.DefaultSize));

    /// <summary>Cuánto se ha ampliado un icono respecto a su tamaño normal.</summary>
    public static double Scale(Node icon) => Math.Clamp(icon.W / BaseSize(AutoLayout.TextSize(icon)).W, MinScale, MaxScale);

    public static (double W, double H) Scaled(Node icon, double scale)
    {
        var (w, h) = BaseSize(AutoLayout.TextSize(icon));
        return (w * scale, h * scale);
    }

    /// <summary>Cambia el formato y hace sitio al texto: el icono no encoge y el título no tapa el contenido.</summary>
    public static void SetText(Architecture a, Node n, TextStyle? style)
    {
        var before = AutoLayout.TextSize(n);
        style = style?.Clean();
        n.Text = style == new TextStyle() ? null : style;
        var after = AutoLayout.TextSize(n);
        if (before == after)
            return;
        if (AutoLayout.IsContainer(n))
        {
            n.W = Math.Max(n.W, AutoLayout.TitleWidth(n));
            foreach (var c in a.Nodes.Where(c => c.Parent == n.Id).ToList())
                FitAncestors(a, c);
        }
        else
        {
            var width = BaseSize(after).W / BaseSize(before).W;
            n.X -= n.W * (width - 1) / 2;
            n.W *= width;
            n.H += 3 * (after - before);
        }
        FitAncestors(a, n);
    }

    /// <summary>Separación entre el centro del icono y el inicio automático de sus líneas.</summary>
    public static double Reach(Node n) => AutoLayout.IsContainer(n) ? 30 : Math.Max(20, IconSize(n.H, AutoLayout.TextSize(n)) / 2 + 10);

    public static (double X, double Y) Center(Node n) =>
        (n.X + n.W / 2, n.Y + (AutoLayout.IsContainer(n) ? 6 + AutoLayout.TextSize(n) * .75 : PortY(n.H, AutoLayout.TextSize(n)) + 6));
}
