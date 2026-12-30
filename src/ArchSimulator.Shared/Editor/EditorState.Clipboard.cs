using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Network;

namespace ArchSimulator.Shared.Editor;

// Orden de los elementos y portapapeles del lienzo.
public sealed partial class EditorState
{
    private Architecture? _clip;
    private string _clipId = "";

    public bool CanPaste => _clip is not null && Preview is null;

    /// <summary>Trae al frente o envía al fondo, entre los que comparten contenedor.</summary>
    public void Stack(string id, bool front) => Mutate(a => Geometry.Stack(a, id, front));

    /// <summary>Copia un elemento con lo que contiene y las conexiones entre ellos.</summary>
    public void Copy(string id)
    {
        if (Arch.Find(id) is null && Arch.Annotations.All(n => n.Id != id))
            return;
        // Una copia de todo: el original puede cambiar o desaparecer antes de pegar.
        _clip = Arch.Clone();
        _clipId = id;
        Notify();
    }

    public void CopySelected()
    {
        if (SelectedId is { } id && !IsMultiple)
            Copy(id);
    }

    /// <summary>Pega en un punto o, sin él, junto al original.</summary>
    public void Paste(double? x = null, double? y = null)
    {
        if (!CanPaste)
            return;
        string? id = null;
        Mutate(a => id = _clip!.Find(_clipId) is { } n ? PasteNode(a, n, x, y) : PasteNote(a, x, y));
        if (id is not null)
            Select(id, true);
    }

    private string PasteNode(Architecture a, Node source, double? x, double? y)
    {
        var clip = _clip!.Clone();
        var root = clip.Find(source.Id)!;
        var nodes = Geometry.Descendants(clip, root).Prepend(root).ToList();
        var ids = new Dictionary<string, string>();
        foreach (var n in nodes)
        {
            var id = a.NewId(n.Service.ToLowerInvariant());
            // Los nombres puestos por la aplicación son el propio identificador.
            if (n.Name == n.Id)
                n.Name = id;
            else if (n == root)
                n.Name += " (copia)";
            ids[n.Id] = id;
            n.Id = id;
            n.Parent = n == root ? null : ids[n.Parent!];
            a.Nodes.Add(n);
        }
        // Las reglas copiadas hablan de los elementos copiados, no de los originales.
        foreach (var n in nodes)
            if (n.Props.TryGetValue("rules", out var rules))
                n.Props["rules"] = RuleNames.Rename(rules, ids);
        foreach (var l in clip.Links.Where(l => ids.ContainsKey(l.From) && ids.ContainsKey(l.To)))
        {
            l.Id = a.NewId(l.Kind.ToString().ToLowerInvariant());
            l.From = ids[l.From];
            l.To = ids[l.To];
            a.Links.Add(l);
        }
        double cx = x ?? root.X + root.W / 2 + 24,
            cy = y ?? root.Y + root.H / 2 + 24;
        Geometry.Move(a, root, cx - root.W / 2 - root.X, cy - root.H / 2 - root.Y);
        var parent = Geometry.DropTarget(a, root.Service, cx, cy, root);
        if (parent is { Open: false } && Geometry.Expandable(parent))
            Geometry.PutInside(a, parent, root);
        else
        {
            root.Parent = parent?.Id;
            Geometry.FitAncestors(a, root);
        }
        return root.Id;
    }

    private string? PasteNote(Architecture a, double? x, double? y)
    {
        if (a.Annotations.Count >= Annotation.MaxCount)
            return null;
        var source = _clip!.Clone().Annotations.First(n => n.Id == _clipId);
        // Si lo que señalaba ya no existe, la punta se queda donde estaba.
        AnnotationPoint? Loose(AnnotationPoint? p) => p?.Target is null || a.Find(p.Target) is not null ? p : new(p.X, p.Y);
        source.Start = Loose(source.Start);
        source.End = Loose(source.End);
        var copy = AnnotationGeometry.Duplicate(a, source);
        if (x is { } tx && y is { } ty)
        {
            var b = copy.Bounds();
            copy.Shift(tx - (b.X0 + b.X1) / 2, ty - (b.Y0 + b.Y1) / 2);
        }
        return copy.Id;
    }
}
