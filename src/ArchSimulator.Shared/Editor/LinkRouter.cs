using ArchSimulator.Core.Model;
using P = (double X, double Y);

namespace ArchSimulator.Shared.Editor;

/// <summary>
/// Trazado de «Líneas limpias»: horizontal y vertical, rodeando iconos y textos.
/// Busca el camino más barato (A*) sobre una rejilla que pasa por el centro de los iconos y por los pasillos entre ellos.
/// </summary>
public static class LinkRouter
{
    private const double Step = 10,
        Margin = 4,
        Corridor = 12,
        Border = 60;

    // Costes en píxeles equivalentes: cuánto rodeo compensa evitar cada cosa.
    private const double Turn = 45,
        Cross = 25,
        Overlap = 400,
        OnText = 8,
        OnFrame = 3;

    /// <summary>Las que el usuario no ha trazado a mano. Los lados que haya elegido se respetan.</summary>
    public static bool IsAutomatic(Link l) => l.Route is null or { Shape: LinkShape.Curve, Bends.Count: 0 };

    /// <summary>Vértices de cada línea automática. Falta la que no tiene camino posible.</summary>
    public static Dictionary<string, List<P>> Route(Architecture a, IEnumerable<Link> links) =>
        Steps(a, links).Where(s => s.Path is not null).ToDictionary(s => s.Link.Id, s => s.Path!);

    /// <summary>Lo mismo, línea a línea: quien dibuja puede repartir el trabajo para no bloquear la pantalla.</summary>
    public static IEnumerable<(Link Link, List<P>? Path)> Steps(Architecture a, IEnumerable<Link> links)
    {
        var todo = links
            .Where(IsAutomatic)
            .Select(l => (Link: l, From: a.Find(l.From), To: a.Find(l.To)))
            .Where(t => t.From is not null && t.To is not null && t.From != t.To)
            .Select(t => (t.Link, From: t.From!, To: t.To!))
            // Las cortas primero: tienen menos alternativas. El identificador hace que el resultado sea siempre el mismo.
            .OrderBy(t => Math.Abs(Geometry.Center(t.From).X - Geometry.Center(t.To).X) + Math.Abs(Geometry.Center(t.From).Y - Geometry.Center(t.To).Y))
            .ThenBy(t => t.Link.Id, StringComparer.Ordinal)
            .ToList();
        if (todo.Count == 0)
            yield break;
        var field = new Field(a, todo.SelectMany(t => new[] { (t.From, t.Link.Route?.Start), (t.To, t.Link.Route?.End) }));
        foreach (var (link, from, to) in todo)
            yield return (link, field.Find(from, link.Route?.Start, to, link.Route?.End));
    }

    /// <summary>Punto para el texto: el centro del tramo más largo.</summary>
    public static P LabelAt(List<P> path)
    {
        var (u, v) = path.Zip(path.Skip(1)).MaxBy(s => Length(s.First, s.Second));
        return ((u.X + v.X) / 2, (u.Y + v.Y) / 2);
    }

    /// <summary>Los mismos vértices, con las esquinas redondeadas, en el formato de <see cref="LinkPath"/>.</summary>
    public static List<List<P>> Rounded(List<P> path)
    {
        const double radius = 7;
        List<P> c = [path[0]];
        void Line(P to)
        {
            var from = c[^1];
            c.AddRange([
                (from.X + (to.X - from.X) / 3, from.Y + (to.Y - from.Y) / 3),
                (from.X + (to.X - from.X) * 2 / 3, from.Y + (to.Y - from.Y) * 2 / 3),
                to,
            ]);
        }
        for (var i = 1; i < path.Count - 1; i++)
        {
            var (before, at, after) = (path[i - 1], path[i], path[i + 1]);
            double inside = Math.Min(radius, Length(before, at) / 2),
                outside = Math.Min(radius, Length(at, after) / 2);
            Line(Toward(at, before, inside));
            c.AddRange([at, at, Toward(at, after, outside)]);
        }
        Line(path[^1]);
        return [c];
    }

