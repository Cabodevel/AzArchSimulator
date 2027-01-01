using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Shared.Editor;

public enum SidePanel
{
    Properties,
    Validation,
    Network,
    Analysis,
    Assistant,
    Rules,
}

/// <summary>Estado del editor: documento, selección, historial y resultados derivados.</summary>
public sealed partial class EditorState
{
    private const int MaxHistory = 100;
    private readonly List<string> _undo = [],
        _redo = [];
    private Evaluator _evaluator = new();
    private string _saved = "",
        _opened = "";

    public Architecture Arch { get; private set; } = new();

    /// <summary>Elemento principal de la selección: el que muestran los paneles.</summary>
    public string? SelectedId
    {
        get;
        private set
        {
            field = value;
            _also.Clear();
        }
    }
    public Report Report { get; private set; }
    public List<TraceResult> Trace { get; private set; } = [];
    public ApplyResult? Preview { get; private set; }
    public Proposal? Pending { get; private set; }
    public SidePanel Panel { get; set; } = SidePanel.Properties;

    /// <summary>Se están respondiendo las preguntas para preparar la red.</summary>
    public bool Preparing { get; set; }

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
    public bool CanUndo => _undo.Count > 0 && Preview is null;
    public bool CanRedo => _redo.Count > 0 && Preview is null;
    public AnnotationKind? ArmedAnnotation { get; private set; }
    public bool IsArmed => Armed is not null || ArmedAnnotation is not null;
    public bool HideAnnotations { get; set; }
    public TextLayout Text { get; } = new();
    public bool IsEmpty => Arch.Nodes.Count == 0 && Arch.Annotations.Count == 0;
    public bool Dirty => Unsaved().Dirty;

    /// <summary>Hay cambios hechos aquí que se perderían. Una plantilla recién abierta no está guardada, pero tampoco tiene nada que perder.</summary>
    public bool HasWork => Unsaved().Work;

    /// <summary><see cref="Dirty"/> y <see cref="HasWork"/> a la vez: comparar obliga a serializar el diseño entero.</summary>
    public (bool Dirty, bool Work) Unsaved()
    {
        if (IsEmpty)
            return (false, false);
        var now = ArchJson.Serialize(Arch);
        return (now != _saved, now != _saved && now != _opened);
    }

    public IReadOnlyList<IRule> Rules => _evaluator.Rules;

    public void Notify() => Changed?.Invoke();

    public void Open(Architecture a, bool saved = false)
    {
        Arch = a;
        _undo.Clear();
        _redo.Clear();
        _opened = ArchJson.Serialize(a);
        _saved = saved ? _opened : "";
        SelectedId = null;
        Armed = null;
        ArmedAnnotation = null;
        Trace = [];
        Preview = null;
        Comparison = null;
        _outage = null;
        _prices = null;
        Pending = null;
        Preparing = false;
        TraceFrom = TraceTo = "";
        DocumentVersion++;
        Evaluate();
    }

    /// <summary>Abre unos cambios que no llegaron a guardarse.</summary>
    /// <param name="saved">El proyecto tal como se guardó, si existe.</param>
    public void Recover(Architecture draft, Architecture? saved)
    {
        Open(draft);
        _opened = "";
        _saved = saved is null ? "" : ArchJson.Serialize(saved);
        Notify();
    }

    public void MarkSaved()
    {
        _saved = ArchJson.Serialize(Arch);
        Notify();
    }

    public void SetCustomRules(IEnumerable<IRule> rules)
    {
        _evaluator = new(rules);
        Evaluate();
    }

    public void Mutate(Action<Architecture> change)
    {
        if (Preview is not null)
            return;
        Snapshot();
        change(Arch);
        Evaluate();
    }

    /// <summary>Guarda el estado previo a un gesto que después muta el documento directamente.</summary>
    public void Snapshot()
    {
        _undo.Add(ArchJson.Serialize(Arch));
        string? oldest = null;
        if (_undo.Count > MaxHistory)
        {
            oldest = _undo[0];
            _undo.RemoveAt(0);
        }
        _lost = (oldest, [.. _redo]);
        _redo.Clear();
    }

    /// <summary>Lo que el último <see cref="Snapshot"/> quitó del historial, por si el gesto se interrumpe.</summary>
    private (string? Oldest, string[] Redo) _lost = (null, []);

