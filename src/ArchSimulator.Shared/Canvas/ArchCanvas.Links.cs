using System.Diagnostics;
using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;
using P = (double X, double Y);

namespace ArchSimulator.Shared.Canvas;

// Trazado de las líneas limpias, que se guarda hasta que cambia algo del dibujo, y atenuado.
public partial class ArchCanvas
{
    /// <summary>Milisegundos seguidos de cálculo. Pasados, se dibuja lo que hay y se continúa después.</summary>
    private const int Slice = 30;

    /// <param name="Ends">Dónde estaban los extremos: si se mueven, el trazado ya no vale.</param>
    private sealed record Routed(List<P> Path, List<List<P>> Legs, (Rect From, Rect To) Ends);

    private readonly record struct Rect(double X, double Y, double W, double H);

    private readonly Dictionary<string, Routed> _routes = [];
    private int _routesOf;
    private bool _tracing;

    private (Rect, Rect) Ends(Link l)
    {
        Rect At(string id) => A.Find(id) is { } n ? new(n.X, n.Y, n.W, n.H) : default;
        return (At(l.From), At(l.To));
    }

    private Routed? Clean(Link l) => A.CleanLines && LinkRouter.IsAutomatic(l) && _routes.TryGetValue(l.Id, out var r) && r.Ends == Ends(l) ? r : null;

    private List<List<P>> Legs(Link l)
    {
        if (Clean(l) is { } r)
            return r.Legs;
        // Aún sin calcular, o sin camino posible: ángulos rectos simples.
        var route = A.CleanLines && LinkRouter.IsAutomatic(l) ? (l.Route ?? LinkRoute.Default) with { Shape = LinkShape.Elbow } : l.Route;
        return LinkPath.Legs(A.Find(l.From)!, A.Find(l.To)!, route);
    }

    /// <summary>Extremos y esquinas de la línea si va en ángulos rectos. Nulo si es curva o recta.</summary>
    private List<P>? Corners(Link l) =>
        Clean(l) is { } r ? r.Path
        : l.Route?.Shape == LinkShape.Elbow || A.CleanLines && LinkRouter.IsAutomatic(l) ? LinkPath.Corners(Legs(l))
        : null;

    /// <summary>Tramos que se pueden arrastrar: los más cortos no dejan sitio al punto.</summary>
    private IEnumerable<(int Index, P At, bool Flat)> Segments(List<P> corners)
    {
        for (var i = 0; i + 1 < corners.Count; i++)
        {
            var (u, v) = (corners[i], corners[i + 1]);
            double w = Math.Abs(u.X - v.X),
                h = Math.Abs(u.Y - v.Y);
            if (Math.Max(w, h) * _z >= 28)
                yield return (i, ((u.X + v.X) / 2, (u.Y + v.Y) / 2), w >= h);
        }
    }

    private P Middle(Link l, List<List<P>> legs) => Clean(l) is { } r ? LinkRouter.LabelAt(r.Path) : LinkPath.Middle(legs);

    /// <summary>Recalcula el trazado si ha cambiado algo de lo que depende.</summary>
    private void Trace()
    {
        if (!A.CleanLines)
        {
            _routes.Clear();
            (_routesOf, _tracing) = (0, false);
            return;
        }
        var links = VisibleLinks.ToList();
        var dragging = _mode is Mode.Drag or Mode.Resize && _moved;
        var hash = new HashCode();
        hash.Add(dragging);
        foreach (var n in A.Nodes)
        {
            hash.Add((n.Id, n.X, n.Y, n.W, n.H, n.Parent, n.Open));
            hash.Add((n.Name, AutoLayout.TextSize(n), n.Get("prefix"), n.Get("addressSpace")));
        }
        foreach (var l in links)
            hash.Add((l.Id, l.From, l.To, l.Route));
        var now = hash.ToHashCode();
        if (now == _routesOf)
            return;
        _routesOf = now;
        // Al arrastrar, solo las líneas de lo que se mueve. Las demás se revisan al soltar.
        var mine = !dragging ? links : links.Where(l => Touches(l, _mode == Mode.Resize ? [_active!] : _moving)).ToList();
        var run = Run(mine, now);
        // La primera tanda ya ha terminado: si ha fallado, que se sepa.
        if (run.IsFaulted)
            run.GetAwaiter().GetResult();
    }

    /// <summary>Calcula líneas durante una tanda. Devuelve si quedan más.</summary>
    private bool Advance(IEnumerator<(Link Link, List<P>? Path)> steps)
    {
        var clock = Stopwatch.StartNew();
        while (steps.MoveNext())
        {
            var (link, path) = steps.Current;
            if (path is null)
                _routes.Remove(link.Id);
            else
                _routes[link.Id] = new(path, LinkRouter.Rounded(path), Ends(link));
            if (clock.ElapsedMilliseconds > Slice)
                return true;
        }
        return false;
    }

    /// <summary>
    /// La primera tanda se hace antes de volver: un diagrama normal acaba en ella y no se ve ningún paso intermedio.
    /// </summary>
    private async Task Run(List<Link> links, int version)
    {
        using var steps = LinkRouter.Steps(A, links).GetEnumerator();
        _tracing = Advance(steps);
        var painted = Stopwatch.StartNew();
        while (_tracing)
        {
            await Task.Delay(1);
            // Ha cambiado el dibujo: ya hay otro cálculo en marcha.
            if (version != _routesOf || _self is null)
                return;
            _tracing = Advance(steps);
            // Pintar cuesta más que calcular una tanda: no hace falta hacerlo en todas.
            if (_tracing && painted.ElapsedMilliseconds < 400)
                continue;
            StateHasChanged();
            painted.Restart();
        }
    }

    private static bool Touches(Link l, HashSet<string> ids) => ids.Contains(l.From) || ids.Contains(l.To);

    /// <summary>Con algo seleccionado, las líneas que no son suyas se atenúan.</summary>
    private string Focus(Link l)
    {
        if (State.Preview is not null || State.Trace.Count > 0 || State.SelectedElement is not { } id)
            return "";
        if (State.SelectedLink is not null)
            return l.Id == id ? "" : "is-dim";
        if (_focusOf != (id, State.Selection.Count, A.Nodes.Count))
        {
            _focusOf = (id, State.Selection.Count, A.Nodes.Count);
            _focused = [.. State.Selection.Select(A.Find).OfType<Node>().SelectMany(n => Geometry.Descendants(A, n).Append(n)).Select(n => n.Id)];
        }
        return Touches(l, _focused) ? "is-near" : "is-dim";
    }

    private (string, int, int) _focusOf;
    private HashSet<string> _focused = [];
}
