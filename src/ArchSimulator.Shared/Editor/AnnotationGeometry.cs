using System.Globalization;
using ArchSimulator.Core.Model;
using P = (double X, double Y);

namespace ArchSimulator.Shared.Editor;

/// <summary>Contornos ya calculados de una anotación. Se compara por valor para repintar solo lo que cambia.</summary>
public sealed record Drawing(string Outline, string? Detail, string? Leader, double TextX, double TextY, string Anchor);

public static class AnnotationGeometry
{
    public const double Pad = 10, Cap = 9, LineHeight = 1.3;
    private const double Radius = 8, Fold = 12;

    public static readonly (AnnotationKind Kind, string Name)[] Kinds =
    [
        (AnnotationKind.Text, "Texto"), (AnnotationKind.Note, "Nota"), (AnnotationKind.Box, "Cuadro explicativo"), (AnnotationKind.Callout, "Globo"),
        (AnnotationKind.Rectangle, "Rectángulo"), (AnnotationKind.Rounded, "Rectángulo redondeado"), (AnnotationKind.Ellipse, "Elipse"), (AnnotationKind.Diamond, "Rombo"),
        (AnnotationKind.Cylinder, "Cilindro"), (AnnotationKind.Arrow, "Flecha"), (AnnotationKind.Line, "Línea"), (AnnotationKind.Zone, "Marco de zona"), (AnnotationKind.Step, "Número de paso"),
    ];
    public static string Name(AnnotationKind k) => Kinds.First(x => x.Kind == k).Name;

    /// <summary>Anotación nueva. Si se coloca sobre un icono, el globo, el cuadro o la flecha quedan enganchados a él.</summary>
    public static Annotation Create(AnnotationKind k, double x, double y, Node? over)
    {
        var (w, h) = k switch
        {
            AnnotationKind.Text => (170d, 30d), AnnotationKind.Note => (170, 90), AnnotationKind.Box or AnnotationKind.Callout => (190, 64),
            AnnotationKind.Diamond => (150, 100), AnnotationKind.Zone => (320, 220), AnnotationKind.Step => (30, 30), _ => (140, 80),
        };
        var a = new Annotation { Kind = k, X = x - w / 2, Y = y - h / 2, W = w, H = h };
        (a.Fill, a.Stroke) = k switch
        {
            AnnotationKind.Note => ("#fff3bf", "#c9a227"), AnnotationKind.Callout => ("#eaf3ff", "#1c58b8"), AnnotationKind.Zone => (null, "#7a3fa0"),
            AnnotationKind.Step => ("#17313a", "#ffffff"), AnnotationKind.Text => (null, (string?)null), AnnotationKind.Arrow or AnnotationKind.Line => (null, "#17313a"), _ => ("#ffffff", "#4b636b"),
        };
        a.Behind = k == AnnotationKind.Zone;
        if (k is AnnotationKind.Rectangle or AnnotationKind.Rounded or AnnotationKind.Ellipse or AnnotationKind.Diamond or AnnotationKind.Cylinder) a.Align = NoteAlign.Center;
        if (a.IsLine())
        {
            a.StrokeWidth = 2; a.Heads = k == AnnotationKind.Arrow ? ArrowHeads.End : ArrowHeads.None;
            a.Start = Attach(over, x, y); a.End = new(a.Start.X + 140, a.Start.Y);
        }
        else if (k is AnnotationKind.Box or AnnotationKind.Callout)
        {
            if (over is not null) { a.X = x + 60; a.Y = over.Y - h - 30; a.End = Attach(over, a.X, a.Y); }
            else a.End = new(a.X - 24, a.Y + h + 44);
        }
        return a;
    }

    /// <summary>En un icono, el punto se ajusta a su borde; en un contenedor se queda donde se suelta.</summary>
    public static AnnotationPoint Attach(Node? n, double x, double y)
    {
        if (n is null) return new(x, y);
        var b = LinkPath.Box(n);
        var at = AutoLayout.IsContainer(n) ? new LinkAnchor(Math.Clamp((x - b.X) / b.W, 0, 1), Math.Clamp((y - b.Y) / b.H, 0, 1)) : LinkPath.Nearest(n, x, y);
        var p = LinkPath.Point(n, at);
        return new(p.X, p.Y, n.Id, at);
    }

    public static P At(Architecture a, AnnotationPoint p) => a.Find(p.Target) is { } n ? LinkPath.Point(n, p.Anchor ?? new(.5, 0)) : (p.X, p.Y);

    /// <summary>Anota la posición actual de los puntos enganchados: si su elemento desaparece, se quedan ahí.</summary>
    public static void Sync(Architecture a)
    {
        AnnotationPoint? Fresh(AnnotationPoint? p) => p?.Target is null ? p : At(a, p) is var q && (q.X != p.X || q.Y != p.Y) ? p with { X = q.X, Y = q.Y } : p;
        foreach (var n in a.Annotations) { n.Start = Fresh(n.Start); n.End = Fresh(n.End); }
    }