    /// <summary>Deshace un gesto interrumpido, como si no hubiera empezado: el historial queda como estaba.</summary>
    public void Revert()
    {
        if (_undo.Count == 0)
            return;
        Arch = ArchJson.Deserialize(_undo[^1]);
        _undo.RemoveAt(_undo.Count - 1);
        if (_lost.Oldest is { } oldest)
            _undo.Insert(0, oldest);
        _redo.AddRange(_lost.Redo);
        _lost = (null, []);
        Evaluate();
    }

    /// <summary>Lo que se acaba de completar solo. Vacío después de cualquier otro cambio.</summary>
    public string Notice { get; private set; } = "";

    private void Say(string text)
    {
        Notice = text;
        if (text.Length > 0)
            Notify();
    }

    /// <summary>Completa lo que solo tiene una respuesta y coloca lo nuevo cerca. Devuelve cómo contarlo.</summary>
    private string Complete(Architecture a, IReadOnlyCollection<string> touched)
    {
        var done = ConnectAdvisor.Complete(a, touched);
        foreach (var (node, near) in done.Added)
            Geometry.PlaceNear(a, node, near);
        if (done.Added.Count > 0)
            Hidden.Remove(LinkKind.DnsLink);
        return string.Join(" ", done.Notes);
    }

    /// <summary>Termina un movimiento: completa lo que ha cambiado de contenedor.</summary>
    public void FinishMove(IReadOnlyCollection<string> rehoused)
    {
        var said = rehoused.Count > 0 ? Complete(Arch, rehoused) : "";
        Evaluate();
        Say(said);
    }

    public void Undo() => Step(_undo, _redo);

    public void Redo() => Step(_redo, _undo);

    private void Step(List<string> from, List<string> to)
    {
        if (from.Count == 0 || Preview is not null)
            return;
        to.Add(ArchJson.Serialize(Arch));
        Arch = ArchJson.Deserialize(from[^1]);
        from.RemoveAt(from.Count - 1);
        if (SelectedNode is null && SelectedLink is null && SelectedAnnotation is null)
            SelectedId = null;
        Evaluate();
    }

    /// <summary>Qué ha cambiado con el último arreglo. Nulo después de cualquier otro cambio.</summary>
    public Impact? LastImpact { get; private set; }

    /// <summary>Qué cambiaría al aplicar la propuesta que se está viendo.</summary>
    public Impact? PreviewImpact { get; private set; }

    /// <summary>Hace el cambio y cuenta su efecto.</summary>
    private void Measure(Action change)
    {
        var before = Report;
        change();
        if (ReferenceEquals(before, Report))
            return;
        LastImpact = Impact.Between(before, Report);
        Notify();
    }

    public void Evaluate()
    {
        LastImpact = null;
        Notice = "";
        AnnotationGeometry.Sync(Arch);
        Report = _evaluator.Evaluate(Arch, Today);
        if (Trace.Count > 0)
            RunTrace(false);
        Notify();
    }

    public void Select(string? id, bool showPanel = false)
    {
        SelectedId = id;
        if (showPanel)
            Panel = SidePanel.Properties;
        Notify();
    }

    /// <summary>Elemento que hay que llevar a la vista.</summary>
    /// <param name="Center">Falso: el lienzo solo se mueve si no se ve bien.</param>
    /// <param name="Turn">Cambia con cada petición, aunque el elemento sea el mismo.</param>
    public readonly record struct RevealRequest(string? Id, bool Center, int Turn);

    public RevealRequest Revealed { get; private set; }

    /// <summary>Selecciona un elemento y lo lleva a la vista. Si está en una capa oculta, la muestra.</summary>
    public void Reveal(string id, bool center = false)
    {
        if (Shown.Links.FirstOrDefault(l => l.Id == id) is { } link)
            Hidden.Remove(link.Kind);
        else if (Shown.Annotations.Any(n => n.Id == id))
            HideAnnotations = false;
        Revealed = new(id, center, Revealed.Turn + 1);
        Select(id);
    }

    /// <summary>Encaja el diagrama entero en la ventana.</summary>
    public void FitView()
    {
        DocumentVersion++;
        Notify();
    }

    public void Arm(string? service)
    {
        Armed = service;
        ArmedAnnotation = null;
        Notify();
    }

