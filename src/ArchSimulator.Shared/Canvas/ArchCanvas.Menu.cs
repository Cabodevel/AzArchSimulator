using ArchSimulator.Core.Model;
using ArchSimulator.Shared.Editor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ArchSimulator.Shared.Canvas;

// Menú del botón derecho.
public partial class ArchCanvas
{
    private sealed record Menu(string? Id, bool Stacks, double X, double Y);

    private Menu? _menu;

    private void OpenMenu(MouseEventArgs e)
    {
        _menu = null;
        _choices = null;
        _note = null;
        _mode = Mode.None;
        _drop = null;
        if (State.Preview is not null)
            return;
        if (State.IsArmed)
        {
            State.Arm(null);
            return;
        }
        double x = (e.ClientX - _rect[0] - _tx) / _z,
            y = (e.ClientY - _rect[1] - _ty) / _z;
        var id = HitAny(x, y);
        if (id is null || !State.IsMultiple || !State.Selection.Contains(id))
            State.Select(id);
        if (id is null && !State.CanPaste)
            return;
        _menu = new(id, State.SelectedLink is null && !State.IsMultiple, x, y);
        _cx = Math.Max(0, Math.Min(e.ClientX - _rect[0], _rect[2] - 250));
        _cy = Math.Max(
            0,
            Math.Min(
                e.ClientY - _rect[1],
                _rect[3]
                    - (
                        id is null ? 60
                        : _menu.Stacks ? 210
                        : 60
                    )
            )
        );
    }

    /// <summary>Lo que se ve bajo el puntero, de delante atrás.</summary>
    private string? HitAny(double x, double y)
    {
        string? Note(bool behind) => Notes.LastOrDefault(n => n.Behind == behind && AnnotationGeometry.Hit(A, n, x, y, 7 / _z))?.Id;
        var node = HitNode(x, y);
        return Note(false) ?? (node is not null && !AutoLayout.IsContainer(node) ? node.Id : null) ?? HitLink(x, y)?.Id ?? Note(true) ?? node?.Id;
    }

    private async Task Run(Action action)
    {
        _menu = null;
        action();
        // Para que los atajos de teclado sigan funcionando.
        await _svg.FocusAsync(preventScroll: true);
    }
}
