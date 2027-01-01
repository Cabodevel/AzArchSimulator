using System.Globalization;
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

// Puntero, rueda y teclado.
public partial class ArchCanvas
{
    private const double NudgeStep = 8,
        SnapDistance = 6;

    /// <summary>Lo que se puede mover el puntero sin que sea un arrastre. El dedo nunca está quieto del todo.</summary>
    private const double Slop = 4,
        TouchSlop = 10;
    private static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(500);

    private (double X, double Y, double W, double H) MarqueeBox =>
        (Math.Min(_fromX, _px), Math.Min(_fromY, _py), Math.Abs(_px - _fromX), Math.Abs(_py - _fromY));

    private void Zoom(double f) => ZoomAt(f, _rect[2] / 2, _rect[3] / 2);

    private void ZoomAt(double f, double sx, double sy)
    {
        var z = Math.Clamp(_z * f, .15, 3);
        _tx = sx - (sx - _tx) * z / _z;
        _ty = sy - (sy - _ty) * z / _z;
        _z = z;
    }

    private void Wheel(WheelEventArgs e) => ZoomAt(Math.Exp(-e.DeltaY * .0012), e.ClientX - _rect[0], e.ClientY - _rect[1]);

    // Síncrono a propósito: con una espera aquí, «soltar» podría procesarse antes de acabar «pulsar».
    private void Down(PointerEventArgs e)
    {
        _reach = Geometry.Reach(e.PointerType);
        if (IsTouch(e))
        {
            if (SecondFinger(e))
                return;
            _ = HoldToOpenMenu(e);
        }
        _choices = null;
        _menu = null;
        _note = null;
        if (e.Button == 2)
        {
            _mode = Mode.None;
            return;
        }
        var (x, y) = World(e);
        (_px, _py, _lastX, _lastY, _moved, _snapped) = (x, y, e.ClientX, e.ClientY, false, false);
        (_fromX, _fromY, _doneX, _doneY) = (x, y, 0, 0);
        _guides = [];
        if (State.IsArmed || State.Preview is not null || e.Button == 1)
        {
            _mode = Mode.Pan;
            return;
        }

        // Ctrl elige varios: clic a clic o con un recuadro, que también puede empezar dentro de un contenedor.
        if (e.CtrlKey || e.MetaKey || Picking)
        {
            _mode = Mode.Marquee;
            _active = HitNode(x, y)?.Id;
            return;
        }
        if (_anno.OnHandle(State, x, y, _z, _reach))
        {
            _mode = Mode.Annotate;
            return;
        }
        if (State.SelectedLink is { } sl && VisibleLinks.Contains(sl) && HitHandle(sl, x, y))
        {
            _active = sl.Id;
            return;
        }
        if (State.SelectedNode is { } s && !State.IsMultiple)
        {
            if (Geometry.OnPort(s, x, y, _reach))
            {
                _mode = Mode.Connect;
                _active = s.Id;
                return;
            }
            // Con Mayúsculas se conecta, también desde el borde de un contenedor.
            if (!e.ShiftKey && Geometry.EdgeAt(s, x, y, _reach / _z) is var edge and not Edge.None)
            {
                _mode = Mode.Resize;
                _edge = edge;
                // El borde sigue al puntero a la misma distancia: no salta al empezar.
                _grabX = (edge.HasFlag(Edge.Left) ? s.X : s.X + s.W) - x;
                _grabY = (edge.HasFlag(Edge.Top) ? s.Y : s.Y + s.H) - y;
                _active = s.Id;
                return;
            }
        }
        if (!e.ShiftKey && _anno.OnBody(State, x, y, _z, false, _reach))
        {
            _mode = Mode.Annotate;
            return;
        }
        var node = HitNode(x, y);
        if (node is null || AutoLayout.IsContainer(node))
        {
            if (HitLink(x, y) is { } link)
            {
                _mode = Mode.None;
                State.Select(link.Id, true);
                return;
            }
            if (!e.ShiftKey && _anno.OnBody(State, x, y, _z, true, _reach))
            {
                _mode = Mode.Annotate;
                return;
            }
        }
        // Mayúsculas + arrastrar conecta también desde contenedores.
        if (node is not null && e.ShiftKey)
        {
            _mode = Mode.Connect;
            _active = node.Id;
            State.Select(node.Id);
            return;
        }
        if (node is null)
        {
            _mode = Mode.Pan;
            return;
        }
        _mode = Mode.Drag;
        _active = node.Id;
        // Arrastrar uno de los elegidos los mueve todos.
        if (!State.Selection.Contains(node.Id) || !State.IsMultiple)
            State.Select(node.Id, State.Panel is not (SidePanel.Validation or SidePanel.Network));
        _dragged = Alignment.Roots(A, State.Selection);
        _carried = [.. _dragged.SelectMany(n => AnnotationGeometry.Inside(A, n)).Distinct()];
        _moving = [.. _dragged.SelectMany(n => Geometry.Descendants(A, n).Append(n)).Select(n => n.Id)];
    }

