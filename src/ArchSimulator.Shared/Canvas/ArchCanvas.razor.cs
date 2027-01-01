using System.Globalization;
using ArchSimulator.Core.Availability;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;
using ArchSimulator.Shared.Editor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ArchSimulator.Shared.Canvas;

public sealed partial class ArchCanvas
{
    /// <summary>Borde que se arrastra para cambiar el tamaño, y su distancia al puntero.</summary>
    private Edge _edge;
    private double _grabX,
        _grabY;

    private bool Resizable(Node n) => Marks(n) && !State.IsMultiple && State.Preview is null;

    private enum Mode
    {
        None,
        Pan,
        Drag,
        Resize,
        Connect,
        LinkStart,
        LinkEnd,
        Bend,
        Annotate,
        Marquee,
    }

    private static readonly (string, LinkKind[])[] Layers =
    [
        ("Tráfico", [LinkKind.Traffic, LinkKind.AgentTool]),
        ("Red", [LinkKind.Peering, LinkKind.VnetIntegration, LinkKind.PrivateEndpoint]),
        ("DNS", [LinkKind.DnsLink]),
        ("NSG y rutas", [LinkKind.Association]),
        ("Roles", [LinkKind.Rbac]),
        ("Logs", [LinkKind.Diagnostics]),
    ];

    [CascadingParameter]
    public EditorState State { get; set; } = default!;

    private ElementReference _svg;
    private IJSObjectReference? _mod;
    private Mode _mode;
    private string? _active;
    private double _tx = 20,
        _ty = 20,
        _z = 1,
        _px,
        _py,
        _lastX,
        _lastY,
        _cx,
        _cy;
    private bool _moved,
        _snapped,
        _newBend;
    private const double MinReadable = .7;
    private int _bend;

    /// <summary>Las esquinas al empezar a arrastrar un tramo. Nulo: se arrastra un punto de curva.</summary>
    private List<(double X, double Y)>? _corners;

    /// <summary>Cierra el menú, el selector o lo que se iba a colocar. Falso si no había nada.</summary>
    public bool CloseFloating()
    {
        if (_menu is null && _choices is null && !State.IsArmed)
            return false;
        _menu = null;
        _choices = null;
        State.Arm(null);
        return true;
    }

    private double[] _rect = [0, 0, 1000, 600, 0];

    /// <summary>Alto que queda libre por encima de los controles del lienzo.</summary>
    private double FreeHeight => _rect[3] - Math.Max(96, _rect[4] + 40);
    private Node? _drop;
    private readonly AnnotationDrag _anno = new();
    private readonly TouchPoints _touches = new();

    /// <summary>Ha habido dos dedos: lo que quede del gesto no edita nada.</summary>
    private bool _pinched;

    /// <summary>Cuánto crecen las zonas sensibles con el puntero de este gesto.</summary>
    private double _reach = 1;

    /// <summary>Cambia cuando la pulsación en curso deja de poder ser larga.</summary>
    private int _press;
    private double _pressX,
        _pressY;
    private DateTime _touchedAt;

    /// <summary>Diseño en el que se está eligiendo varios. Al abrir otro, deja de valer.</summary>
    private string? _pickingIn;

    private bool Picking => _pickingIn == A.Id && A.Nodes.Count > 0;
    private List<Annotation> _carried = [];

    // Arrastre: siempre se calcula desde donde empezó, para que los ajustes no acumulen error.
    private double _fromX,
        _fromY,
        _doneX,
        _doneY;
    private List<Node> _dragged = [];
    private HashSet<string> _moving = [];
    private List<Guide> _guides = [];
    private Annotation? _editing;
    private ElementReference _editor;
    private string _draft = "";
    private bool _focus,
        _measuring;
    private List<LinkKind>? _choices;
    private string _choiceTo = "";

    private string ChoiceText(LinkKind k) =>
        A.Find(_active) is { } from && A.Find(_choiceTo) is { } to ? LinkRules.Describe(k, from, to) : ServiceCatalog.Links[k].Label;

    private string? _note;
    private DotNetObjectReference<ArchCanvas>? _self;
    private int _version = -1;
    private Dictionary<string, int> _levels = [];
    private Report? _levelsOf;

    private Architecture A => State.Shown;
    private string View => $"translate({N(_tx)} {N(_ty)}) scale({_z.ToString("0.###", CultureInfo.InvariantCulture)})";
    private IEnumerable<Node> Ordered => Geometry.PaintOrder(A);
    private IEnumerable<Link> VisibleLinks => A.Links.Where(l => !State.Hidden.Contains(l.Kind) && A.Find(l.From) is not null && A.Find(l.To) is not null);

    private IEnumerable<Annotation> Notes => State.HideAnnotations ? [] : A.Annotations;

    private static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    private static string Path(List<List<(double X, double Y)>> legs) =>
        $"M{N(legs[0][0].X)} {N(legs[0][0].Y)}C" + string.Join(" ", legs.SelectMany(l => l.Skip(1)).Select(p => $"{N(p.X)} {N(p.Y)}"));

