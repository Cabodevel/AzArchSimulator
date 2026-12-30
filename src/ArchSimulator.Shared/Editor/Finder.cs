using System.Globalization;
using System.Text;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Shared.Editor;

public enum FinderKind
{
    Elements,
    Services,
    Actions,
}

/// <summary>Algo que se puede encontrar y ejecutar.</summary>
/// <param name="Detail">Lo que se lee a la derecha: el servicio, la categoría o el atajo.</param>
/// <param name="Words">Otras palabras con las que también se encuentra.</param>
public sealed record FinderItem(FinderKind Kind, string Label, string Detail, Func<Task> Run, string Words = "", string? Icon = null);

/// <summary>Un grupo de resultados.</summary>
/// <param name="More">Cuántos hay además de los que se enseñan.</param>
public sealed record FinderGroup(FinderKind Kind, IReadOnlyList<FinderItem> Items, int More);

/// <summary>Busca en el diagrama, en el catálogo y en las acciones a la vez.</summary>
public static class Finder
{
    public const int PerGroup = 8;

    /// <summary>Propiedades por las que también se busca un elemento.</summary>
    private static readonly string[] Searchable = ["prefix", "addressSpace", "ip", "zoneName", "region"];

    /// <summary>Sin mayúsculas ni tildes: «linea» encuentra «Líneas limpias».</summary>
    public static string Fold(string s)
    {
        var plain = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                plain.Append(char.ToLowerInvariant(c));
        return plain.ToString().Trim();
    }

    /// <summary>El grupo con la mejor coincidencia va primero, para que Intro elija lo más parecido a lo escrito.</summary>
    public static List<FinderGroup> Search(IEnumerable<FinderItem> items, string query)
    {
        var q = Fold(query);
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return
        [
            .. items
                .Select((item, order) => (item, order, rank: Rank(item, q, words)))
                .Where(x => x.rank is not null)
                .GroupBy(x => x.item.Kind)
                .OrderBy(g => g.Min(x => x.rank))
                .ThenBy(g => g.Key)
                .Select(g => new FinderGroup(
                    g.Key,
                    [.. g.OrderBy(x => x.rank).ThenBy(x => x.order).Take(PerGroup).Select(x => x.item)],
                    Math.Max(0, g.Count() - PerGroup)
                )),
        ];
    }

    private static int? Rank(FinderItem item, string q, string[] words)
    {
        if (words.Length == 0)
            return 0;
        var label = Fold(item.Label);
        if (label == q)
            return 0;
        if (label.StartsWith(q, StringComparison.Ordinal))
            return 1;
        if (words.All(w => (" " + label.Replace('-', ' ')).Contains(" " + w, StringComparison.Ordinal)))
            return 2;
        if (words.All(w => label.Contains(w, StringComparison.Ordinal)))
            return 3;
        var all = $"{label} {Fold(item.Detail)} {Fold(item.Words)}";
        return words.All(w => all.Contains(w, StringComparison.Ordinal)) ? 4 : null;
    }

    /// <summary>Lo que se puede encontrar en el diseño abierto y en el catálogo.</summary>
    public static List<FinderItem> Items(EditorState s)
    {
        static Func<Task> Do(Action f) =>
            () =>
            {
                f();
                return Task.CompletedTask;
            };
        var a = s.Shown;
        List<FinderItem> all =
        [
            .. a.Nodes.Select(n => new FinderItem(
                FinderKind.Elements,
                n.Name,
                ServiceCatalog.Find(n.Service)?.Name ?? n.Service,
                Do(() => s.Reveal(n.Id, true)),
                string.Join(' ', Searchable.Select(n.Get).OfType<string>()),
                n.Service
            )),
            .. a
                .Links.Where(l => a.Find(l.From) is not null && a.Find(l.To) is not null)
                .Select(l => new FinderItem(
                    FinderKind.Elements,
                    $"{a.Find(l.From)!.Name} → {a.Find(l.To)!.Name}",
                    ServiceCatalog.Links[l.Kind].Label,
                    Do(() => s.Reveal(l.Id, true)),
                    $"{l.Label} {l.Get("port")}"
                )),
            .. a
                .Annotations.Where(n => !string.IsNullOrWhiteSpace(n.Text))
                .Select(n => new FinderItem(
                    FinderKind.Elements,
                    n.Text.ReplaceLineEndings(" "),
                    AnnotationGeometry.Name(n.Kind),
                    Do(() => s.Reveal(n.Id, true))
                )),
        ];
        // Con una propuesta o una comparación a la vista no se puede colocar nada.
        if (s.Preview is null)
            all.AddRange(
                ServiceCatalog.All.Select(d => new FinderItem(FinderKind.Services, d.Name, "Colocar en el lienzo", Do(() => s.Arm(d.Id)), d.Id, d.Id))
            );
        return all;
    }
}