    /// <summary>Anotaciones que están enteras dentro de un contenedor y viajan con él.</summary>
    public static List<Annotation> Inside(Architecture a, Node n) => !AutoLayout.IsContainer(n) ? [] :
        [.. a.Annotations.Where(x => x.Bounds() is var b && b.X0 >= n.X && b.Y0 >= n.Y && b.X1 <= n.X + n.W && b.Y1 <= n.Y + n.H)];

    public static int StepNumber(Architecture a, Annotation s) => a.Annotations.Where(x => x.Kind == AnnotationKind.Step).ToList().IndexOf(s) + 1;

    public static void SetStepNumber(Architecture a, Annotation s, int number)
    {
        var steps = a.Annotations.Where(x => x.Kind == AnnotationKind.Step).ToList();
        steps.Remove(s); steps.Insert(Math.Clamp(number - 1, 0, steps.Count), s);
        a.Annotations.RemoveAll(steps.Contains); a.Annotations.AddRange(steps);
    }

    public static Annotation Duplicate(Architecture a, Annotation s)
    {
        var c = new Annotation
        {
            Id = a.NewId(s.Kind.ToString().ToLowerInvariant()), Kind = s.Kind, Text = s.Text, X = s.X, Y = s.Y, W = s.W, H = s.H, Style = s.Style, Align = s.Align, Fill = s.Fill, Stroke = s.Stroke,
            StrokeWidth = s.StrokeWidth, Dashed = s.Dashed, Behind = s.Behind, Start = s.Start, End = s.End, Bend = s.Bend, Heads = s.Heads,
        };
        // Una flecha enganchada por los dos lados quedaría justo encima de la original.
        if (c.IsLine()) { c.Start = new(s.Start!.X, s.Start.Y); c.End = new(s.End!.X, s.End.Y); }
        c.Shift(24, 24);
        a.Annotations.Add(c);
        return c;
    }

    // ---- texto

    /// <summary>Parte útil de la forma para escribir, como fracción del ancho y del alto.</summary>
    private static (double W, double H) Usable(AnnotationKind k) => k switch { AnnotationKind.Ellipse => (.72, .72), AnnotationKind.Diamond => (.56, .5), _ => (1, 1) };
    private static double Margin(AnnotationKind k) => k == AnnotationKind.Text ? 3 : Pad;
    public static bool Wraps(Annotation a) => a.HasText() && !a.IsLine() && a.Kind != AnnotationKind.Zone;
    public static double TextWidth(Annotation a) => Math.Max(12, a.W * Usable(a.Kind).W - 2 * Margin(a.Kind));

    /// <summary>Alto mínimo para que quepan las líneas.</summary>
    public static double HeightFor(Annotation a, int lines) => !Wraps(a) || a.Text.Length == 0 ? 0
        : (lines * a.Format().Size * LineHeight + 2 * Margin(a.Kind)) / Usable(a.Kind).H + (a.Kind == AnnotationKind.Cylinder ? 2 * Cap : 0);

    // ---- contornos

