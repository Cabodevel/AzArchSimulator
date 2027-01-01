using ArchSimulator.Core.Model;

namespace ArchSimulator.Shared.Editor;

/// <summary>Gestos del ratón sobre anotaciones: mover, redimensionar, curvar y enganchar puntas.</summary>
public sealed class AnnotationDrag
{
    private enum Grab
    {
        None,
        Move,
        Resize,
        Start,
        End,
        Bend,
    }

    private Grab _grab;
    private bool _snapped;

    public bool Active => _grab != Grab.None;

    /// <summary>El gesto en curso ya ha cambiado algo.</summary>
    public bool Changed => Active && _snapped;

    /// <summary>Elemento al que se enganchará la punta si se suelta ahora.</summary>
    public Node? Drop { get; private set; }

    /// <summary>Tiradores de la anotación seleccionada.</summary>
    public bool OnHandle(EditorState st, double x, double y, double z, double reach = 1)
    {
        _snapped = false;
        Drop = null;
        if (st.SelectedAnnotation is not { } a || st.HideAnnotations)
            return false;
        bool Near((double X, double Y) p) => Math.Abs(p.X - x) < 10 * reach / z && Math.Abs(p.Y - y) < 10 * reach / z;
        _grab =
            a.End is { } e && Near(AnnotationGeometry.At(st.Arch, e)) ? Grab.End
            : a.Start is { } s && Near(AnnotationGeometry.At(st.Arch, s)) ? Grab.Start
            : a.IsLine()
                ? Near(AnnotationGeometry.Middle(st.Arch, a)) ? Grab.Bend
                    : Grab.None
            : Near((a.X + a.W, a.Y + a.H)) ? Grab.Resize
            : Grab.None;
        return Active;
    }

    public bool OnBody(EditorState st, double x, double y, double z, bool behind, double reach = 1)
    {
        _snapped = false;
        Drop = null;
        if (
            st.HideAnnotations
            || st.Arch.Annotations.LastOrDefault(a => a.Behind == behind && AnnotationGeometry.Hit(st.Arch, a, x, y, 7 * reach / z)) is not { } hit
        )
            return false;
        _grab = Grab.Move;
        st.Select(hit.Id, st.Panel is not (SidePanel.Validation or SidePanel.Network));
        return true;
    }

    public void Move(EditorState st, double x, double y, double dx, double dy, Node? over)
    {
        if (st.SelectedAnnotation is not { } a)
            return;
        if (!_snapped)
        {
            st.Snapshot();
            _snapped = true;
        }
        switch (_grab)
        {
            case Grab.Move:
                a.Shift(dx, dy);
                break;
            case Grab.Resize:
                AnnotationGeometry.Resize(a, x, y);
                st.Text.Settle(st.Arch);
                break;
            case Grab.Bend:
                a.Bend = new(x, y);
                break;
            case Grab.Start:
                a.Start = new(x, y);
                Drop = over;
                break;
            case Grab.End:
                a.End = new(x, y);
                Drop = over;
                break;
        }
    }

    public void Up(EditorState st, double x, double y, bool moved)
    {
        var grab = _grab;
        var over = Drop;
        Cancel();
        if (!moved || st.SelectedAnnotation is not { } a)
            return;
        if (grab == Grab.Start)
            a.Start = AnnotationGeometry.Attach(over, x, y);
        if (grab == Grab.End)
            a.End = AnnotationGeometry.Attach(over, x, y);
        st.Evaluate();
    }

    public void Cancel()
    {
        _grab = Grab.None;
        Drop = null;
    }
}
