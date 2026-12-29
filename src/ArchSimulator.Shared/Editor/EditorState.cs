using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Shared.Editor;

public enum SidePanel { Properties, Validation, Assistant, Rules }

/// <summary>Estado del editor: documento, selección, historial y resultados derivados.</summary>
public sealed class EditorState
{
    private const int MaxHistory = 100;
    private readonly List<string> _undo = [], _redo = [];
    private Evaluator _evaluator = new();
    private string _saved = "";

    public Architecture Arch { get; private set; } = new();
    public string? SelectedId { get; private set; }
    public Report Report { get; private set; }
    public List<TraceResult> Trace { get; private set; } = [];
    public ApplyResult? Preview { get; private set; }
    public Proposal? Pending { get; private set; }
    public SidePanel Panel { get; set; } = SidePanel.Properties;
    /// <summary>Servicio de la paleta listo para colocarse.</summary>
    public string? Armed { get; private set; }
    public bool Tracing { get; set; }
    public string TraceFrom { get; set; } = "";
    public string TraceTo { get; set; } = "";
    public HashSet<LinkKind> Hidden { get; } = [LinkKind.Rbac, LinkKind.Diagnostics, LinkKind.DnsLink, LinkKind.Association];
    public int DocumentVersion { get; private set; }

    public event Action? Changed;
    public EditorState() => Report = _evaluator.Evaluate(Arch, Today);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    public Architecture Shown => Preview?.Result ?? Arch;
    public Node? SelectedNode => Arch.Find(SelectedId);
    public Annotation? SelectedAnnotation => Arch.Annotations.FirstOrDefault(n => n.Id == SelectedId);
    /// <summary>Servicio o conexión seleccionados: lo que se puede validar.</summary>
    public string? SelectedElement => SelectedAnnotation is null ? SelectedId : null;
    public Link? SelectedLink => Arch.Links.FirstOrDefault(l => l.Id == SelectedId);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public AnnotationKind? ArmedAnnotation { get; private set; }
    public bool IsArmed => Armed is not null || ArmedAnnotation is not null;
    public bool HideAnnotations { get; set; }
    public TextLayout Text { get; } = new();
    public bool IsEmpty => Arch.Nodes.Count == 0 && Arch.Annotations.Count == 0;
    public bool Dirty => !IsEmpty && ArchJson.Serialize(Arch) != _saved;
    public IReadOnlyList<IRule> Rules => _evaluator.Rules;

    public void Notify() => Changed?.Invoke();

    public void Open(Architecture a, bool saved = false)
    {
        Arch = a;
        _undo.Clear(); _redo.Clear();
        _saved = saved ? ArchJson.Serialize(a) : "";
        SelectedId = null; Armed = null; ArmedAnnotation = null; Trace = []; Preview = null; Pending = null; TraceFrom = TraceTo = "";
        DocumentVersion++;
        Evaluate();
    }

    public void MarkSaved() { _saved = ArchJson.Serialize(Arch); Notify(); }
    public void SetCustomRules(IEnumerable<IRule> rules) { _evaluator = new(rules); Evaluate(); }

    public void Mutate(Action<Architecture> change)
    {
        if (Preview is not null) return;
        Snapshot();
        change(Arch);
        Evaluate();
    }

