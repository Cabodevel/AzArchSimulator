using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using P = (double X, double Y);

namespace ArchSimulator.Shared.Editor;

/// <summary>Trazado de las conexiones. Todo se expresa como cadenas de curvas cúbicas: p0, c1, c2, p1, c1, c2, p2...</summary>
public static class LinkPath
{
    private const double Stub = 16;

    /// <summary>Zona a cuyo borde se fijan los extremos: el contenedor entero, o el icono con su texto.</summary>
    public static (double X, double Y, double W, double H) Box(Node n)
    {
        if (AutoLayout.IsContainer(n))
            return (n.X, n.Y, n.W, n.H);
        var r = Geometry.Reach(n);
        return (n.X + n.W / 2 - r, n.Y, 2 * r, n.H);
    }

    public static P Point(Node n, LinkAnchor a)
    {
        var b = Box(n);
        return (b.X + a.X * b.W, b.Y + a.Y * b.H);
    }

    /// <summary>Punto del borde más cercano. Se ajusta al centro del lado cuando está cerca.</summary>
    public static LinkAnchor Nearest(Node n, double x, double y)
    {
        var b = Box(n);
        double px = Math.Clamp(x, b.X, b.X + b.W),
            py = Math.Clamp(y, b.Y, b.Y + b.H);
        double l = px - b.X,
            r = b.X + b.W - px,
            t = py - b.Y,
            d = b.Y + b.H - py,
            min = Math.Min(Math.Min(l, r), Math.Min(t, d));
        if (min == l || min == r)
            return new(min == l ? 0 : 1, Math.Abs(t - d) < 14 ? .5 : t / b.H);
        return new(Math.Abs(l - r) < 14 ? .5 : l / b.W, min == t ? 0 : 1);
    }

    private static P Outward(LinkAnchor a) =>
        a.X <= 0 ? (-1, 0)
        : a.X >= 1 ? (1, 0)
        : a.Y <= 0 ? (0, -1)
        : (0, 1);

    /// <summary>Extremo de la línea y dirección en la que sale del elemento.</summary>
    private static (P At, P Dir) End(Node n, LinkAnchor? anchor, P toward, LinkShape shape)
    {
        if (anchor is not null)
            return (Point(n, anchor), Outward(anchor));
        var c = Geometry.Center(n);
        double dx = toward.X - c.X,
            dy = toward.Y - c.Y,
            len = Math.Sqrt(dx * dx + dy * dy);
        P dir =
            shape == LinkShape.Straight
                ? len == 0
                    ? (0, 0)
                    : (dx / len, dy / len)
                : Math.Abs(dx) > Math.Abs(dy)
                    ? (Math.Sign(dx), 0)
                    : (0, Math.Sign(dy));
        var r = Geometry.Reach(n);
        return ((c.X + dir.X * r, c.Y + dir.Y * r), dir);
    }

    /// <summary>Un tramo por cada hueco entre extremos y puntos de curva.</summary>
    public static List<List<P>> Legs(Node a, Node b, LinkRoute? route)
    {
        route ??= LinkRoute.Default;
        var bends = route.Bends.Select(p => (p.X, p.Y)).ToList();
        P ca = route.Start is { } s0 ? Point(a, s0) : Geometry.Center(a),
            cb = route.End is { } e0 ? Point(b, e0) : Geometry.Center(b);
        var (p, dp) = End(a, route.Start, bends.Count > 0 ? bends[0] : cb, route.Shape);
        var (q, dq) = End(b, route.End, bends.Count > 0 ? bends[^1] : ca, route.Shape);
        List<P> pts = [p, .. bends, q];
        if (route.Shape == LinkShape.Straight)
            return [.. pts.Zip(pts.Skip(1), (u, v) => Chain([u, v]))];
        if (route.Shape == LinkShape.Elbow)
            return Elbow(pts, dp, dq);

        if (bends.Count == 0)
        {
            var k = Math.Max(24, Math.Max(Math.Abs(cb.X - ca.X), Math.Abs(cb.Y - ca.Y)) * .4);
            return
            [
                [p, (p.X + dp.X * k, p.Y + dp.Y * k), (q.X + dq.X * k, q.Y + dq.Y * k), q],
            ];
        }
        // La tangente en cada punto de curva es paralela a la recta entre sus vecinos: la línea pasa por él sin esquinas.
        var tan = new P[pts.Count];
        tan[0] = dp;
        tan[^1] = (-dq.X, -dq.Y);
        for (var i = 1; i < pts.Count - 1; i++)
        {
            double tx = pts[i + 1].X - pts[i - 1].X,
                ty = pts[i + 1].Y - pts[i - 1].Y,
                len = Math.Max(1e-6, Math.Sqrt(tx * tx + ty * ty));
            tan[i] = (tx / len, ty / len);
        }
        var legs = new List<List<P>>();
        for (var i = 0; i < pts.Count - 1; i++)
        {
            var (u, v) = (pts[i], pts[i + 1]);
            var k = Distance(u, v) / 3;
            legs.Add([u, (u.X + tan[i].X * k, u.Y + tan[i].Y * k), (v.X - tan[i + 1].X * k, v.Y - tan[i + 1].Y * k), v]);
        }
        return legs;
    }