    private static bool IsTouch(PointerEventArgs e) => e.PointerType == "touch";

    /// <summary>Anota el dedo. Si es el segundo, el gesto pasa a ser de zoom.</summary>
    private bool SecondFinger(PointerEventArgs e)
    {
        // El primero de un gesto nuevo: lo que quedara anotado ya no está en la pantalla.
        if (e.IsPrimary)
        {
            _touches.Clear();
            _pinched = false;
        }
        _touches.Down(e.PointerId, e.ClientX, e.ClientY);
        if (_touches.Count < 2)
            return false;
        _press++;
        Abandon();
        _pinched = true;
        return true;
    }

    /// <summary>Con el dedo no hay botón derecho: el menú sale al mantenerlo quieto.</summary>
    private async Task HoldToOpenMenu(PointerEventArgs e)
    {
        var press = ++_press;
        (_pressX, _pressY) = (e.ClientX, e.ClientY);
        await Task.Delay(LongPress);
        // Con algo por colocar, mantener el dedo sirve para apuntar.
        if (press != _press || State.IsArmed)
            return;
        ShowMenu(e.ClientX, e.ClientY);
        StateHasChanged();
    }

    /// <summary>Retira el dedo. Cierto si formaba parte de un zoom.</summary>
    private bool LiftFinger(PointerEventArgs e)
    {
        _touches.Up(e.PointerId);
        _press++;
        _touchedAt = DateTime.UtcNow;
        var zooming = _pinched;
        if (_touches.Count == 0)
            _pinched = false;
        return zooming;
    }

    private void PinchTo(PointerEventArgs e)
    {
        if (_touches.Move(e.PointerId, e.ClientX, e.ClientY) is not { } p)
            return;
        _tx += p.Dx;
        _ty += p.Dy;
        ZoomAt(p.Factor, p.X - _rect[0], p.Y - _rect[1]);
    }

    /// <summary>Deja el gesto en curso y devuelve a su sitio lo que hubiera movido.</summary>
    private void Abandon()
    {
        var changed = _mode switch
        {
            Mode.Annotate => _anno.Changed,
            Mode.Drag or Mode.Resize or Mode.LinkStart or Mode.LinkEnd or Mode.Bend => _snapped,
            _ => false,
        };
        Stop();
        // Apuntan al diseño anterior.
        _dragged = [];
        _carried = [];
        _moving = [];
        _snapped = false;
        if (changed)
            State.Revert();
    }