    private static string? Detail(Node n) =>
        n.Service switch
        {
            "vnet" => n.Get("addressSpace"),
            "subnet" => n.Get("prefix"),
            "region" or "resourceGroup" => n.Get("region"),
            "subscription" => null,
            "privateDnsZone" => n.Get("zoneName")?.Replace("privatelink.", ""),
            "managementGroup" or "tenant" => null,
            _ => ServiceCatalog.Find(n.Service)?.Name,
        };

    private int Level(string id)
    {
        if (State.Preview is not null)
            return 0;
        if (_levelsOf != State.Report)
        {
            _levelsOf = State.Report;
            _levels = [];
            foreach (var f in State.Report.Gaps)
            {
                var v =
                    f.Check.Status == RuleStatus.Unknown ? 1
                    : f.Rule.Severity == Severity.Critical ? 3
                    : 2;
                foreach (var e in f.Check.Elements)
                    _levels[e] = Math.Max(v, _levels.GetValueOrDefault(e));
            }
        }
        return _levels.GetValueOrDefault(id);
    }

    private string LinkState(Link l) =>
        l.Kind == LinkKind.Traffic
            ? Level(l.Id) switch
            {
                3 => "is-broken",
                1 => "is-unknown",
                _ => "",
            }
            : "";

    /// <summary>El texto libre sustituye al puerto, que solo se muestra en el tráfico.</summary>
    private static string? Caption(Link l)
    {
        if (l.Label is not null)
            return l.Label;
        return l.Kind == LinkKind.Traffic ? l.Get("port") : null;
    }

    /// <summary>Conexiones por las que no pasa ningún flujo que siga en pie.</summary>
    private HashSet<string> _cut = [];

    private void Cuts()
    {
        var flows = State.Preview is null ? State.Outage?.Flows : null;
        _cut = flows is null
            ? []
            :
            [
                .. flows
                    .SelectMany(f => f.Flow.Links.Select(l => (l.Id, Down: f.Effect == Effect.Down || f.Instead is not null)))
                    .GroupBy(x => x.Id)
                    .Where(g => g.All(x => x.Down))
                    .Select(g => g.Key),
            ];
    }

    private string Mark(string id)
    {
        if (State.Preview is { } p)
            return p.Added.Contains(id) ? "is-added"
                : p.Changed.Contains(id) ? "is-changed"
                : p.Removed.Contains(id) ? "is-removed"
                : "";
        if (State.Outage is { } o)
            return o.Nodes.GetValueOrDefault(id)?.Effect switch
            {
                Effect.Down => "is-down",
                Effect.Failover => "is-doubt",
                // De lo que no interviene en ningún flujo no se duda: sería ruido.
                Effect.Unknown when o.Flows.Any(f => f.Flow.Parts.Any(p => p.Node.Id == id)) => "is-doubt",
                null when _cut.Contains(id) => "is-down",
                _ => "",
            };
        if (State.Trace.Count == 0)
            return "";
        var stop = State.Trace[^1].Hops.LastOrDefault(h => h.Status is HopStatus.Fail or HopStatus.Unknown);
        if (stop is not null && stop.Elements.Contains(id))
            return stop.Status == HopStatus.Fail ? "is-stop" : "is-doubt";
        return State.Trace.Any(t => t.Path.Contains(id)) ? "is-visited" : "";
    }

    private string? TracePath
    {
        get
        {
            if (State.Preview is not null || State.Trace.Count == 0)
                return null;
            var pts = State.Trace.SelectMany(t => t.Path).Select(A.Find).OfType<Node>().Select(Geometry.Center).ToList();
            if (pts.Count == 0)
                return null;
            if (pts.Count == 1)
                pts.Add(pts[0]);
            return "M" + string.Join("L", pts.Select(p => $"{N(p.X)} {N(p.Y)}"));
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _self = DotNetObjectReference.Create(this);
            var mod = await Js.InvokeAsync<IJSObjectReference>("import", "./_content/ArchSimulator.Shared/arch.js");
            await mod.InvokeVoidAsync("watch", _svg, _self);
            _mod = mod;
        }
        if (_version != State.DocumentVersion && _mod is not null)
        {
            _version = State.DocumentVersion;
            await Fit();
        }
        if (_revealed != State.Revealed.Turn && _mod is not null)
        {
            _revealed = State.Revealed.Turn;
            await Reveal(State.Revealed);
        }
        if (_focus)
        {
            _focus = false;
            await _editor.FocusAsync();
        }
        await MeasureText();
    }

    /// <summary>Pide al navegador el reparto en líneas de los textos nuevos y hace sitio a los que no caben.</summary>
    private async Task MeasureText()
    {
        if (_mod is null || _measuring)
            return;
        var ask = State.Text.TakePending();
        if (ask.Length > 0)
        {
            _measuring = true;
            try
            {
                State.Text.Learn(ask, await _mod.InvokeAsync<string[][]>("wrapText", (object)ask));
            }
            finally
            {
                _measuring = false;
            }
        }
        if (State.Text.Settle(A) || ask.Length > 0)
            State.Notify();
    }

    private void StartEdit(Annotation n)
    {
        if (!n.HasText())
            return;
        _editing = n;
        _draft = n.Text;
        _focus = true;
    }

