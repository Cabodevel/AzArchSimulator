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
    private const double NudgeStep = 8;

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
        if (State.IsArmed || State.Preview is not null || e.Button == 1)
        {
            _mode = Mode.Pan;
            return;
        }

        if (_anno.OnHandle(State, x, y, _z))
        {
            _mode = Mode.Annotate;
            return;
        }
        if (State.SelectedLink is { } sl && VisibleLinks.Contains(sl) && HitHandle(sl, x, y))
        {
            _active = sl.Id;
            return;
        }
        if (State.SelectedNode is { } s)
        {
            if (Geometry.Port(s) is { } port && Math.Abs(x - port.X) < 14 && Math.Abs(y - port.Y) < 14)
            {
                _mode = Mode.Connect;
                _active = s.Id;
                return;
            }
            if (x > s.X + s.W - 18 && x < s.X + s.W + 6 && y > s.Y + s.H - 18 && y < s.Y + s.H + 6)
            {
                _mode = Mode.Resize;
                _active = s.Id;
                return;
            }
        }
        if (!e.ShiftKey && _anno.OnBody(State, x, y, _z, false))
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
            if (!e.ShiftKey && _anno.OnBody(State, x, y, _z, true))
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
        _carried = AnnotationGeometry.Inside(A, node);
        State.Select(node.Id, State.Panel is not (SidePanel.Validation or SidePanel.Network));
    }

    private void Move(PointerEventArgs e)
    {
        if (_mode == Mode.None)
            return;
        if (e.Buttons == 0)
        {
            Cancel(e);
            return;
        }
        double dx = e.ClientX - _lastX,
            dy = e.ClientY - _lastY;
        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 4)
            return;
        _moved = true;
        _lastX = e.ClientX;
        _lastY = e.ClientY;
        (_px, _py) = World(e);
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
            Geometry.Resize(A, n, _px, _py);
            return;
        }
        Geometry.Move(A, n, dx / _z, dy / _z, _carried);
        _drop = Geometry.DropTarget(A, n.Service, n.X + n.W / 2, AutoLayout.IsContainer(n) ? n.Y + 15 : n.Y + n.H / 2, n);
    }

    private void Up(PointerEventArgs e)
    {
        var mode = _mode;
        var target = _drop;
        _mode = Mode.None;
        _drop = null;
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
        if (mode == Mode.Drag)
            n.Parent = target?.Id;
        if (mode == Mode.Drag && target is { Open: false } && Geometry.Expandable(target))
            Geometry.PutInside(A, target, n);
        Geometry.FitAncestors(A, n);
        if (mode is Mode.Drag or Mode.Resize)
            Geometry.SendBehindCovered(A, n);
        State.Evaluate();
    }

    /// <summary>Conecta directamente si solo hay un tipo posible; si hay varios, pregunta.</summary>
    private void OfferLinks(Node from, Node to, PointerEventArgs e)
    {
        var kinds = LinkRules.Suggest(from, to);
        if (kinds.Count == 0)
        {
            _note = $"{from.Name} y {to.Name} no se pueden conectar.";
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
        bool Near((double X, double Y) p, double r) => Math.Abs(p.X - x) < r / _z && Math.Abs(p.Y - y) < r / _z;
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
        if (State.SelectedLink is not { Route: { Bends.Count: > 0 } r } l)
            return;
        var i = r.Bends.ToList().FindIndex(b => Math.Abs(b.X - x) < 10 / _z && Math.Abs(b.Y - y) < 10 / _z);
        if (i >= 0)
            State.SetRoute(l.Id, r with { Bends = [.. r.Bends.Where((_, j) => j != i)] });
    }

    private void Cancel(PointerEventArgs e)
    {
        _mode = Mode.None;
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
            case "Delete" or "Backspace":
                State.DeleteSelected();
                break;
            case "Escape":
                _choices = null;
                _menu = null;
                _note = null;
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
            State.Mutate(a => Geometry.Move(a, n, dx, dy, AnnotationGeometry.Inside(a, n)));
    }
}