    /// <summary>Guarda el estado previo a un gesto que después muta el documento directamente.</summary>
    public void Snapshot()
    {
        _undo.Add(ArchJson.Serialize(Arch));
        if (_undo.Count > MaxHistory) _undo.RemoveAt(0);
        _redo.Clear();
    }

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);
    private void Step(List<string> from, List<string> to)
    {
        if (from.Count == 0 || Preview is not null) return;
        to.Add(ArchJson.Serialize(Arch));
        Arch = ArchJson.Deserialize(from[^1]);
        from.RemoveAt(from.Count - 1);
        if (SelectedNode is null && SelectedLink is null && SelectedAnnotation is null) SelectedId = null;
        Evaluate();
    }

    public void Evaluate()
    {
        AnnotationGeometry.Sync(Arch);
        Report = _evaluator.Evaluate(Arch, Today);
        if (Trace.Count > 0) RunTrace(false);
        Notify();
    }

    public void Select(string? id, bool showPanel = false)
    {
        SelectedId = id;
        if (showPanel) Panel = SidePanel.Properties;
        Notify();
    }

    public void Arm(string? service) { Armed = service; ArmedAnnotation = null; Notify(); }
    public void ArmAnnotation(AnnotationKind? kind) { ArmedAnnotation = kind; Armed = null; Notify(); }

    public Annotation PlaceAnnotation(AnnotationKind kind, double x, double y, Node? over)
    {
        Annotation n = null!;
        Mutate(a => { n = AnnotationGeometry.Create(kind, x, y, over); n.Id = a.NewId(kind.ToString().ToLowerInvariant()); a.Annotations.Add(n); });
        ArmedAnnotation = null; HideAnnotations = false;
        Select(n.Id, true);
        return n;
    }

    public void EditAnnotation(string id, Action<Annotation> change) => Mutate(a =>
    {
        if (a.Annotations.FirstOrDefault(n => n.Id == id) is not { } n) return;
        change(n);
        // Un texto vacío no se ve: quedaría perdido en el diagrama.
        if (n.Kind == AnnotationKind.Text && string.IsNullOrWhiteSpace(n.Text)) { a.Remove(id); if (SelectedId == id) SelectedId = null; return; }
        if (n.Text.Length > Annotation.MaxText) n.Text = n.Text[..Annotation.MaxText];
        n.Style = n.Style?.Clean() is { } s && s != Annotation.DefaultStyle(n.Kind) ? s : null;
        n.Fill = TextStyle.Hex(n.Fill); n.Stroke = TextStyle.Hex(n.Stroke);
    });

    /// <summary>Copia el formato del texto a las anotaciones del mismo tipo.</summary>
    public void SpreadAnnotationStyle(string id) => Mutate(a => { var s = a.Annotations.First(n => n.Id == id); foreach (var n in a.Annotations.Where(n => n.Kind == s.Kind)) n.Style = s.Style; });

    public void DuplicateSelected()
    {
        if (Preview is not null || SelectedAnnotation is not { } s || Arch.Annotations.Count >= Annotation.MaxCount) return;
        string id = "";
        Mutate(a => id = AnnotationGeometry.Duplicate(a, s).Id);
        Select(id);
    }

    public void SetLinkLabel(string id, string? text) => Mutate(a =>
    {
        text = text?.Trim();
        if (a.Links.FirstOrDefault(l => l.Id == id) is { } l) l.Label = string.IsNullOrEmpty(text) ? null : text.Length > Link.MaxLabel ? text[..Link.MaxLabel] : text;
    });

    public Node Place(string service, double cx, double cy, string? parent)
    {
        var def = ServiceCatalog.Get(service);
        var (w, h) = def.IsContainer ? service == "subnet" ? (260d, 150d) : (420d, 260d) : (AutoLayout.NodeW, AutoLayout.NodeH);
        Node node = null!;
        Mutate(a =>
        {
            var stem = service.ToLowerInvariant();
            var id = a.NewId(stem);
            node = new() { Id = id, Service = service, Name = id, Parent = parent, X = cx - w / 2, Y = cy - h / 2, W = w, H = h };
            a.Nodes.Add(node);
            Geometry.FitAncestors(a, node);
        });
        Armed = null;
        Select(node.Id, true);
        return node;
    }

    public void Connect(string from, string to, LinkKind kind)
    {
        string id = "";
        Mutate(a => { id = a.NewId(kind.ToString().ToLowerInvariant()); a.Links.Add(new() { Id = id, Kind = kind, From = from, To = to }); });
        Hidden.Remove(kind);
        Select(id, true);
    }

    public void DeleteSelected()
    {
        if (SelectedId is not { } id || Preview is not null) return;
        SelectedId = null;
        Mutate(a => a.Remove(id));
    }

    public void SetProp(string elementId, string key, string? value) => Mutate(a =>
    {
        var props = a.Find(elementId)?.Props ?? a.Links.FirstOrDefault(l => l.Id == elementId)?.Props;
        if (props is null) return;
        if (string.IsNullOrWhiteSpace(value)) props.Remove(key); else props[key] = value.Trim();
    });

    public void SetRoute(string id, LinkRoute? route) => Mutate(a => { if (a.Links.FirstOrDefault(l => l.Id == id) is { } l) l.Route = route?.Clean(); });

    public void SetLinkText(string id, TextStyle? style) => Mutate(a => { if (a.Links.FirstOrDefault(l => l.Id == id) is { } l) l.Text = style?.Clean() is { } s && s != TextStyle.LinkDefault ? s : null; });
    public void SpreadLinkText(string id) => Mutate(a => { var text = a.Links.First(l => l.Id == id).Text; foreach (var l in a.Links) l.Text = text; });

    public void SetText(string id, TextStyle? style) => Mutate(a => Geometry.SetText(a, a.Find(id)!, style));

    /// <summary>Copia el formato de un elemento a todos los iconos o a todos los contenedores.</summary>
    public void SpreadText(string id) => Mutate(a =>
    {
        var source = a.Find(id)!;
        foreach (var n in a.Nodes.Where(n => AutoLayout.IsContainer(n) == AutoLayout.IsContainer(source)).OrderByDescending(n => Geometry.Depth(a, n)).ToList()) Geometry.SetText(a, n, source.Text);
    });

    /// <summary>Convierte el documento abierto en la copia recién guardada. El historial pasa a ser de la copia: deshacer no puede volver a apuntar al original.</summary>
    public void BecomeCopy(Architecture copy)
    {
        foreach (var history in new[] { _undo, _redo })
            for (var i = 0; i < history.Count; i++)
            {
                var a = ArchJson.Deserialize(history[i]);
                a.Id = copy.Id; a.Name = copy.Name;
                history[i] = ArchJson.Serialize(a);
            }
        Arch.Id = copy.Id; Arch.Name = copy.Name;
        MarkSaved();
    }

    public void Fix(PropFix f) => SetProp(f.ElementId, f.Key, f.Value);

    // ---- traza
    public void RunTrace(bool notify = true)
    {
        Trace = Arch.Find(TraceFrom) is null || Arch.Find(TraceTo) is null || TraceFrom == TraceTo ? [] : new TraceEngine(Arch).TraceChain(TraceRequest());
        if (notify) Notify();
    }

    public string TraceProtocol { get; set; } = "Tcp";
    public int? TracePort { get; set; }
    public bool TraceIdentity { get; set; } = true;

    private TraceRequest TraceRequest()
    {
        var ix = new ArchIndex(Arch);
        var direct = Arch.Links.FirstOrDefault(l => l.Kind == LinkKind.Traffic && l.From == TraceFrom && l.To == TraceTo);
        var port = TracePort ?? (direct is not null ? new TraceEngine(ix).PortOf(direct, 443)
            : ix.Def(ix.Host(ix.Node(TraceTo)!)) is { Ports.Length: > 0 } d ? d.Ports[0].Port : 443);
        return new(TraceFrom, TraceTo, TraceProtocol, port, TraceIdentity);
    }

    public void StartTrace(string from, string to) { if (!Tracing) DocumentVersion++; Tracing = true; TraceFrom = from; TraceTo = to; TracePort = null; RunTrace(); }
    public void OpenTrace() { Tracing = true; DocumentVersion++; Notify(); }
    public void CloseTrace() { Tracing = false; DocumentVersion++; Trace = []; Notify(); }

    // ---- propuestas
    public void ShowProposal(Proposal p)
    {
        Pending = p;
        Preview = ProposalApplier.Apply(Arch, p);
        SelectedId = null;
        DocumentVersion++;
        Notify();
    }

    public void AcceptProposal()
    {
        if (Preview is not { } r) return;
        Preview = null; Pending = null;
        Snapshot();
        Arch = r.Result;
        Evaluate();
    }

    public void DiscardProposal() { Preview = null; Pending = null; DocumentVersion++; Notify(); }
}