    private static List<List<P>> Elbow(List<P> pts, P dp, P dq)
    {
        double sp = Math.Min(Stub, Distance(pts[0], pts[1]) / 3),
            sq = Math.Min(Stub, Distance(pts[^1], pts[^2]) / 3);
        List<P> way = [(pts[0].X + dp.X * sp, pts[0].Y + dp.Y * sp), .. pts.Skip(1).SkipLast(1), (pts[^1].X + dq.X * sq, pts[^1].Y + dq.Y * sq)];
        // Si el destino queda detrás de la salida, se gira en vez de cruzar el icono.
        static bool Horizontal(P d, P from, P to) => d.X != 0 ? (to.X - from.X) * d.X >= 0 : d.Y != 0 && (to.Y - from.Y) * d.Y < 0;
        var h = Horizontal(dp, way[0], way[1]);
        var endH = Horizontal(dq, way[^1], way[^2]);
        var legs = new List<List<P>>();
        for (var i = 0; i < way.Count - 1; i++)
        {
            var (u, v) = (way[i], way[i + 1]);
            var last = i == way.Count - 2;
            List<P> line = i == 0 ? [pts[0], u] : [u];
            if (last && h == endH)
            {
                double mx = (u.X + v.X) / 2,
                    my = (u.Y + v.Y) / 2;
                line.AddRange(h ? [(mx, u.Y), (mx, v.Y)] : [(u.X, my), (v.X, my)]);
            }
            else
                line.Add(h ? (v.X, u.Y) : (u.X, v.Y));
            line.Add(v);
            if (last)
                line.Add(pts[^1]);
            if (h ? Math.Abs(u.Y - v.Y) > .5 : Math.Abs(u.X - v.X) > .5)
                h = !h;
            legs.Add(Chain(line));
        }
        return legs;
    }

    private static List<P> Chain(List<P> line)
    {
        // Sin puntos repetidos: un tramo de longitud cero deja la flecha sin dirección.
        var clean = line.Where((p, i) => i == 0 || Distance(p, line[i - 1]) > .01).ToList();
        if (clean.Count == 1)
            clean.Add(line[^1]);
        List<P> c = [clean[0]];
        for (var i = 1; i < clean.Count; i++)
        {
            var (u, v) = (clean[i - 1], clean[i]);
            c.AddRange([(u.X + (v.X - u.X) / 3, u.Y + (v.Y - u.Y) / 3), (u.X + (v.X - u.X) * 2 / 3, u.Y + (v.Y - u.Y) * 2 / 3), v]);
        }
        return c;
    }

    /// <summary>Extremos y esquinas de una línea de ángulos rectos.</summary>
    public static List<P> Corners(IEnumerable<List<P>> legs) => Straighten(legs.SelectMany(l => l.Where((_, i) => i % 3 == 0)));

    /// <summary>Quita los puntos repetidos y los que quedan en medio de un tramo recto.</summary>
    private static List<P> Straighten(IEnumerable<P> points)
    {
        List<P> way = [];
        foreach (var p in points)
        {
            if (way.Count > 0 && Distance(way[^1], p) < .5)
                continue;
            if (way.Count > 1 && Between(way[^2], way[^1], p))
                way.RemoveAt(way.Count - 1);
            way.Add(p);
        }
        return way;

        static bool Between(P a, P b, P c) =>
            Math.Abs(a.X - b.X) < .5 && Math.Abs(b.X - c.X) < .5 && (b.Y - a.Y) * (c.Y - b.Y) > 0
            || Math.Abs(a.Y - b.Y) < .5 && Math.Abs(b.Y - c.Y) < .5 && (b.X - a.X) * (c.X - b.X) > 0;
    }