    public static Drawing Draw(Architecture arch, Annotation a, int lines)
    {
        double x = a.X, y = a.Y, w = a.W, h = a.H, r = Math.Min(Radius, Math.Min(w, h) / 2);
        P? tip = a.End is { } e ? At(arch, e) : null;
        string? detail = null, leader = null;
        string outline;
        switch (a.Kind)
        {
            case AnnotationKind.Arrow or AnnotationKind.Line:
                var (s, t) = (At(arch, a.Start!), tip!.Value);
                outline = a.Bend is null ? $"M{N(s)}L{N(t)}" : $"M{N(s)}Q{N(Control(s, a.Bend, t))} {N(t)}";
                var m = Middle(arch, a);
                return new(outline, null, null, m.X, m.Y - 6 - (lines - 1) * a.Format().Size * LineHeight, "middle");
            case AnnotationKind.Text: outline = $"M{N((x, y))}h{N(w)}v{N(h)}h{N(-w)}z"; break;
            case AnnotationKind.Note:
                outline = $"M{N((x, y))}h{N(w - Fold)}l{Fold} {Fold}v{N(h - Fold)}h{N(-w)}z";
                detail = $"M{N((x + w - Fold, y))}v{Fold}h{Fold}"; break;
            case AnnotationKind.Ellipse or AnnotationKind.Step: outline = $"M{N((x, y + h / 2))}a{N(w / 2)} {N(h / 2)} 0 1 1 {N(w)} 0a{N(w / 2)} {N(h / 2)} 0 1 1 {N(-w)} 0z"; break;
            case AnnotationKind.Diamond: outline = $"M{N((x + w / 2, y))}L{N((x + w, y + h / 2))}L{N((x + w / 2, y + h))}L{N((x, y + h / 2))}z"; break;
            case AnnotationKind.Cylinder:
                var c = Math.Min(Cap, h / 4);
                outline = $"M{N((x, y + c))}a{N(w / 2)} {N(c)} 0 0 1 {N(w)} 0v{N(h - 2 * c)}a{N(w / 2)} {N(c)} 0 0 1 {N(-w)} 0z";
                detail = $"M{N((x, y + c))}a{N(w / 2)} {N(c)} 0 0 0 {N(w)} 0"; break;
            case AnnotationKind.Rectangle or AnnotationKind.Box: outline = $"M{N((x, y))}h{N(w)}v{N(h)}h{N(-w)}z"; break;
            default: outline = Bubble(a, r, a.Kind == AnnotationKind.Callout ? tip : null); break;
        }
        if (a.Kind is AnnotationKind.Box or AnnotationKind.Note && tip is { } q && !Contains(a, q.X, q.Y))
            leader = $"M{N((Math.Clamp(q.X, x, x + w), Math.Clamp(q.Y, y, y + h)))}L{N(q)}";

        var f = a.Format().Size; double inner = lines * f * LineHeight, ux = TextWidth(a) / 2, cx = x + w / 2;
        var top = a.Kind switch
        {
            AnnotationKind.Note or AnnotationKind.Text or AnnotationKind.Box or AnnotationKind.Callout => y + Margin(a.Kind),
            AnnotationKind.Zone => y + 6,
            AnnotationKind.Cylinder => y + Cap + (h - inner) / 2,
            _ => y + (h - inner) / 2,
        };
        if (a.Kind == AnnotationKind.Step) return new(outline, null, null, cx, y + h / 2 + f * .36, "middle");
        var (tx, anchor) = a.Align switch { NoteAlign.Center => (cx, "middle"), NoteAlign.Right => (cx + ux, "end"), _ => (cx - ux, "start") };
        return new(outline, detail, leader, tx, top + f * 1.02, anchor);
    }

    /// <summary>Rectángulo redondeado con un pico hacia el punto señalado, en un único contorno.</summary>
    private static string Bubble(Annotation a, double r, P? tip)
    {
        double x = a.X, y = a.Y, w = a.W, h = a.H;
        string top = "", right = "", bottom = "", left = "";
        if (tip is { } t && !Contains(a, t.X, t.Y))
        {
            double dx = (t.X - x - w / 2) / w, dy = (t.Y - y - h / 2) / h;
            if (Math.Abs(dy) >= Math.Abs(dx))
            {
                var b = Math.Min(11, w / 4); var c = Math.Clamp(t.X, x + r + b, x + w - r - b);
                if (dy < 0) top = $"L{N((c - b, y))}L{N(t)}L{N((c + b, y))}"; else bottom = $"L{N((c + b, y + h))}L{N(t)}L{N((c - b, y + h))}";
            }
            else
            {
                var b = Math.Min(11, h / 4); var c = Math.Clamp(t.Y, y + r + b, Math.Max(y + r + b, y + h - r - b));
                if (dx > 0) right = $"L{N((x + w, c - b))}L{N(t)}L{N((x + w, c + b))}"; else left = $"L{N((x, c + b))}L{N(t)}L{N((x, c - b))}";
            }
        }
        string Turn(double ex, double ey) => $"A{N(r)} {N(r)} 0 0 1 {N((ex, ey))}";
        return $"M{N((x + r, y))}{top}L{N((x + w - r, y))}{Turn(x + w, y + r)}{right}L{N((x + w, y + h - r))}{Turn(x + w - r, y + h)}{bottom}L{N((x + r, y + h))}{Turn(x, y + h - r)}{left}L{N((x, y + r))}{Turn(x + r, y)}z";
    }

    /// <summary>Punto de control para que la curva pase por el punto elegido a mitad de recorrido.</summary>
    private static P Control(P s, LinkBend b, P e) => (2 * b.X - (s.X + e.X) / 2, 2 * b.Y - (s.Y + e.Y) / 2);

    public static P Middle(Architecture arch, Annotation a)
    {
        if (a.Bend is { } b) return (b.X, b.Y);
        var (s, e) = (At(arch, a.Start!), At(arch, a.End!));
        return ((s.X + e.X) / 2, (s.Y + e.Y) / 2);
    }

    // ---- ratón

    public static bool Contains(Annotation a, double x, double y) => x >= a.X && x <= a.X + a.W && y >= a.Y && y <= a.Y + a.H;