    private void Move(PointerEventArgs e)
    {
        if (IsTouch(e))
        {
            PinchTo(e);
            if (Math.Abs(e.ClientX - _pressX) + Math.Abs(e.ClientY - _pressY) >= TouchSlop)
                _press++;
            if (_pinched)
                return;
        }
        if (_mode == Mode.None)
            return;
        if (e.Buttons == 0)
        {
            Stop();
            return;
        }
        double dx = e.ClientX - _lastX,
            dy = e.ClientY - _lastY;
        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < (IsTouch(e) ? TouchSlop : Slop))
            return;
        _moved = true;
        _lastX = e.ClientX;
        _lastY = e.ClientY;
        (_px, _py) = World(e);
        if (_mode == Mode.Marquee)
            return;
        if (_mode == Mode.Pan)
        {
            _tx += dx;
            _ty += dy;
            return;
        }
        if (_mode == Mode.Annotate)
        {
            _anno.Move(State, _px, _py, dx / _z, dy / _z, HitNode(_px, _py));
            _drop = _anno.Drop;
            return;
        }
        if (_mode is Mode.LinkStart or Mode.LinkEnd or Mode.Bend)
        {
            MoveLink();
            return;
        }
        if (A.Find(_active) is not { } n)
            return;
        if (_mode == Mode.Connect)
        {
            _drop = HitNode(_px, _py) is { } h && h != n ? h : null;
            return;
        }
        if (!_snapped)
        {
            State.Snapshot();
            _snapped = true;
        }
        if (_mode == Mode.Resize)
        {
            var snap = State.Grid && !e.AltKey;
            double x = _px + _grabX,
                y = _py + _grabY;
            Geometry.Resize(A, n, snap ? Alignment.Round(x) : x, snap ? Alignment.Round(y) : y, _edge);
            return;
        }
        DragTo(n, !e.AltKey);
        _drop = DropTarget(n);
    }

    /// <summary>Lleva lo arrastrado hasta el puntero, ajustado a lo que tenga cerca.</summary>
    private void DragTo(Node lead, bool snap)
    {
        // Lo que falta por mover, medido desde la posición actual del elemento.
        double dx = _px - _fromX - _doneX,
            dy = _py - _fromY - _doneY;
        _guides = [];
        if (snap)
        {
            // Si el que se arrastra va dentro de un contenedor elegido, manda el contenedor.
            var guide = _dragged.Contains(lead) ? lead : _dragged[0];
            (dx, dy, _guides) = Alignment.Snap(A, guide, _moving, dx, dy, SnapDistance / _z, State.Grid);
        }
        Geometry.Move(A, _dragged, dx, dy, _carried);
        _doneX += dx;
        _doneY += dy;
    }

    private Node? DropTarget(Node n) => Geometry.DropTarget(A, n.Service, n.X + n.W / 2, AutoLayout.IsContainer(n) ? n.Y + 15 : n.Y + n.H / 2, _dragged);

    private void Up(PointerEventArgs e)
    {
        if (IsTouch(e) && LiftFinger(e))
            return;
        var mode = _mode;
        var target = _drop;
        _mode = Mode.None;
        _drop = null;
        _guides = [];
        var (x, y) = World(e);
        if (State.IsArmed)
        {
            if (!_moved)
                PlaceArmed(x, y);
            return;
        }
        switch (mode)
        {
            case Mode.Annotate:
                _anno.Up(State, x, y, _moved);
                break;
            case Mode.LinkStart or Mode.LinkEnd or Mode.Bend:
                DropLink(mode, target, x, y);
                break;
            case Mode.Marquee when _moved:
                (_px, _py) = (x, y);
                var (bx, by, bw, bh) = MarqueeBox;
                State.SelectMany(A.Nodes.Where(n => n.X >= bx && n.Y >= by && n.X + n.W <= bx + bw && n.Y + n.H <= by + bh).Select(n => n.Id));
                break;
            case Mode.Marquee when _active is { } picked:
                State.ToggleSelect(picked);
                break;
            case Mode.Drag when !_moved && State.IsMultiple && _active is { } only:
                State.Select(only);
                break;
            case Mode.Pan when !_moved && State.Preview is null:
                State.Select(null);
                break;
            case Mode.Drag or Mode.Resize or Mode.Connect when _moved && A.Find(_active) is { } n:
                DropNode(mode, n, target, e);
                break;
        }
    }

    /// <summary>Coloca lo que está elegido en la paleta.</summary>
    private void PlaceArmed(double x, double y)
    {
        if (State.ArmedAnnotation is { } kind)
        {
            if (State.Preview is not null)
                return;
            if (A.Annotations.Count >= Annotation.MaxCount)
            {
                _note = $"Un diagrama admite {Annotation.MaxCount} anotaciones como máximo.";
                return;
            }
            var placed = State.PlaceAnnotation(kind, x, y, HitNode(x, y) is { } on && !AutoLayout.IsContainer(on) ? on : null);
            if (!placed.IsLine())
                StartEdit(placed);
            return;
        }
        if (State.Armed is not { } service)
            return;
        var parent = Geometry.DropTarget(A, service, x, y);
        State.Place(service, x, y, parent?.Id);
        var def = ServiceCatalog.Get(service);
        if (parent is null && def.Parents is { Length: > 0 } parents && parents[0] != "-")
            _note = $"{def.Name} debe estar dentro de: {string.Join(", ", parents.Select(p => ServiceCatalog.Get(p).Name))}.";
    }

    /// <summary>Termina de mover un extremo o una curva.</summary>
    private void DropLink(Mode mode, Node? target, double x, double y)
    {
        if (!_moved || State.SelectedLink is not { } l)
            return;
        var start = mode == Mode.LinkStart;
        if (target is not null)
        {
            var anchor = LinkPath.Nearest(target, x, y);
            var route = l.Route ?? LinkRoute.Default;
            if (start)
                l.From = target.Id;
            else
                l.To = target.Id;
            l.Route = start ? route with { Start = anchor } : route with { End = anchor };
        }
        else if (mode != Mode.Bend && HitNode(x, y) is { } h && !AutoLayout.IsContainer(h) && h.Id != (start ? l.From : l.To))
        {
            _note = $"Esta conexión no puede {(start ? "salir de" : "llegar a")} {h.Name}.";
        }
        State.Evaluate();
    }

    private void DropNode(Mode mode, Node n, Node? target, PointerEventArgs e)
    {
        if (mode == Mode.Connect)
        {
            if (target is not null)
                OfferLinks(n, target, e);
            return;
        }
        var targets = mode == Mode.Drag ? _dragged.Select(d => (Node: d, Into: DropTarget(d))).ToList() : [(n, null)];
        var rehoused = new List<string>();
        foreach (var (d, into) in targets)
        {
            if (mode == Mode.Drag)
            {
                if (into is not null && d.Parent != into.Id)
                    rehoused.Add(d.Id);
                d.Parent = into?.Id;
            }
            if (into is { Open: false } && Geometry.Expandable(into))
                Geometry.PutInside(A, into, d);
            Geometry.FitAncestors(A, d);
            Geometry.SendBehindCovered(A, d);
        }
        Geometry.TidyLinks(A, mode == Mode.Drag ? _moving : [n.Id]);
        State.FinishMove(rehoused);
    }

    /// <summary>Conecta directamente si solo hay un tipo posible; si hay varios, pregunta.</summary>
    private void OfferLinks(Node from, Node to, PointerEventArgs e)
    {
        var kinds = LinkRules.Suggest(from, to);
        if (kinds.Count == 0)
        {
            _note = $"{from.Name} y {to.Name} no se pueden conectar{(LinkRules.Why(from, to) is { } why ? ": " + why : ".")}";
            return;
        }
        if (kinds.Count == 1)
        {
            State.Connect(from.Id, to.Id, kinds[0]);
            return;
        }
        _choiceTo = to.Id;
        _choices = kinds;
        _cx = Math.Min(e.ClientX - _rect[0], _rect[2] - 250);
        _cy = Math.Min(e.ClientY - _rect[1], Math.Max(0, _rect[3] - 60 - kinds.Count * 34d));
    }

    private bool HitHandle(Link l, double x, double y)
    {
        var legs = Legs(l);
        var bends = l.Route?.Bends ?? [];
        bool Near((double X, double Y) p, double r) => Math.Abs(p.X - x) < r * _reach / _z && Math.Abs(p.Y - y) < r * _reach / _z;
        if (Near(legs[0][0], 10))
        {
            _mode = Mode.LinkStart;
            return true;
        }
        if (Near(legs[^1][^1], 10))
        {
            _mode = Mode.LinkEnd;
            return true;
        }
        _corners = Corners(l);
        if (_corners is not null)
        {
            foreach (var s in Segments(_corners))
                if (Near(s.At, 10))
                {
                    (_mode, _bend) = (Mode.Bend, s.Index);
                    return true;
                }
            return false;
        }
        for (var i = 0; i < bends.Count; i++)
            if (Near((bends[i].X, bends[i].Y), 10))
            {
                (_mode, _bend, _newBend) = (Mode.Bend, i, false);
                return true;
            }
        if (bends.Count < LinkRoute.MaxBends)
            for (var i = 0; i < legs.Count; i++)
                if (Near(LinkPath.Middle([legs[i]]), 9))
                {
                    (_mode, _bend, _newBend) = (Mode.Bend, i, true);
                    return true;
                }
        return false;
    }

    private void MoveLink()
    {
        if (State.SelectedLink is not { } l)
            return;
        if (!_snapped)
        {
            State.Snapshot();
            _snapped = true;
        }
        var r = l.Route ?? LinkRoute.Default;
        if (_mode == Mode.Bend && _corners is { } corners)
        {
            l.Route = SlideSegment(l, r, corners);
            return;
        }
        if (_mode == Mode.Bend)
        {
            var bends = r.Bends.ToList();
            if (_newBend)
            {
                bends.Insert(_bend, new(_px, _py));
                _newBend = false;
            }
            else
                bends[_bend] = new(_px, _py);
            l.Route = r with { Bends = bends };
            return;
        }
        var start = _mode == Mode.LinkStart;
        Node own = A.Find(start ? l.From : l.To)!,
            other = A.Find(start ? l.To : l.From)!;
        // Sobre otro elemento compatible se cambia de extremo; en cualquier otro sitio, el punto recorre el borde del actual.
        _drop =
            !Geometry.Contains(own, _px, _py) && HitNode(_px, _py) is { } h && h != own && LinkPath.CanReconnect(A, l, start ? h : other, start ? other : h)
                ? h
                : null;
        var at = LinkPath.Nearest(own, _px, _py);
        l.Route = start ? r with { Start = at } : r with { End = at };
    }

    private LinkRoute SlideSegment(Link l, LinkRoute r, List<(double X, double Y)> corners)
    {
        Node from = A.Find(l.From)!,
            to = A.Find(l.To)!;
        var way = LinkPath.Slide(from, to, corners, _bend, (_px, _py), SnapDistance / _z);
        if (way.Count > LinkRoute.MaxBends)
            return r;
        // Una línea limpia puede salir de cualquier punto del borde: al llevarla a mano, se queda donde estaba.
        if (r.Shape != LinkShape.Elbow)
            r = r with
            {
                Shape = LinkShape.Elbow,
                Start = r.Start ?? LinkPath.Nearest(from, corners[0].X, corners[0].Y),
                End = r.End ?? LinkPath.Nearest(to, corners[^1].X, corners[^1].Y),
            };
        return r with { Bends = [.. way.Select(p => new LinkBend(p.X, p.Y))] };
    }

    private void DoubleClick(MouseEventArgs e)
    {
        if (State.Preview is not null)
            return;
        double x = (e.ClientX - _rect[0] - _tx) / _z,
            y = (e.ClientY - _rect[1] - _ty) / _z;
        if (State.SelectedAnnotation is { } n && !State.HideAnnotations)
        {
            if (n.Bend is { } nb && Math.Abs(nb.X - x) < 10 / _z && Math.Abs(nb.Y - y) < 10 / _z)
                State.EditAnnotation(n.Id, a => a.Bend = null);
            else if (AnnotationGeometry.Hit(A, n, x, y, 7 / _z))
                StartEdit(n);
            return;
        }
        if (State.SelectedLink is not { Route: { Bends.Count: > 0, Shape: not LinkShape.Elbow } r } l)
            return;
        var i = r.Bends.ToList().FindIndex(b => Math.Abs(b.X - x) < 10 / _z && Math.Abs(b.Y - y) < 10 / _z);
        if (i >= 0)
            State.SetRoute(l.Id, r with { Bends = [.. r.Bends.Where((_, j) => j != i)] });
    }

    /// <summary>El sistema se queda con el puntero, por ejemplo para su gesto de Atrás.</summary>
    private void Cancel(PointerEventArgs e)
    {
        if (!IsTouch(e))
            Stop();
        else if (!LiftFinger(e))
            Abandon();
    }

    private void Stop()
    {
        _mode = Mode.None;
        _guides = [];
        _drop = null;
        _anno.Cancel();
    }

    private void Choose(LinkKind k)
    {
        _choices = null;
        if (_active is { } f)
            State.Connect(f, _choiceTo, k);
    }

    private void Key(KeyboardEventArgs e)
    {
        if (e.CtrlKey || e.MetaKey)
        {
            Shortcut(e);
            return;
        }
        switch (e.Key)
        {
            case "Enter" when State.IsArmed:
                PlaceArmed((_rect[2] / 2 - _tx) / _z, (_rect[3] / 2 - _ty) / _z);
                break;
            case "Delete" or "Backspace":
                State.DeleteSelected();
                break;
            case "Escape":
                _choices = null;
                _menu = null;
                _note = null;
                _pickingIn = null;
                State.Arm(null);
                break;
            case "ArrowLeft":
                Nudge(-NudgeStep, 0);
                break;
            case "ArrowRight":
                Nudge(NudgeStep, 0);
                break;
            case "ArrowUp":
                Nudge(0, -NudgeStep);
                break;
            case "ArrowDown":
                Nudge(0, NudgeStep);
                break;
        }
    }

    private void Shortcut(KeyboardEventArgs e)
    {
        switch (e.Key.ToUpperInvariant())
        {
            case "Z" when e.ShiftKey:
                State.Redo();
                break;
            case "Z":
                State.Undo();
                break;
            case "Y":
                State.Redo();
                break;
            case "D":
                State.DuplicateSelected();
                break;
            case "C" when State.IsMultiple:
                _note = "Los elementos se copian de uno en uno.";
                break;
            case "C":
                State.CopySelected();
                break;
            case "V":
                State.Paste();
                break;
        }
    }

    private void Nudge(double dx, double dy)
    {
        if (State.Preview is not null)
            return;
        if (State.SelectedAnnotation is { } note)
            State.EditAnnotation(note.Id, a => a.Shift(dx, dy));
        else if (State.SelectedNode is { } n)
        {
            // Con cuadrícula, un paso es una celda.
            if (State.Grid)
                (dx, dy) = Alignment.ToGrid(n, Math.Sign(dx) * Alignment.Cell, Math.Sign(dy) * Alignment.Cell);
            State.Mutate(a =>
            {
                var roots = Alignment.Roots(a, State.Selection);
                Geometry.Move(a, roots, dx, dy, roots.SelectMany(r => AnnotationGeometry.Inside(a, r)).Distinct().ToList());
                Geometry.TidyLinks(a, [.. roots.SelectMany(r => Geometry.Descendants(a, r).Append(r)).Select(r => r.Id)]);
            });
        }
    }
}