    /// <summary>
    /// Mueve un tramo entero, en perpendicular a sí mismo, hasta la altura de un punto. Los tramos vecinos se estiran y los extremos no se mueven.
    /// Devuelve las esquinas que quedan entre los dos extremos.
    /// </summary>
    /// <param name="from">Elemento del que sale la línea.</param>
    /// <param name="end">Elemento al que llega.</param>
    /// <param name="corners">Extremos y esquinas antes de moverlo.</param>
    /// <param name="snap">Distancia a la que se alinea con los tramos de al lado, y así desaparece el ángulo.</param>
    public static List<P> Slide(Node from, Node end, IReadOnlyList<P> corners, int segment, P to, double snap)
    {
        var (u, v) = (corners[segment], corners[segment + 1]);
        var flat = Math.Abs(u.X - v.X) >= Math.Abs(u.Y - v.Y);
        double Across(P p) => flat ? p.Y : p.X;
        var at = Across(to);
        // También se alinea con el centro de los iconos: es por donde pasa la línea sin ángulos.
        List<P> near = [corners[0], corners[^1], Geometry.Center(from), Geometry.Center(end)];
        if (segment > 0)
            near.Add(corners[segment - 1]);
        if (segment + 2 < corners.Count)
            near.Add(corners[segment + 2]);
        var line = Across(near.MinBy(p => Math.Abs(Across(p) - at)));
        if (Math.Abs(line - at) < snap)
            at = line;
        P Moved(P p) => flat ? (p.X, at) : (at, p.Y);
        // El extremo sigue pegado a su icono: sale un poco y desde ahí gira.
        P Beside(P end, P other)
        {
            var k = Math.Min(Stub / Distance(end, other), 1 / 3d);
            return (end.X + (other.X - end.X) * k, end.Y + (other.Y - end.Y) * k);
        }
        List<P> way =
        [
            .. corners.Take(segment),
            .. segment == 0 ? [u, Moved(Beside(u, v))] : new[] { Moved(u) },
            .. segment + 2 == corners.Count ? [Moved(Beside(v, u)), v] : new[] { Moved(v) },
            .. corners.Skip(segment + 2),
        ];
        // Una esquina dentro del icono no se ve, y torcería la salida de la línea.
        static bool Inside(Node n, P p) => Box(n) is var b && p.X > b.X && p.X < b.X + b.W && p.Y > b.Y && p.Y < b.Y + b.H;
        return [.. Straighten(way).Skip(1).SkipLast(1).SkipWhile(p => Inside(from, p)).Reverse().SkipWhile(p => Inside(end, p)).Reverse()];
    }

    /// <summary>¿Va en ángulos rectos con esquinas puestas a mano?</summary>
    public static bool Squared(Link l) => l.Route is { Shape: LinkShape.Elbow, Bends.Count: > 0 };

    /// <summary>Adapta las esquinas a un extremo que se ha movido: el tramo que sale de él lo acompaña y el resto se queda.</summary>
    /// <param name="corners">Extremos y esquinas antes de moverlo.</param>
    /// <param name="by">Lo que se ha desplazado cada extremo.</param>
    public static LinkRoute Follow(Node from, Node end, LinkRoute r, IReadOnlyList<P> corners, (P Start, P End) by)
    {
        // Con todas las esquinas a la vista, la línea no cambia de lado al alejarse. Si no la reproducen, valen las que hay.
        var bends = r.Bends.Select(b => (b.X, b.Y)).ToList();
        List<P> way = corners.Count - 2 <= LinkRoute.MaxBends && corners.Count > 2 ? [.. corners.Skip(1).SkipLast(1)] : bends;
        way = Pull(way, corners[0], corners[1], by.Start);
        way.Reverse();
        way = Pull(way, corners[^1], corners[^2], by.End);
        way.Reverse();
        return r with { Bends = [.. way.Select(p => new LinkBend(p.X, p.Y))] };
    }

    /// <param name="way">Esquinas, empezando por la más cercana al extremo.</param>
    private static List<P> Pull(List<P> way, P end, P next, P by)
    {
        if (by == (0, 0))
            return way;
        var flat = Math.Abs(next.X - end.X) >= Math.Abs(next.Y - end.Y);
        P Turn(P p) => flat ? p : (p.Y, p.X);
        // En adelante, X es la dirección en la que sale la línea.
        var (e, n, d) = (Turn(end), Turn(next), Turn(by));
        double length = Math.Abs(n.X - e.X),
            side = Math.Sign(n.X - e.X),
            room = Math.Min(length, Stub),
            x = length <= Stub + .5 ? n.X + d.X : n.X;
        // Si el icono alcanza la esquina, la empuja: así la línea sale siempre hacia fuera.
        if ((x - e.X - d.X) * side < room)
            x = e.X + d.X + side * room;
        var pts = way.Select(Turn).ToList();
        int along = pts.TakeWhile(p => Math.Abs(p.Y - e.Y) < .5).Count(),
            across = pts.TakeWhile(p => Math.Abs(p.X - n.X) < .5).Count();
        return [.. pts.Select((p, i) => Turn((i < across ? x : p.X, i < along ? p.Y + d.Y : p.Y)))];
    }