    private static double Length(P a, P b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    private static P Toward(P from, P to, double d)
    {
        var len = Length(from, to);
        return len == 0 ? from : (from.X + (to.X - from.X) * d / len, from.Y + (to.Y - from.Y) * d / len);
    }

    private enum Side
    {
        Left,
        Right,
        Top,
        Bottom,
    }

    /// <summary>Sitio por el que una línea entra o sale: punto de la rejilla fuera del elemento y punto donde lo toca.</summary>
    private readonly record struct Port(int Cell, bool Vertical, double Cost, P Touch, (string, Side, int) Key);

    /// <summary>Rejilla, obstáculos y líneas ya trazadas.</summary>
    private sealed class Field
    {
        private readonly double[] _xs,
            _ys;
        private readonly int _nx,
            _ny;
        private readonly bool[] _blocked;

        // Encarecen pasar por el punto en cada sentido: textos de cabecera y marcos de contenedor.
        private readonly float[] _slowH,
            _slowV;

        // Tramo que sale de cada punto hacia la derecha o hacia abajo, y puntos por los que pasa alguna línea.
        private readonly bool[] _usedH,
            _usedV,
            _touched;
        private readonly Dictionary<(string, Side), List<double>> _ports = [];
        private readonly HashSet<string> _containers;
        private readonly Dictionary<string, string?> _parents;

        // Estado de la búsqueda: punto y sentido de llegada. La marca evita vaciar las tablas en cada línea.
        private readonly double[] _cost;
        private readonly int[] _from,
            _seen,
            _goal;
        private int _run;

        public Field(Architecture a, IEnumerable<(Node Node, LinkAnchor? Anchor)> ends)
        {
            var icons = a.Nodes.Where(n => !AutoLayout.IsContainer(n)).ToList();
            var boxes = a.Nodes.Where(AutoLayout.IsContainer).ToList();
            _containers = [.. boxes.Select(n => n.Id)];
            _parents = a.Nodes.ToDictionary(n => n.Id, n => n.Parent);
            var chosen = ends.Where(e => e.Anchor is not null).Select(e => LinkPath.Point(e.Node, e.Anchor!)).ToList();
            _xs = Axis(
                [.. chosen.Select(p => p.X), .. icons.Select(n => n.X + n.W / 2)],
                [.. icons.SelectMany(n => new[] { n.X - Corridor, n.X + n.W + Corridor }), .. boxes.SelectMany(n => new[] { n.X - Step, n.X + n.W + Step })]
            );
            _ys = Axis(
                [.. chosen.Select(p => p.Y), .. icons.Select(n => n.Y + Geometry.PortY(n.H, AutoLayout.TextSize(n)))],
                [.. icons.SelectMany(n => new[] { n.Y - Corridor, n.Y + n.H + Corridor }), .. boxes.SelectMany(n => new[] { n.Y - Step, n.Y + n.H + Step })]
            );
            (_nx, _ny) = (_xs.Length, _ys.Length);
            var size = _nx * _ny;
            _blocked = new bool[size];
            _slowH = new float[size];
            _slowV = new float[size];
            _usedH = new bool[size];
            _usedV = new bool[size];
            _touched = new bool[size];
            _cost = new double[size * 2];
            _from = new int[size * 2];
            _seen = new int[size * 2];
            _goal = new int[size * 2];
            foreach (var n in icons)
                Each(n.X - Margin, n.Y - Margin, n.X + n.W + Margin, n.Y + n.H + Margin, i => _blocked[i] = true);
            foreach (var n in boxes)
            {
                var text = AutoLayout.TextSize(n) / TextStyle.DefaultSize;
                var detail = n.Get("addressSpace") ?? n.Get("prefix") ?? n.Get("region");
                void Slow(double x0, double y0, double x1, double y1, double h, double v) => Each(x0, y0, x1, y1, i =>
                    {
                        _slowH[i] += (float)h;
                        _slowV[i] += (float)v;
                    });
                var head = n.Y + 12 + 14 * text;
                Slow(n.X, n.Y, Math.Min(n.X + n.W, n.X + 36 + n.Name.Length * 7.2 * text), head, OnText, OnText);
                if (detail is not null)
                    Slow(Math.Max(n.X, n.X + n.W - 14 - detail.Length * 6.4 * text), n.Y, n.X + n.W, head, OnText, OnText);
                Slow(n.X, n.Y - 4, n.X + n.W, n.Y + 4, OnFrame, 0);
                Slow(n.X, n.Y + n.H - 4, n.X + n.W, n.Y + n.H + 4, OnFrame, 0);
                Slow(n.X - 4, n.Y, n.X + 4, n.Y + n.H, 0, OnFrame);
                Slow(n.X + n.W - 4, n.Y, n.X + n.W + 4, n.Y + n.H, 0, OnFrame);
            }
        }

        /// <summary>Coordenadas de un eje: las obligatorias, las convenientes si no quedan pegadas a otra, y relleno entre ellas.</summary>
        private static double[] Axis(List<double> exact, List<double> useful)
        {
            var set = new SortedSet<double>();
            foreach (var v in exact)
                if (set.GetViewBetween(v - 1, v + 1).Count == 0)
                    set.Add(v);
            foreach (var v in useful)
                if (set.GetViewBetween(v - 5, v + 5).Count == 0)
                    set.Add(v);
            if (set.Count == 0)
                return [0];
            set.Add(set.Min - Border);
            set.Add(set.Max + Border);
            var all = new List<double>();
            foreach (var v in set)
            {
                if (all.Count > 0)
                {
                    var last = all[^1];
                    var parts = (int)((v - last) / Step);
                    for (var i = 1; i < parts; i++)
                        all.Add(last + (v - last) * i / parts);
                }
                all.Add(v);
            }
            return [.. all];
        }

        private static int FirstAtLeast(double[] axis, double v)
        {
            var i = Array.BinarySearch(axis, v);
            return i >= 0 ? i : ~i;
        }

        private void Each(double x0, double y0, double x1, double y1, Action<int> act)
        {
            for (var j = FirstAtLeast(_ys, y0); j < _ny && _ys[j] <= y1; j++)
            for (var i = FirstAtLeast(_xs, x0); i < _nx && _xs[i] <= x1; i++)
                act(j * _nx + i);
        }

        private bool IsInside(Node n, Node container)
        {
            for (var p = n.Parent; p is not null; p = _parents.GetValueOrDefault(p))
                if (p == container.Id)
                    return true;
            return false;
        }

        private List<Port> Ports(Node n, LinkAnchor? anchor, Node other)
        {
            var ports = new List<Port>();
            var container = _containers.Contains(n.Id);
            // Desde dentro de un contenedor, su borde se alcanza por la cara interior.
            var inner = container && IsInside(other, n);
            var box = LinkPath.Box(n);
            var icon = Geometry.IconSize(n.H, AutoLayout.TextSize(n));
            P? fixedAt = anchor is null ? null : LinkPath.Point(n, anchor);
            foreach (var side in Enum.GetValues<Side>())
            {
                if (anchor is not null && side != SideOf(anchor))
                    continue;
                var vertical = side is Side.Top or Side.Bottom;
                var (along, across) = vertical ? (_xs, _ys) : (_ys, _xs);
                // Franja del lado por la que se puede entrar sin pisar el nombre.
                var (lo, hi) =
                    vertical ? (box.X + 6, box.X + box.W - 6)
                    : container ? (n.Y + 6, n.Y + n.H - 6)
                    : (n.Y + 8, n.Y + 8 + icon);
                var center =
                    vertical ? n.X + n.W / 2
                    : container ? n.Y + n.H / 2
                    : n.Y + Geometry.PortY(n.H, AutoLayout.TextSize(n));
                if (fixedAt is { } f)
                    lo = hi = center = vertical ? f.X : f.Y;
                var edge = side switch
                {
                    Side.Left => n.X,
                    Side.Right => n.X + n.W,
                    Side.Top => n.Y,
                    _ => n.Y + n.H,
                };
                var outward = side is Side.Right or Side.Bottom ? 1 : -1;
                var way = inner ? -outward : outward;
                var k = way > 0 ? FirstAtLeast(across, edge + Margin + .01) : FirstAtLeast(across, edge - Margin) - 1;
                if (k < 0 || k >= across.Length)
                    continue;
                var touch = side switch
                {
                    Side.Left => box.X,
                    Side.Right => box.X + box.W,
                    _ => edge,
                };
                var taken = _ports.GetValueOrDefault((n.Id, side));
                for (var i = FirstAtLeast(along, lo - 1); i < along.Length && along[i] <= hi + 1; i++)
                {
                    var cell = vertical ? k * _nx + i : i * _nx + k;
                    if (_blocked[cell])
                        continue;
                    var cost = Math.Abs(along[i] - center) * (container ? .05 : .6);
                    foreach (var t in taken ?? [])
                        cost +=
                            Math.Abs(t - along[i]) < 5 ? Overlap
                            : Math.Abs(t - along[i]) < 13 ? 12
                            : 0;
                    ports.Add(new(cell, vertical, cost, vertical ? (along[i], touch) : (touch, along[i]), (n.Id, side, i)));
                }
            }
            return ports;
        }

        private static Side SideOf(LinkAnchor a) =>
            a.X <= 0 ? Side.Left
            : a.X >= 1 ? Side.Right
            : a.Y <= 0 ? Side.Top
            : Side.Bottom;

        public List<P>? Find(Node from, LinkAnchor? start, Node to, LinkAnchor? end)
        {
            var exits = Ports(from, start, to);
            var entries = Ports(to, end, from);
            if (exits.Count == 0 || entries.Count == 0)
                return null;
            _run++;
            var goals = new Dictionary<int, Port>();
            foreach (var p in entries)
            {
                var s = State(p);
                if (!goals.TryGetValue(s, out var old) || p.Cost < old.Cost)
                    goals[s] = p;
                _goal[s] = _run;
            }
            // Caja de los destinos: la distancia hasta ella nunca exagera lo que falta.
            double gx0 = entries.Min(p => _xs[p.Cell % _nx]),
                gx1 = entries.Max(p => _xs[p.Cell % _nx]),
                gy0 = entries.Min(p => _ys[p.Cell / _nx]),
                gy1 = entries.Max(p => _ys[p.Cell / _nx]);
            double Left(int cell)
            {
                double x = _xs[cell % _nx],
                    y = _ys[cell / _nx];
                double dx = Math.Max(0, Math.Max(gx0 - x, x - gx1)),
                    dy = Math.Max(0, Math.Max(gy0 - y, y - gy1));
                // Si faltan los dos ejes habrá al menos un giro. Exagerar un poco ahorra búsqueda a cambio de algún rodeo mínimo.
                return (dx + dy) * 1.15 + (dx > 0 && dy > 0 ? Turn : 0);
            }
            var queue = new PriorityQueue<(int State, double Cost), double>();
            void Reach(int state, double cost, int previous)
            {
                if (_seen[state] == _run && _cost[state] <= cost)
                    return;
                _seen[state] = _run;
                _cost[state] = cost;
                _from[state] = previous;
                queue.Enqueue((state, cost), cost + Left(state >> 1));
            }
            var origin = new Dictionary<int, Port>();
            foreach (var p in exits.OrderByDescending(p => p.Cost))
            {
                origin[State(p)] = p;
                Reach(State(p), p.Cost, -1);
            }
            var (best, last) = (double.MaxValue, -1);
            while (queue.TryDequeue(out var item, out var estimate) && estimate < best)
            {
                var (state, cost) = item;
                if (cost > _cost[state])
                    continue;
                if (_goal[state] == _run && cost + goals[state].Cost < best)
                    (best, last) = (cost + goals[state].Cost, state);
                var (cell, vertical) = (state >> 1, (state & 1) == 1);
                int i = cell % _nx,
                    j = cell / _nx;
                // Girar donde ya pasa otra línea haría parecer que se unen.
                Reach(state ^ 1, cost + Turn + (_touched[cell] ? Overlap : 0), state);
                if (vertical)
                {
                    if (j > 0)
                        Go(cell - _nx, _ys[j] - _ys[j - 1], _usedV[cell - _nx], _slowV);
                    if (j < _ny - 1)
                        Go(cell + _nx, _ys[j + 1] - _ys[j], _usedV[cell], _slowV);
                }
                else
                {
                    if (i > 0)
                        Go(cell - 1, _xs[i] - _xs[i - 1], _usedH[cell - 1], _slowH);
                    if (i < _nx - 1)
                        Go(cell + 1, _xs[i + 1] - _xs[i], _usedH[cell], _slowH);
                }

                void Go(int next, double length, bool used, float[] slow)
                {
                    if (!_blocked[next])
                        Reach((next << 1) | (state & 1), cost + length * (1 + slow[next]) + (used ? Overlap : 0) + (_touched[next] ? Cross : 0), state);
                }
            }
            if (last < 0)
                return null;
            var cells = new List<int>();
            var first = last;
            for (var s = last; s >= 0; s = _from[s])
            {
                if (cells.Count == 0 || cells[^1] != s >> 1)
                    cells.Add(s >> 1);
                first = s;
            }
            cells.Reverse();
            var (exit, entry) = (origin[first], goals[last]);
            Occupy(cells);
            foreach (var p in new[] { exit, entry })
            {
                var key = (p.Key.Item1, p.Key.Item2);
                if (!_ports.TryGetValue(key, out var list))
                    _ports[key] = list = [];
                list.Add(p.Vertical ? p.Touch.X : p.Touch.Y);
            }
            return Corners([exit.Touch, .. cells.Select(c => (_xs[c % _nx], _ys[c / _nx])), entry.Touch]);
        }

        private static int State(Port p) => (p.Cell << 1) | (p.Vertical ? 1 : 0);

        private void Occupy(List<int> cells)
        {
            _touched[cells[0]] = true;
            for (var i = 1; i < cells.Count; i++)
            {
                _touched[cells[i]] = true;
                var least = Math.Min(cells[i - 1], cells[i]);
                if (Math.Abs(cells[i] - cells[i - 1]) == 1)
                    _usedH[least] = true;
                else
                    _usedV[least] = true;
            }
        }

        /// <summary>Quita los puntos intermedios de cada tramo recto.</summary>
        private static List<P> Corners(List<P> pts)
        {
            List<P> path = [pts[0]];
            for (var i = 1; i < pts.Count; i++)
            {
                if (path.Count > 1 && (Same(path[^2].X, path[^1].X, pts[i].X) || Same(path[^2].Y, path[^1].Y, pts[i].Y)))
                    path[^1] = pts[i];
                else if (Length(path[^1], pts[i]) > .01)
                    path.Add(pts[i]);
            }
            return path;
            static bool Same(double a, double b, double c) => Math.Abs(a - b) < .01 && Math.Abs(b - c) < .01;
        }
    }
}