    private void CommitEdit()
    {
        if (_editing is not { } n)
            return;
        _editing = null;
        if (_draft.TrimEnd() != n.Text || n.Kind == AnnotationKind.Text && n.Text.Length == 0)
            State.EditAnnotation(n.Id, x => x.Text = _draft.TrimEnd());
    }

    private void EditKey(KeyboardEventArgs e)
    {
        if (e.Key != "Escape" || _editing is not { } n)
            return;
        _draft = n.Text;
        CommitEdit();
    }

    [JSInvokable]
    public void Resized(double[] rect) => _rect = rect;

    private async Task Measure() => _rect = await _mod!.InvokeAsync<double[]>("rect", _svg);

    private async Task Fit()
    {
        if (_mod is null)
            return;
        await Measure();
        if (A.Nodes.Count == 0 && A.Annotations.Count == 0)
        {
            (_tx, _ty, _z) = (20, 20, 1);
        }
        else
        {
            var bends = VisibleLinks.SelectMany(l => l.Route?.Bends ?? []).ToList();
            List<(double X0, double Y0, double X1, double Y1)> boxes =
            [
                .. A
                    .Nodes.Select(n => (X0: n.X, Y0: n.Y, X1: n.X + n.W, Y1: n.Y + n.H))
                    .Concat(bends.Select(b => (b.X, b.Y, b.X, b.Y)))
                    .Concat(A.Annotations.Select(n => n.Bounds()))
                    .Concat(A.Annotations.Where(n => n.End is not null).Select(n => AnnotationGeometry.At(A, n.End!)).Select(p => (p.X, p.Y, p.X, p.Y))),
            ];
            double x0 = boxes.Min(b => b.X0),
                y0 = boxes.Min(b => b.Y0),
                x1 = boxes.Max(b => b.X1),
                y1 = boxes.Max(b => b.Y1);
            _z = Math.Clamp(Math.Min((_rect[2] - 48) / Math.Max(1, x1 - x0), FreeHeight / Math.Max(1, y1 - y0)), .15, 1.25);
            _tx = (_rect[2] - (x1 - x0) * _z) / 2 - x0 * _z;
            _ty = 24 - y0 * _z;
        }
        StateHasChanged();
    }

    private int _revealed;

    private async Task Reveal(EditorState.RevealRequest r)
    {
        await Measure();
        (double X, double Y, double W, double H) box;
        if (A.Find(r.Id) is { } n)
            box = (n.X, n.Y, n.W, n.H);
        else if (VisibleLinks.FirstOrDefault(l => l.Id == r.Id) is { } link)
        {
            var m = Middle(link, Legs(link));
            box = (m.X, m.Y, 0, 0);
        }
        else if (A.Annotations.FirstOrDefault(x => x.Id == r.Id) is { } note)
        {
            var (x0, y0, x1, y1) = note.Bounds();
            box = (x0, y0, x1 - x0, y1 - y0);
        }
        else
            return;
        // Abajo están los botones del lienzo.
        double w = _rect[2],
            h = FreeHeight;
        double left = _tx + box.X * _z,
            top = _ty + box.Y * _z;
        var visible = left >= 0 && top >= 0 && left + box.W * _z <= w && top + box.H * _z <= h;
        if (!r.Center && visible && _z >= MinReadable)
            return;
        // Lo bastante cerca para leerlo, salvo que sea un contenedor que no quepa.
        _z = Math.Min(Math.Max(_z, MinReadable), Math.Min((w - 48) / Math.Max(1, box.W), (h - 48) / Math.Max(1, box.H)));
        _tx = w / 2 - (box.X + box.W / 2) * _z;
        _ty = h / 2 - (box.Y + box.H / 2) * _z;
        StateHasChanged();
    }

    private bool Marks(Node n) => n.Id == State.SelectedId || State.Selection.Contains(n.Id);

    private void Arrange() => State.Mutate(a => AutoLayout.Arrange(a));

    private void Toggle(LinkKind[] kinds, bool on)
    {
        foreach (var k in kinds)
            if (on)
                State.Hidden.Remove(k);
            else
                State.Hidden.Add(k);
        State.Notify();
    }

    private (double X, double Y) World(PointerEventArgs e) => ((e.ClientX - _rect[0] - _tx) / _z, (e.ClientY - _rect[1] - _ty) / _z);

    private Node? HitNode(double x, double y) => Ordered.Reverse().OrderBy(AutoLayout.IsContainer).FirstOrDefault(n => Geometry.Contains(n, x, y));

    private Link? HitLink(double x, double y) =>
        VisibleLinks
            .Select(l => (l, d: LinkPath.DistanceTo(Legs(l), x, y)))
            .Where(t => t.d < 7 * _reach / _z)
            .OrderBy(t => t.d)
            .Select(t => t.l)
            .FirstOrDefault();

    public async ValueTask DisposeAsync()
    {
        _press++;
        _self?.Dispose();
        _self = null;
        _routesOf = 0;
        try
        {
            if (_mod is not null)
                await _mod.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // La página ya no existe: no queda nada que liberar.
        }
    }
}