    /// <summary>Quita los tramos que van y vuelven sobre sí mismos. Devuelve el mismo trazado si no hay ninguno.</summary>
    public static LinkRoute Tidy(Node from, Node end, LinkRoute r)
    {
        var way = Corners(Legs(from, end, r));
        var before = way.Count;
        // Los extremos no se tocan: junto a ellos, dar la vuelta evita cruzar el icono.
        for (var i = 2; i + 2 < way.Count; )
            if (Back(way[i - 1], way[i], way[i + 1]))
            {
                way = Straighten(way.Where((_, k) => k != i));
                i = 2;
            }
            else
                i++;
        if (way.Count == before)
            return r;
        var tidy = r with { Bends = [.. way.Skip(1).SkipLast(1).Select(p => new LinkBend(p.X, p.Y))] };
        // Solo vale si dibuja lo mismo sin el pico.
        var drawn = Corners(Legs(from, end, tidy));
        return drawn.Count == way.Count && drawn.Zip(way).All(p => Distance(p.First, p.Second) < 1) ? tidy : r;

        static bool Back(P a, P b, P c) =>
            Math.Abs(a.X - b.X) < .5 && Math.Abs(b.X - c.X) < .5 && (b.Y - a.Y) * (c.Y - b.Y) < 0
            || Math.Abs(a.Y - b.Y) < .5 && Math.Abs(b.Y - c.Y) < .5 && (b.X - a.X) * (c.X - b.X) < 0;
    }

    private static double Distance(P a, P b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    public static List<P> Sample(IEnumerable<List<P>> legs)
    {
        List<P> pts = [];
        foreach (var c in legs)
            for (var i = 0; i + 3 < c.Count; i += 3)
            for (var j = 0; j <= 20; j++)
            {
                double t = j / 20d,
                    u = 1 - t,
                    b0 = u * u * u,
                    b1 = 3 * u * u * t,
                    b2 = 3 * u * t * t,
                    b3 = t * t * t;
                pts.Add((b0 * c[i].X + b1 * c[i + 1].X + b2 * c[i + 2].X + b3 * c[i + 3].X, b0 * c[i].Y + b1 * c[i + 1].Y + b2 * c[i + 2].Y + b3 * c[i + 3].Y));
            }
        return pts;
    }

    /// <summary>Punto a mitad de recorrido.</summary>
    public static P Middle(IEnumerable<List<P>> legs)
    {
        var pts = Sample(legs);
        var left = pts.Zip(pts.Skip(1), Distance).Sum() / 2;
        for (var i = 1; i < pts.Count; i++)
        {
            var d = Distance(pts[i - 1], pts[i]);
            if (d > 0 && d >= left)
                return (pts[i - 1].X + (pts[i].X - pts[i - 1].X) * left / d, pts[i - 1].Y + (pts[i].Y - pts[i - 1].Y) * left / d);
            left -= d;
        }
        return pts[^1];
    }

    public static double DistanceTo(IEnumerable<List<P>> legs, double x, double y)
    {
        var pts = Sample(legs);
        var best = double.MaxValue;
        for (var i = 1; i < pts.Count; i++)
        {
            var (u, v) = (pts[i - 1], pts[i]);
            double dx = v.X - u.X,
                dy = v.Y - u.Y,
                len = dx * dx + dy * dy;
            var t = len == 0 ? 0 : Math.Clamp(((x - u.X) * dx + (y - u.Y) * dy) / len, 0, 1);
            best = Math.Min(best, Distance((u.X + t * dx, u.Y + t * dy), (x, y)));
        }
        return best;
    }

    /// <summary>Si la conexión puede pasar a unir estos dos elementos sin incumplir su tipo ni duplicar otra.</summary>
    public static bool CanReconnect(Architecture a, Link l, Node from, Node to) =>
        from != to && LinkRules.Error(l.Kind, from, to) is null && !a.Links.Any(o => o != l && o.Kind == l.Kind && o.From == from.Id && o.To == to.Id);
}
