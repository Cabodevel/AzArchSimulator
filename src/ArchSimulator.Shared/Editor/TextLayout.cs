using System.Globalization;
using ArchSimulator.Core.Model;
using P = (double X, double Y);

namespace ArchSimulator.Shared.Editor;

/// <summary>Reparte el texto en líneas. El navegador mide de verdad; mientras contesta se usa una estimación.</summary>
public sealed class TextLayout
{
    public sealed record Request(string Text, double Width, double Size, bool Bold, bool Italic);

    private readonly Dictionary<Request, string[]> _known = [];
    private readonly HashSet<Request> _pending = [];

    public string[] Lines(Annotation a)
    {
        if (a.Text.Length == 0)
            return [];
        if (!AnnotationGeometry.Wraps(a))
            return a.Text.Split('\n');
        var k = Key(a);
        if (_known.TryGetValue(k, out var l))
            return l;
        _pending.Add(k);
        return Estimate(k);
    }

    private static Request Key(Annotation a)
    {
        var f = a.Format();
        return new(a.Text, Math.Round(AnnotationGeometry.TextWidth(a)), f.Size, f.Bold, f.Italic);
    }

    public Request[] TakePending()
    {
        var p = _pending.ToArray();
        _pending.Clear();
        return p;
    }

    public void Learn(Request[] asked, string[][] lines)
    {
        if (_known.Count > 1000)
            _known.Clear();
        for (var i = 0; i < asked.Length && i < lines.Length; i++)
            _known[asked[i]] = lines[i];
    }

    /// <summary>Hace crecer las cajas cuyo texto ya medido no cabe. Devuelve si ha cambiado algo.</summary>
    public bool Settle(Architecture a)
    {
        var changed = false;
        foreach (var n in a.Annotations.Where(n => n.Text.Length > 0 && AnnotationGeometry.Wraps(n)))
            if (_known.TryGetValue(Key(n), out var l) && AnnotationGeometry.HeightFor(n, l.Length) is var h && h > n.H + .5)
            {
                n.H = Math.Ceiling(h);
                changed = true;
            }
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
                if (line.Length > 0 && line.Length + 1 + w.Length > max)
                {
                    lines.Add(line);
                    line = "";
                }
                while (w.Length > max)
                {
                    lines.Add(w[..max]);
                    w = w[max..];
                }
                line = line.Length == 0 ? w : line + " " + w;
            }
            lines.Add(line);
        }
        return [.. lines];
    }
}