    public void ArmAnnotation(AnnotationKind? kind)
    {
        ArmedAnnotation = kind;
        Armed = null;
        Notify();
    }

    public Annotation PlaceAnnotation(AnnotationKind kind, double x, double y, Node? over)
    {
        Annotation n = null!;
        Mutate(a =>
        {
            n = AnnotationGeometry.Create(kind, x, y, over);
            n.Id = a.NewId(kind.ToString().ToLowerInvariant());
            a.Annotations.Add(n);
        });
        ArmedAnnotation = null;
        HideAnnotations = false;
        Select(n.Id, true);
        return n;
    }

    public void EditAnnotation(string id, Action<Annotation> change) =>
        Mutate(a =>
        {
            if (a.Annotations.FirstOrDefault(n => n.Id == id) is not { } n)
                return;
            change(n);
            // Un texto vacío no se ve: quedaría perdido en el diagrama.
            if (n.Kind == AnnotationKind.Text && string.IsNullOrWhiteSpace(n.Text))
            {
                a.Remove(id);
                if (SelectedId == id)
                    SelectedId = null;
                return;
            }
            if (n.Text.Length > Annotation.MaxText)
                n.Text = n.Text[..Annotation.MaxText];
            n.Style = n.Style?.Clean() is { } s && s != Annotation.DefaultStyle(n.Kind) ? s : null;
            n.Fill = TextStyle.Hex(n.Fill);
            n.Stroke = TextStyle.Hex(n.Stroke);
        });

    /// <summary>Copia el formato del texto a las anotaciones del mismo tipo.</summary>
    public void SpreadAnnotationStyle(string id) =>
        Mutate(a =>
        {
            var s = a.Annotations.First(n => n.Id == id);
            foreach (var n in a.Annotations.Where(n => n.Kind == s.Kind))
                n.Style = s.Style;
        });

    public void DuplicateSelected()
    {
        if (Preview is not null || SelectedAnnotation is not { } s || Arch.Annotations.Count >= Annotation.MaxCount)
            return;
        string id = "";
        Mutate(a => id = AnnotationGeometry.Duplicate(a, s).Id);
        Select(id);
    }

    public void SetLinkLabel(string id, string? text) =>
        Mutate(a =>
        {
            text = text?.Trim();
            if (a.Links.FirstOrDefault(l => l.Id == id) is { } l)
                l.Label =
                    string.IsNullOrEmpty(text) ? null
                    : text.Length > Link.MaxLabel ? text[..Link.MaxLabel]
                    : text;
        });

    public Node Place(string service, double cx, double cy, string? parent)
    {
        var def = ServiceCatalog.Get(service);
        var (w, h) = def.IsContainer
            ? service == "subnet"
                ? (260d, 150d)
                : def.Expandable
                    ? (Geometry.OpenW, Geometry.OpenH)
                    : (420d, 260d)
            : (AutoLayout.NodeW, AutoLayout.NodeH);
        Node node = null!;
        Mutate(a =>
        {
            var stem = service.ToLowerInvariant();
            var id = a.NewId(stem);
            node = new()
            {
                Id = id,
                Service = service,
                Name = id,
                Parent = parent,
                Open = def.Expandable,
                X = cx - w / 2,
                Y = cy - h / 2,
                W = w,
                H = h,
            };
            if (Grid)
            {
                var by = Alignment.ToGrid(node);
                (node.X, node.Y) = (node.X + by.X, node.Y + by.Y);
            }
            a.Nodes.Add(node);
            if (a.Find(parent) is { Open: false } host && Geometry.Expandable(host))
                Geometry.PutInside(a, host, node);
            else
                Geometry.FitAncestors(a, node);
            Geometry.SendBehindCovered(a, node);
            Complete(a, [node.Id]);
        });
        Armed = null;
        Select(node.Id, true);
        return node;
    }

    /// <summary>Añade lo que ejecuta un clúster de AKS o un entorno de Container Apps.</summary>
    public void AddInside(string hostId)
    {
        if (Preview is not null || Arch.Find(hostId) is not { } host || Geometry.ChildOf(host) is not { } service)
            return;
        string id = "";
        Mutate(a =>
        {
            id = a.NewId(service.ToLowerInvariant());
            var node = new Node
            {
                Id = id,
                Service = service,
                Name = id,
                W = AutoLayout.NodeW,
                H = AutoLayout.NodeH,
            };
            a.Nodes.Add(node);
            Geometry.PutInside(a, a.Find(hostId)!, node);
        });
        Select(id, true);
    }

