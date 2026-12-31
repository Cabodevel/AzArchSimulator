namespace ArchSimulator.Core.Model;

public enum AnnotationKind
{
    Text,
    Note,
    Box,
    Callout,
    Rectangle,
    Rounded,
    Ellipse,
    Diamond,
    Cylinder,
    Arrow,
    Line,
    Zone,
    Step,
}

public enum NoteAlign
{
    Left,
    Center,
    Right,
}

public enum ArrowHeads
{
    None,
    End,
    Both,
}

/// <summary>Extremo de una flecha o punta de un globo. Con Target sigue al elemento; X e Y guardan la última posición conocida.</summary>
public sealed record AnnotationPoint(double X, double Y, string? Target = null, LinkAnchor? Anchor = null);

/// <summary>Dibujo explicativo. No es un recurso: ni las reglas ni el trazador lo ven.</summary>
public sealed class Annotation
{
    public const int MaxCount = 500,
        MaxText = 4000;
    public string Id { get; set; } = "";
    public AnnotationKind Kind { get; set; }
    public string Text { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }

    /// <summary>Nulo: el formato propio de su tipo.</summary>
    public TextStyle? Style { get; set; }
    public NoteAlign Align { get; set; }

    /// <summary>#rrggbb, o nulo si no lleva.</summary>
    public string? Fill { get; set; }
    public string? Stroke { get; set; }
    public double StrokeWidth { get; set; } = 1.5;
    public bool Dashed { get; set; }

    /// <summary>Se dibuja detrás de los iconos y las conexiones.</summary>
    public bool Behind { get; set; }
    public AnnotationPoint? Start { get; set; }

    /// <summary>Final de la flecha, o lo que señala un globo, cuadro o nota.</summary>
    public AnnotationPoint? End { get; set; }
    public LinkBend? Bend { get; set; }
    public ArrowHeads Heads { get; set; }

    internal Annotation Copy() => (Annotation)MemberwiseClone();

    public bool IsLine() => Kind is AnnotationKind.Arrow or AnnotationKind.Line;

    public bool HasText() => Kind != AnnotationKind.Step;

    public TextStyle Format() => Style ?? DefaultStyle(Kind);

    public static TextStyle DefaultStyle(AnnotationKind k) =>
        k switch
        {
            AnnotationKind.Text => new() { Size = 14, Bold = false },
            AnnotationKind.Zone => new() { Size = 13 },
            AnnotationKind.Step => new() { Size = 13, Color = "#ffffff" },
            _ => new() { Bold = false },
        };

    /// <summary>Recuadro que ocupa, incluida la punta en las flechas pero no en los globos.</summary>
    public (double X0, double Y0, double X1, double Y1) Bounds()
    {
        if (!IsLine() || Start is null || End is null)
            return (X, Y, X + W, Y + H);
        double bx = Bend?.X ?? Start.X,
            by = Bend?.Y ?? Start.Y;
        return (
            Math.Min(bx, Math.Min(Start.X, End.X)),
            Math.Min(by, Math.Min(Start.Y, End.Y)),
            Math.Max(bx, Math.Max(Start.X, End.X)),
            Math.Max(by, Math.Max(Start.Y, End.Y))
        );
    }

    /// <summary>Desplaza la caja y los puntos sueltos. Los enganchados siguen a su elemento.</summary>
    public void Shift(double dx, double dy)
    {
        X += dx;
        Y += dy;
        if (Start is { Target: null } s)
            Start = s with { X = s.X + dx, Y = s.Y + dy };
        if (End is { Target: null } e)
            End = e with { X = e.X + dx, Y = e.Y + dy };
        if (Bend is { } b)
            Bend = new(b.X + dx, b.Y + dy);
    }

    /// <summary>Corrige lo que un archivo importado no puede traer. Falso si no se puede salvar.</summary>
    internal bool Clean(Func<string, bool> exists)
    {
        static bool Ok(double v) => double.IsFinite(v) && Math.Abs(v) < 1e6;
        AnnotationPoint? Point(AnnotationPoint? p)
        {
            if (p is null || !Ok(p.X) || !Ok(p.Y))
                return null;
            if (p.Target is null || !exists(p.Target))
                return new(p.X, p.Y);
            var a =
                p.Anchor is { } k && double.IsFinite(k.X) && double.IsFinite(k.Y) ? new LinkAnchor(Math.Clamp(k.X, 0, 1), Math.Clamp(k.Y, 0, 1)) : new(.5, 0);
            return p with { Anchor = a };
        }
        if (!Enum.IsDefined(Kind) || !Ok(X) || !Ok(Y) || !Ok(W) || !Ok(H))
            return false;
        Text ??= "";
        if (Text.Length > MaxText)
            Text = Text[..MaxText];
        W = Math.Clamp(W, 16, 20000);
        H = Math.Clamp(H, 16, 20000);
        Style = Style?.Clean();
        Fill = TextStyle.Hex(Fill);
        Stroke = TextStyle.Hex(Stroke);
        StrokeWidth = double.IsFinite(StrokeWidth) ? Math.Clamp(StrokeWidth, .5, 12) : 1.5;
        if (!Enum.IsDefined(Align))
            Align = NoteAlign.Left;
        if (!Enum.IsDefined(Heads))
            Heads = ArrowHeads.End;
        if (Bend is { } b && (!Ok(b.X) || !Ok(b.Y)))
            Bend = null;
        Start = Point(Start);
        End = Point(End);
        return !IsLine() || Start is not null && End is not null;
    }
}

/// <summary>Lo que se envía a la IA de los textos que el usuario escribe en el diagrama, con un tope para no agotar modelos pequeños.</summary>
public sealed record NotesDigest(IReadOnlyDictionary<string, string> Labels, IReadOnlyList<NotesDigest.Note> Notes, bool Trimmed)
{
    public const int MaxChars = 4000;

    public sealed record Note(string Kind, string Text, string? Target);

    public static NotesDigest Of(Architecture a)
    {
        var left = MaxChars;
        var trimmed = false;
        string? Take(string? text)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text))
                return null;
            if (text.Length > left)
            {
                trimmed = true;
                text = text[..left];
            }
            left -= text.Length;
            return text.Length == 0 ? null : text;
        }
        var labels = new Dictionary<string, string>();
        foreach (var l in a.Links)
            if (Take(l.Label) is { } t)
                labels[l.Id] = t;
        var notes = new List<Note>();
        foreach (var n in a.Annotations.Where(n => n.HasText()))
            if (Take(n.Text) is { } t)
                notes.Add(new(n.Kind.ToString(), t, n.End?.Target ?? n.Start?.Target));
        return new(labels, notes, trimmed);
    }
}
