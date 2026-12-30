using ArchSimulator.Core.Model;
using ArchSimulator.Core.Reports;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Shared.Editor;

/// <summary>El diseño abierto frente a otro.</summary>
/// <param name="Reversed">Falso: el otro es el de antes. Verdadero: el otro es el de después.</param>
/// <param name="Impact">Del de antes al de después: los gaps que aparecen.</param>
/// <param name="Closed">Los gaps que desaparecen.</param>
public sealed record Comparison(
    Architecture Other,
    string BeforeName,
    string AfterName,
    bool Reversed,
    ArchDiff Diff,
    Impact Impact,
    IReadOnlyList<Finding> Closed
);

public sealed partial class EditorState
{
    /// <summary>Mientras hay una comparación, el lienzo es de solo lectura, igual que con una propuesta.</summary>
    public Comparison? Comparison { get; private set; }

    /// <summary>Enseña qué cambia desde el otro diseño hasta el que está abierto.</summary>
    /// <param name="name">Cómo llamar al otro diseño, si su nombre no lo distingue.</param>
    public void Compare(Architecture other, string? name = null) => Compare(other, name ?? other.Name, Arch.Name, false);

    /// <summary>Intercambia cuál es el de antes y cuál el de después.</summary>
    public void SwapComparison()
    {
        if (Comparison is { } c)
            Compare(c.Other, c.Reversed ? c.AfterName : c.BeforeName, c.Reversed ? c.BeforeName : c.AfterName, !c.Reversed);
    }

    private void Compare(Architecture other, string otherName, string ownName, bool reversed)
    {
        var (before, after) = reversed ? (Arch, other) : (other, Arch);
        var diff = ArchDiff.Between(before, after);
        var (was, now) = (_evaluator.Evaluate(before, Today), _evaluator.Evaluate(after, Today));
        Comparison = new(
            other,
            reversed ? ownName : otherName,
            reversed ? otherName : ownName,
            reversed,
            diff,
            Impact.Between(was, now),
            Impact.Between(now, was).Opened
        );
        Pending = null;
        Preview = new(diff.Merged, [], [.. diff.Ids(ChangeKind.Added)], [.. diff.Ids(ChangeKind.Changed)], [.. diff.Ids(ChangeKind.Removed)]);
        PreviewImpact = null;
        SelectedId = null;
        Armed = null;
        ArmedAnnotation = null;
        Tracing = false;
        Trace = [];
        DocumentVersion++;
        Notify();
    }

    /// <summary>Señala un cambio en el lienzo. Si es una conexión de una capa oculta, la muestra.</summary>
    public void ShowChange(string id)
    {
        if (Shown.Links.FirstOrDefault(l => l.Id == id) is { } link)
            Hidden.Remove(link.Kind);
        Select(id);
    }

    public void CloseComparison()
    {
        if (Comparison is null)
            return;
        Comparison = null;
        Preview = null;
        if (SelectedNode is null && SelectedLink is null)
            SelectedId = null;
        DocumentVersion++;
        Notify();
    }
}