    public void SetOpen(string id, bool open) =>
        Mutate(a =>
        {
            if (open)
                Geometry.Open(a, a.Find(id)!);
            else
                Geometry.Close(a, a.Find(id)!);
        });

    public void Connect(string from, string to, LinkKind kind)
    {
        if (Arch.Find(from) is not { } start || Arch.Find(to) is not { } end)
            return;
        if (LinkRules.Reversed(kind, start, end))
            (from, to) = (to, from);
        string id = "";
        var said = "";
        Mutate(a =>
        {
            id = a.NewId(kind.ToString().ToLowerInvariant());
            a.Links.Add(
                new()
                {
                    Id = id,
                    Kind = kind,
                    From = from,
                    To = to,
                }
            );
            said = Complete(a, [id]);
        });
        Hidden.Remove(kind);
        Say(said);
        Select(id, true);
    }

    public void DeleteSelected()
    {
        if (SelectedId is not { } id || Preview is not null)
            return;
        var ids = Selection;
        SelectedId = null;
        Mutate(a =>
        {
            foreach (var x in ids.DefaultIfEmpty(id))
                a.Remove(x);
        });
    }

    public void SetProp(string elementId, string key, string? value)
    {
        var said = "";
        Mutate(a =>
        {
            var props = a.Find(elementId)?.Props ?? a.Links.FirstOrDefault(l => l.Id == elementId)?.Props;
            if (props is null)
                return;
            if (string.IsNullOrWhiteSpace(value))
                props.Remove(key);
            else
                props[key] = key == "region" ? RegionCatalog.Canonical(value)! : value.Trim();
            // Con el subrecurso ya se sabe qué DNS necesita.
            if (key == "groupId" && props.ContainsKey(key))
                said = Complete(a, [elementId]);
        });
        Say(said);
    }

    public void SetRoute(string id, LinkRoute? route) =>
        Mutate(a =>
        {
            if (a.Links.FirstOrDefault(l => l.Id == id) is { } l)
                l.Route = route?.Clean();
        });

    public void SetLinkText(string id, TextStyle? style) =>
        Mutate(a =>
        {
            if (a.Links.FirstOrDefault(l => l.Id == id) is { } l)
                l.Text = style?.Clean() is { } s && s != TextStyle.LinkDefault ? s : null;
        });

    public void SpreadLinkText(string id) =>
        Mutate(a =>
        {
            var text = a.Links.First(l => l.Id == id).Text;
            foreach (var l in a.Links)
                l.Text = text;
        });

    public void SetText(string id, TextStyle? style) => Mutate(a => Geometry.SetText(a, a.Find(id)!, style));

    /// <summary>Copia el formato de un elemento a todos los iconos o a todos los contenedores.</summary>
    public void SpreadText(string id) =>
        Mutate(a =>
        {
            var source = a.Find(id)!;
            foreach (
                var n in a.Nodes.Where(n => AutoLayout.IsContainer(n) == AutoLayout.IsContainer(source)).OrderByDescending(n => Geometry.Depth(a, n)).ToList()
            )
                Geometry.SetText(a, n, source.Text);
        });

    /// <summary>Cambia el color de un contenedor. Nulo: el de su tipo.</summary>
    public void SetColors(string id, string? fill, string? stroke) =>
        Mutate(a =>
        {
            var n = a.Find(id)!;
            (n.Fill, n.Stroke) = (TextStyle.Hex(fill), TextStyle.Hex(stroke));
        });

    /// <summary>Copia el color a los contenedores del mismo tipo.</summary>
    public void SpreadColors(string id) =>
        Mutate(a =>
        {
            var source = a.Find(id)!;
            foreach (var n in a.Nodes.Where(n => n.Service == source.Service))
                (n.Fill, n.Stroke) = (source.Fill, source.Stroke);
        });