public static class Geometry
{
    public static bool Contains(Node n, double x, double y) => x >= n.X && x <= n.X + n.W && y >= n.Y && y <= n.Y + n.H;

    public static int Depth(Architecture a, Node n)
    {
        var d = 0;
        for (var p = a.Find(n.Parent); p is not null; p = a.Find(p.Parent)) d++;
        return d;
    }

    public static IEnumerable<Node> Descendants(Architecture a, Node n)
    {
        foreach (var c in a.Nodes.Where(c => c.Parent == n.Id).ToList())
        {
            yield return c;
            foreach (var g in Descendants(a, c)) yield return g;
        }
    }

    /// <summary>Contenedor más interno bajo el punto que admite el servicio.</summary>
    public static Node? DropTarget(Architecture a, string service, double x, double y, Node? moving = null)
    {
        var skip = moving is null ? [] : Descendants(a, moving).Append(moving).ToHashSet();
        return a.Nodes.Where(n => AutoLayout.IsContainer(n) && !skip.Contains(n) && Contains(n, x, y) && ServiceCatalog.CanContain(n.Service, service))
            .OrderByDescending(n => Depth(a, n)).ThenBy(n => n.W * n.H).FirstOrDefault();
    }

    public static void Move(Architecture a, Node n, double dx, double dy, IEnumerable<Annotation>? carried = null)
    {
        foreach (var x in carried ?? []) x.Shift(dx, dy);
        var moved = Descendants(a, n).Append(n).ToList();
        foreach (var c in moved) { c.X += dx; c.Y += dy; }
        // Una línea con los dos extremos dentro de lo que se mueve conserva su forma.
        var ids = moved.Select(c => c.Id).ToHashSet();
        foreach (var l in a.Links.Where(l => l.Route is { Bends.Count: > 0 } && ids.Contains(l.From) && ids.Contains(l.To)))
            l.Route = l.Route! with { Bends = [.. l.Route.Bends.Select(b => new LinkBend(b.X + dx, b.Y + dy))] };
    }

