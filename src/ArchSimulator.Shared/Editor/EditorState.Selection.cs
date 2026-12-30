using ArchSimulator.Core.Model;

namespace ArchSimulator.Shared.Editor;

// Selección de varios servicios, y lo que se puede hacer con ellos.
public sealed partial class EditorState
{
    private readonly List<string> _also = [];

    /// <summary>Muestra la cuadrícula y ajusta a ella.</summary>
    public bool Grid { get; set; }

    /// <summary>Servicios y contenedores elegidos, con el principal primero. Vacío si lo elegido es una línea o una anotación.</summary>
    public IReadOnlyList<string> Selection => SelectedNode is { } n ? [n.Id, .. _also.Where(id => Arch.Find(id) is not null)] : [];
    public bool IsMultiple => _also.Count > 0 && Selection.Count > 1;

    /// <summary>Añade un elemento a la selección o lo quita.</summary>
    public void ToggleSelect(string id)
    {
        var now = Selection;
        SelectMany(now.Contains(id) ? now.Where(x => x != id) : [.. now, id]);
    }

    public void SelectMany(IEnumerable<string> ids)
    {
        var list = ids.Where(id => Arch.Find(id) is not null).Distinct().ToList();
        SelectedId = list.FirstOrDefault();
        _also.AddRange(list.Skip(1));
        if (list.Count > 1)
            Panel = SidePanel.Properties;
        Notify();
    }

    public void AlignSelected(AlignTo to)
    {
        var ids = Selection;
        Mutate(a => Alignment.Align(a, ids, to));
    }

    public void DistributeSelected(bool horizontal)
    {
        var ids = Selection;
        Mutate(a => Alignment.Distribute(a, ids, horizontal));
    }

    /// <summary>Iguala los iconos elegidos al primero que se eligió.</summary>
    public void MatchSize()
    {
        var ids = Selection;
        Mutate(a => Alignment.SameSize(a, ids, ids.Select(a.Find).OfType<Node>().FirstOrDefault(n => !AutoLayout.IsContainer(n))));
    }

    /// <summary>Da a todos los iconos el tamaño de uno, o el normal.</summary>
    public void SpreadSize(string? id) => Mutate(a => Alignment.SameSize(a, a.Nodes.Select(n => n.Id).ToList(), a.Find(id)));
}