    /// <summary>Convierte el documento abierto en la copia recién guardada. El historial pasa a ser de la copia: deshacer no puede volver a apuntar al original.</summary>
    public void BecomeCopy(Architecture copy)
    {
        foreach (var history in new[] { _undo, _redo })
            for (var i = 0; i < history.Count; i++)
            {
                var a = ArchJson.Deserialize(history[i]);
                a.Id = copy.Id;
                a.Name = copy.Name;
                history[i] = ArchJson.Serialize(a);
            }
        Arch.Id = copy.Id;
        Arch.Name = copy.Name;
        MarkSaved();
    }

    public void Fix(PropFix f) => Measure(() => SetProp(f.ElementId, f.Key, f.Value));

    /// <summary>Enseña varios arreglos como una propuesta: nada cambia hasta aceptarla y se deshace de una vez.</summary>
    public void ShowFixes(IReadOnlyCollection<PropFix> fixes)
    {
        if (fixes.Count > 0 && Preview is null)
            ShowProposal(
                new()
                {
                    Summary = fixes.Count == 1 ? "Un arreglo de la validación." : $"{fixes.Count} arreglos de la validación.",
                    Set =
                    [
                        .. fixes.Select(f => new SetOp
                        {
                            Id = f.ElementId,
                            Key = f.Key,
                            Value = f.Value,
                        }),
                    ],
                }
            );
    }

    /// <summary>Rellena un dato de un elemento, de una conexión o de la arquitectura.</summary>
    public void Declare(string element, string key, string? value) =>
        Measure(() =>
        {
            if (element != Guidance.Meta)
                SetProp(element, key, value);
            else
                Mutate(a =>
                {
                    if (!string.IsNullOrWhiteSpace(value))
                        ProposalApplier.SetMeta(a.Meta, new() { Key = key, Value = value.Trim() });
                    else
                        Guidance.ClearMeta(a.Meta, key);
                });
        });

    // ---- traza
    public void RunTrace(bool notify = true)
    {
        if (Arch.Find(TraceFrom) is null || Arch.Find(TraceTo) is null || TraceFrom == TraceTo)
            Trace = [];
        else if (TracedRequirement is { } r && new TraceEngine(Arch).Check(r).Legs is { Count: > 0 } legs)
            Trace = legs;
        else
            Trace = new TraceEngine(Arch).TraceChain(TraceRequest());
        if (notify)
            Notify();
    }

    private string? _traced;

    /// <summary>El requisito cuya traza se ve, mientras no se cambien los datos del formulario.</summary>
    public Requirement? TracedRequirement =>
        Arch.Requirements.FirstOrDefault(r =>
            r.Id == _traced
            && r.From == TraceFrom
            && r.To == TraceTo
            && r.Port == TracePort
            && (r.Port is null || r.Protocol == TraceProtocol)
            && TraceIdentity == (r.Kind == RequirementKind.MustReach)
        );

    public string TraceProtocol { get; set; } = "Tcp";
    public int? TracePort { get; set; }
    public bool TraceIdentity { get; set; } = true;

    private TraceRequest TraceRequest()
    {
        var ix = new ArchIndex(Arch);
        var direct = Arch.Links.FirstOrDefault(l => l.Kind == LinkKind.Traffic && l.From == TraceFrom && l.To == TraceTo);
        var port = TracePort
            ?? (
                direct is not null ? new TraceEngine(ix).PortOf(direct, 443)
                : ix.Def(ix.Host(ix.Node(TraceTo)!)) is { Ports.Length: > 0 } d ? d.Ports[0].Port
                : 443
            );
        return new(TraceFrom, TraceTo, TraceProtocol, port, TraceIdentity);
    }

    public void StartTrace(string from, string to)
    {
        _outage = null;
        if (!Tracing)
            DocumentVersion++;
        Tracing = true;
        TraceFrom = from;
        TraceTo = to;
        TracePort = null;
        _traced = null;
        RunTrace();
    }

    /// <summary>Enseña el camino que demuestra el estado del requisito.</summary>
    public void StartTrace(Requirement r)
    {
        _outage = null;
        if (!Tracing)
            DocumentVersion++;
        Tracing = true;
        (TraceFrom, TraceTo, TraceProtocol, TracePort) = (r.From, r.To, r.Protocol, r.Port);
        TraceIdentity = r.Kind == RequirementKind.MustReach;
        _traced = r.Id;
        RunTrace();
    }