    public static void FitAncestors(Architecture a, Node n)
    {
        for (var (c, p) = (n, a.Find(n.Parent)); p is not null; (c, p) = (p, a.Find(p.Parent)))
        {
            var x = Math.Min(p.X, c.X - AutoLayout.Pad); var y = Math.Min(p.Y, c.Y - AutoLayout.Header(p));
            p.W = Math.Max(p.X + p.W, c.X + c.W + AutoLayout.Pad) - x; p.H = Math.Max(p.Y + p.H, c.Y + c.H + AutoLayout.Pad) - y;
            p.X = x; p.Y = y;
        }
    }

    public const double MinScale = .8, MaxScale = 4;

    /// <summary>Lado del icono: lo que queda del nodo tras el margen y las dos líneas de texto.</summary>
    public static double IconSize(double h, double text) => Math.Max(16, h - 8 - 3 * text);
    /// <summary>Altura del centro del icono, donde está el punto de conexión.</summary>
    public static double PortY(double h, double text) => 8 + IconSize(h, text) / 2;

    /// <summary>Lleva la esquina inferior derecha hacia el punto. Los iconos mantienen la proporción.</summary>
    public static void Resize(Architecture a, Node n, double x, double y)
    {
        if (!AutoLayout.IsContainer(n))
        {
            var (w, h) = BaseSize(AutoLayout.TextSize(n));
            var s = Math.Clamp(Math.Max((x - n.X) / w, (y - n.Y) / h), MinScale, MaxScale);
            n.W = w * s; n.H = h * s;
            return;
        }
        var kids = a.Nodes.Where(c => c.Parent == n.Id).ToList();
        n.W = Math.Max(x - n.X, Math.Max(140, kids.Count == 0 ? 0 : kids.Max(c => c.X + c.W) + 8 - n.X));
        n.H = Math.Max(y - n.Y, Math.Max(80, kids.Count == 0 ? 0 : kids.Max(c => c.Y + c.H) + 8 - n.Y));
    }

    /// <summary>Tamaño de un icono sin escalar. Con más texto se ensancha para que el nombre siga cabiendo.</summary>
    private static (double W, double H) BaseSize(double text) => (AutoLayout.NodeW * Math.Max(1, text / TextStyle.DefaultSize), AutoLayout.NodeH + 3 * (text - TextStyle.DefaultSize));

    /// <summary>Cambia el formato y hace sitio al texto: el icono no encoge y el título no tapa el contenido.</summary>
    public static void SetText(Architecture a, Node n, TextStyle? style)
    {
        var before = AutoLayout.TextSize(n);
        style = style?.Clean();
        n.Text = style == new TextStyle() ? null : style;
        var after = AutoLayout.TextSize(n);
        if (before == after) return;
        if (AutoLayout.IsContainer(n))
        {
            n.W = Math.Max(n.W, AutoLayout.TitleWidth(n));
            foreach (var c in a.Nodes.Where(c => c.Parent == n.Id).ToList()) FitAncestors(a, c);
        }
        else
        {
            var width = BaseSize(after).W / BaseSize(before).W;
            n.X -= n.W * (width - 1) / 2; n.W *= width; n.H += 3 * (after - before);
        }
        FitAncestors(a, n);
    }

    /// <summary>Separación entre el centro del icono y el inicio automático de sus líneas.</summary>
    public static double Reach(Node n) => AutoLayout.IsContainer(n) ? 30 : Math.Max(20, IconSize(n.H, AutoLayout.TextSize(n)) / 2 + 10);

    public static (double X, double Y) Center(Node n) => (n.X + n.W / 2, n.Y + (AutoLayout.IsContainer(n) ? 6 + AutoLayout.TextSize(n) * .75 : PortY(n.H, AutoLayout.TextSize(n)) + 6));
}