    /// <param name="near">Tolerancia, en unidades del diagrama.</param>
    public static bool Hit(Architecture arch, Annotation a, double x, double y, double near)
    {
        if (a.IsLine())
        {
            var (s, e) = (At(arch, a.Start!), At(arch, a.End!));
            var c = a.Bend is null ? ((s.X + e.X) / 2, (s.Y + e.Y) / 2) : Control(s, a.Bend, e);
            var last = s; var best = double.MaxValue;
            for (var i = 1; i <= 24; i++)
            {
                double t = i / 24d, u = 1 - t;
                P p = (u * u * s.X + 2 * u * t * c.Item1 + t * t * e.X, u * u * s.Y + 2 * u * t * c.Item2 + t * t * e.Y);
                best = Math.Min(best, ToSegment(last, p, (x, y))); last = p;
            }
            return best <= near;
        }
        if (a.Kind == AnnotationKind.Zone)
        {
            // Solo el borde y el título: lo que rodea debe seguir siendo accesible.
            if (x < a.X - near || x > a.X + a.W + near || y < a.Y - near || y > a.Y + a.H + near) return false;
            var f = a.Format().Size;
            return x < a.X + near || x > a.X + a.W - near || y < a.Y + near || y > a.Y + a.H - near || a.Text.Length > 0 && y < a.Y + 8 + f * LineHeight && x < a.X + 20 + a.Text.Length * f * .6;
        }
        if (Contains(a, x, y)) return true;
        return a.End is { } end && At(arch, end) is var tip && ToSegment((Math.Clamp(tip.X, a.X, a.X + a.W), Math.Clamp(tip.Y, a.Y, a.Y + a.H)), tip, (x, y)) <= near;
    }

    public static void Resize(Annotation a, double x, double y)
    {
        double w = Math.Clamp(x - a.X, a.Kind == AnnotationKind.Step ? 22 : 40, 20000), h = Math.Clamp(y - a.Y, 22, 20000);
        (a.W, a.H) = a.Kind == AnnotationKind.Step ? (Math.Max(w, h), Math.Max(w, h)) : (w, h);
    }

    private static double ToSegment(P u, P v, P p)
    {
        double dx = v.X - u.X, dy = v.Y - u.Y, len = dx * dx + dy * dy, t = len == 0 ? 0 : Math.Clamp(((p.X - u.X) * dx + (p.Y - u.Y) * dy) / len, 0, 1);
        double ex = u.X + t * dx - p.X, ey = u.Y + t * dy - p.Y;
        return Math.Sqrt(ex * ex + ey * ey);
    }

    private static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    private static string N(P p) => $"{N(p.X)} {N(p.Y)}";
}

/// <summary>Reparte el texto en líneas. El navegador mide de verdad; mientras contesta se usa una estimación.</summary>
public sealed class TextLayout
{
    public sealed record Request(string Text, double Width, double Size, bool Bold, bool Italic);
    private readonly Dictionary<Request, string[]> _known = [];
    private readonly HashSet<Request> _pending = [];

    public string[] Lines(Annotation a)
    {
        if (a.Text.Length == 0) return [];
        if (!AnnotationGeometry.Wraps(a)) return a.Text.Split('\n');
        var k = Key(a);
        if (_known.TryGetValue(k, out var l)) return l;
        _pending.Add(k);
        return Estimate(k);
    }

    private static Request Key(Annotation a) { var f = a.Format(); return new(a.Text, Math.Round(AnnotationGeometry.TextWidth(a)), f.Size, f.Bold, f.Italic); }

    public Request[] TakePending() { var p = _pending.ToArray(); _pending.Clear(); return p; }
    public void Learn(Request[] asked, string[][] lines)
    {
        if (_known.Count > 1000) _known.Clear();
        for (var i = 0; i < asked.Length && i < lines.Length; i++) _known[asked[i]] = lines[i];
    }

    /// <summary>Hace crecer las cajas cuyo texto ya medido no cabe. Devuelve si ha cambiado algo.</summary>
    public bool Settle(Architecture a)
    {
        var changed = false;
        foreach (var n in a.Annotations.Where(n => n.Text.Length > 0 && AnnotationGeometry.Wraps(n)))
            if (_known.TryGetValue(Key(n), out var l) && AnnotationGeometry.HeightFor(n, l.Length) is var h && h > n.H + .5) { n.H = Math.Ceiling(h); changed = true; }
        return changed;
    }

    public static string[] Estimate(Request r)
    {
        var max = Math.Max(1, (int)(r.Width / (r.Size * .54)));
        var lines = new List<string>();
        foreach (var paragraph in r.Text.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var w = word;
                if (line.Length > 0 && line.Length + 1 + w.Length > max) { lines.Add(line); line = ""; }
                while (w.Length > max) { lines.Add(w[..max]); w = w[max..]; }
                line = line.Length == 0 ? w : line + " " + w;
            }
            lines.Add(line);
        }
        return [.. lines];
    }
}