    /// <summary>Elementos entre los que se puede trazar.</summary>
    public IEnumerable<Node> Endpoints =>
        Arch
            .Nodes.Where(n =>
                ServiceCatalog.Find(n.Service) is { } d
                && (
                    d.Placement != Placement.None && n.Service is not ("privateEndpoint" or "policy" or "defender" or "sentinel" or "monitor")
                    || n.Service is "onPremises" or "agentService" or "foundryModel"
                )
            )
            .OrderBy(n => n.Name);

    // ---- requisitos de tráfico
    /// <summary>Falso si ya existe, si los extremos no valen o si no caben más.</summary>
    public bool Require(Requirement r)
    {
        if (Preview is not null || r.From == r.To || Arch.Find(r.From) is null || Arch.Find(r.To) is null)
            return false;
        if (Arch.Requirements.Count >= Requirement.MaxCount || Arch.Requirements.Any(r.Same))
            return false;
        Mutate(a => a.Requirements.Add(r));
        return true;
    }

    /// <summary>Servicios de datos sin el requisito de que Internet no llegue a ellos.</summary>
    public IEnumerable<Requirement> UnprotectedData =>
        from net in Arch.Nodes
        where net.Service == "internet"
        from n in Arch.Nodes
        where ServiceCatalog.Find(n.Service) is { Category: Category.Datos, IsGroup: false, Ports.Length: > 0 }
        where !Arch.Requirements.Any(r => r.Kind == RequirementKind.MustNotReach && r.Port is null && r.From == net.Id && r.To == n.Id)
        select new Requirement
        {
            Kind = RequirementKind.MustNotReach,
            From = net.Id,
            To = n.Id,
            Reason = "Los datos no se exponen a Internet.",
        };

    public void ProtectData()
    {
        var add = UnprotectedData.Take(Requirement.MaxCount - Arch.Requirements.Count).ToList();
        if (add.Count > 0)
            Mutate(a => a.Requirements.AddRange(add));
    }

    public void OpenTrace()
    {
        _outage = null;
        Tracing = true;
        DocumentVersion++;
        Notify();
    }

    public void CloseTrace()
    {
        Tracing = false;
        DocumentVersion++;
        Trace = [];
        Notify();
    }

    // ---- decisiones
    /// <summary>Añade una decisión en blanco. Nulo si no caben más.</summary>
    /// <param name="element">Elemento al que afecta, o nulo si no es de ninguno en concreto.</param>
    public Decision? AddDecision(string? element, DateOnly date)
    {
        if (Preview is not null || Arch.Decisions.Count >= Decision.MaxCount)
            return null;
        var d = new Decision { Date = date, Elements = element is null ? [] : [element] };
        Mutate(a => a.Decisions.Add(d));
        return d;
    }

    public void EditDecision(string id, Action<Decision> change) =>
        Mutate(a =>
        {
            if (a.Decisions.FirstOrDefault(d => d.Id == id) is not { } d)
                return;
            change(d);
            d.Clean(a.Exists);
        });

    // ---- propuestas
    private string? _returnTo;

    /// <summary>Enseña una propuesta sobre el lienzo, sin aplicarla.</summary>
    /// <param name="returnTo">Elemento que se vuelve a seleccionar al terminar. La propuesta se ve entonces en «Propiedades».</param>
    public void ShowProposal(Proposal p, string? returnTo = null)
    {
        _returnTo = returnTo;
        if (returnTo is not null)
            Panel = SidePanel.Properties;
        Comparison = null;
        Pending = p;
        Preview = ProposalApplier.Apply(Arch, p);
        PreviewImpact = Impact.Between(Report, _evaluator.Evaluate(Preview.Result, Today));
        SelectedId = null;
        DocumentVersion++;
        Notify();
    }

    /// <summary>El icono o la conexión desde donde se pidió la propuesta, si sigue existiendo.</summary>
    private string? Origin => Arch.Find(_returnTo)?.Id ?? Arch.Links.FirstOrDefault(l => l.Id == _returnTo)?.Id;

    public void AcceptProposal()
    {
        if (Preview is not { } r)
            return;
        Preview = null;
        Pending = null;
        Snapshot();
        Arch = r.Result;
        SelectedId = Origin;
        Measure(Evaluate);
    }

    public void DiscardProposal()
    {
        Preview = null;
        Pending = null;
        SelectedId ??= Origin;
        DocumentVersion++;
        Notify();
    }
}
