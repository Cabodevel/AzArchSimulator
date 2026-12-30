using System.Globalization;
using System.Text.Json;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Core.Reports;

public enum ChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>Orden en el que se enseñan los cambios.</summary>
public enum ChangeArea
{
    Elements,
    Links,
    Data,
    Requirements,
    Decisions,
    Exemptions,
}

/// <summary>Un dato distinto. Nulo: no estaba declarado.</summary>
public sealed record ChangedField(string Label, string? Before, string? After);

/// <summary>Una diferencia entre los dos diseños.</summary>
/// <param name="Id">El del elemento en <see cref="ArchDiff.Merged"/>, o nulo si no se dibuja.</param>
public sealed record Change(ChangeArea Area, ChangeKind Kind, string? Id, string Name, IReadOnlyList<ChangedField> Fields);

/// <summary>Qué cambia de un diseño a otro. Los elementos se emparejan por id, que «Guardar como» conserva.</summary>
public sealed class ArchDiff
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly Architecture _before,
        _after;
    private readonly List<Change> _changes = [];

    public IReadOnlyList<Change> Changes { get; }

    /// <summary>Elementos y conexiones que solo cambian de sitio, tamaño o formato.</summary>
    public IReadOnlyList<string> Redrawn { get; }

    /// <summary>Anotaciones añadidas, quitadas o cambiadas.</summary>
    public int Annotations { get; }

    /// <summary>El diseño de después, con lo quitado añadido. Solo sirve para dibujarlo.</summary>
    public Architecture Merged { get; }

    /// <summary>Falso si no comparten ningún elemento: seguramente no son versiones del mismo diseño.</summary>
    public bool Related { get; }

    /// <summary>La arquitectura es la misma, aunque el dibujo cambie.</summary>
    public bool IsSame => Changes.Count == 0;

    public static ArchDiff Between(Architecture before, Architecture after) => new(before, after);

    private ArchDiff(Architecture before, Architecture after)
    {
        (_before, _after) = (before, after);
        Merged = after.Clone();
        Related = before.Nodes.Count == 0 || after.Nodes.Count == 0 || before.Nodes.Any(n => Twin(n, after) is not null);
        var drawn = Drawn();
        List<string> redrawn = [];
        Elements(drawn, redrawn);
        Links(drawn, redrawn);
        Data();
        Requirements();
        Decisions();
        Exemptions();
        Changes = [.. _changes.OrderBy(c => c.Area).ThenBy(c => c.Kind)];
        Redrawn = redrawn;
        Annotations = Pair(before.Annotations, after.Annotations, n => n.Id).Count(p => p.Before is null || p.After is null || Json(p.Before) != Json(p.After));
    }

    public IEnumerable<string> Ids(ChangeKind kind) => Changes.Where(c => c.Kind == kind).Select(c => c.Id).OfType<string>();

    // Con otro servicio o con otro tipo, el mismo id ya no es el mismo elemento.
    private static Node? Twin(Node n, Architecture other) => other.Find(n.Id) is { } t && t.Service == n.Service ? t : null;

    private static Link? Twin(Link l, Architecture other) => other.Links.FirstOrDefault(o => o.Id == l.Id && o.Kind == l.Kind);

    /// <summary>Añade lo quitado a <see cref="Merged"/> y devuelve el id con el que ha quedado cada elemento de antes.</summary>
    private Dictionary<string, string> Drawn()
    {
        var used = Merged.Nodes.Select(n => n.Id).Concat(Merged.Links.Select(l => l.Id)).ToHashSet();
        string Free(string id)
        {
            var free = id;
            for (var i = 1; !used.Add(free); i++)
                free = $"{id}-antes-{i}";
            return free;
        }
        var ids = new Dictionary<string, string>();
        foreach (var n in _before.Nodes)
            ids[n.Id] = Twin(n, _after) is null ? Free(n.Id) : n.Id;
        var copy = _before.Clone();
        var gone = copy.Nodes.Where(n => Twin(n, _after) is null).ToList();
        foreach (var n in gone)
        {
            // Si el contenedor se ha movido, lo que tenía dentro se dibuja donde está ahora.
            for (var p = copy.Find(n.Parent); p is not null; p = copy.Find(p.Parent))
                if (Twin(p, _after) is { } now && _before.Find(p.Id) is { } was)
                {
                    n.X += now.X - was.X;
                    n.Y += now.Y - was.Y;
                    break;
                }
        }
        foreach (var n in gone)
        {
            n.Id = ids[n.Id];
            n.Parent = n.Parent is { } p ? ids.GetValueOrDefault(p) : null;
            n.Scope = null;
        }
        // Al principio de la lista: lo quitado queda detrás de lo que sigue.
        Merged.Nodes.InsertRange(0, gone);
        foreach (var l in copy.Links.Where(l => Twin(l, _after) is null))
        {
            ids[l.Id] = Free(l.Id);
            l.Id = ids[l.Id];
            l.From = ids.GetValueOrDefault(l.From, l.From);
            l.To = ids.GetValueOrDefault(l.To, l.To);
            Merged.Links.Add(l);
        }
        return ids;
    }

    private void Elements(Dictionary<string, string> drawn, List<string> redrawn)
    {
        foreach (var n in _after.Nodes.Where(n => Twin(n, _before) is null))
            Add(ChangeArea.Elements, ChangeKind.Added, n.Id, Describe(n));
        foreach (var n in _before.Nodes)
        {
            if (Twin(n, _after) is not { } now)
            {
                Add(ChangeArea.Elements, ChangeKind.Removed, drawn[n.Id], Describe(n));
                continue;
            }
            var fields = new Fields();
            fields.Compare("Nombre", n.Name, now.Name);
            fields.Compare("Dentro de", n.Parent, now.Parent, _before.Find(n.Parent)?.Name, _after.Find(now.Parent)?.Name);
            fields.Compare("Ámbito", n.Scope, now.Scope, _before.Find(n.Scope)?.Name, _after.Find(now.Scope)?.Name);
            fields.Compare(ServiceCatalog.Find(n.Service)?.Props ?? [], n.Props, now.Props);
            if (fields.Count > 0)
                Add(ChangeArea.Elements, ChangeKind.Changed, n.Id, Describe(now), fields);
            else if (
                Far(n.X, now.X)
                || Far(n.Y, now.Y)
                || Far(n.W, now.W)
                || Far(n.H, now.H)
                || n.Open != now.Open
                || n.Text != now.Text
                || n.Fill != now.Fill
                || n.Stroke != now.Stroke
            )
                redrawn.Add(now.Name);
        }
    }

    private void Links(Dictionary<string, string> drawn, List<string> redrawn)
    {
        foreach (var l in _after.Links.Where(l => Twin(l, _before) is null))
            Add(ChangeArea.Links, ChangeKind.Added, l.Id, Describe(_after, l));
        foreach (var l in _before.Links)
        {
            if (Twin(l, _after) is not { } now)
            {
                Add(ChangeArea.Links, ChangeKind.Removed, drawn[l.Id], Describe(_before, l));
                continue;
            }
            var fields = new Fields();
            fields.Compare("Origen", l.From, now.From, NameOf(_before, l.From), NameOf(_after, now.From));
            fields.Compare("Destino", l.To, now.To, NameOf(_before, l.To), NameOf(_after, now.To));
            fields.Compare(ServiceCatalog.Links[l.Kind].Props, l.Props, now.Props);
            if (fields.Count > 0)
                Add(ChangeArea.Links, ChangeKind.Changed, l.Id, Describe(_after, now), fields);
            else if (l.Label != now.Label || l.Text != now.Text || Json(l.Route) != Json(now.Route))
                redrawn.Add(Describe(_after, now));
        }
    }

    private void Data()
    {
        var (was, now) = (_before.Meta, _after.Meta);
        var fields = new Fields();
        fields.Compare("Descripción", was.Description, now.Description);
        foreach (var key in new[] { "criticality", "dataClassification", "primaryRegion" })
            Meta(key);
        fields.Compare("Región secundaria", was.SecondaryRegion, now.SecondaryRegion);
        foreach (var key in new[] { "rtoHours", "rpoHours", "targetSlo" })
            Meta(key);
        if (fields.Count > 0)
            Add(ChangeArea.Data, ChangeKind.Changed, null, "Datos de la arquitectura", fields);

        void Meta(string key)
        {
            var def = Guidance.Field(_after, Guidance.Meta, key)!;
            var (b, a) = (Guidance.Value(_before, Guidance.Meta, key), Guidance.Value(_after, Guidance.Meta, key));
            fields.Compare(def.Label, b, a, def.Show(b), def.Show(a));
        }
    }

    private void Requirements() =>
        Listed(
            ChangeArea.Requirements,
            a => a.Requirements,
            r => r.Id,
            (a, r) => $"{NameOf(a, r.From)} → {NameOf(a, r.To)}",
            (f, was, now) =>
            {
                f.Compare("Requisito", Kind(was), Kind(now));
                f.Compare("Origen", was.From, now.From, NameOf(_before, was.From), NameOf(_after, now.From));
                f.Compare("Destino", was.To, now.To, NameOf(_before, was.To), NameOf(_after, now.To));
                f.Compare("Puerto", Port(was), Port(now));
                f.Compare("Motivo", was.Reason, now.Reason);
            }
        );

    private static string Kind(Requirement r) =>
        r.Kind == RequirementKind.MustReach ? "Debe llegar"
        : r.AllowProxy ? "No debe llegar, salvo por un proxy"
        : "No debe llegar";

    private static string? Port(Requirement r) => r.Port is { } p ? $"{r.Protocol}/{p}" : null;

    private void Decisions() =>
        Listed(
            ChangeArea.Decisions,
            a => a.Decisions,
            d => d.Id,
            (_, d) => d.Title,
            (f, was, now) =>
            {
                f.Compare("Título", was.Title, now.Title);
                f.Compare("Estado", DesignDocument.Label(was.Status), DesignDocument.Label(now.Status));
                f.Compare("Fecha", was.Date?.ToString("yyyy-MM-dd", Inv), now.Date?.ToString("yyyy-MM-dd", Inv));
                f.Compare("Contexto", was.Context, now.Context);
                f.Compare("Alternativas", was.Alternatives, now.Alternatives);
                f.Compare("Decisión", was.Choice, now.Choice);
                f.Compare("Consecuencias", was.Consequences, now.Consequences);
                f.Compare(
                    "Afecta a",
                    string.Join('|', was.Elements.Order(StringComparer.Ordinal)),
                    string.Join('|', now.Elements.Order(StringComparer.Ordinal)),
                    Names(_before, was.Elements),
                    Names(_after, now.Elements)
                );
            }
        );

    private void Exemptions() =>
        Listed(
            ChangeArea.Exemptions,
            a => a.Exemptions,
            e => $"{e.RuleId}|{e.ElementId}",
            (a, e) => e.ElementId is { } id ? $"{e.RuleId} en {NameOf(a, id)}" : e.RuleId,
            (f, was, now) =>
            {
                f.Compare("Justificación", was.Justification, now.Justification);
                f.Compare("Responsable", was.Owner, now.Owner);
                f.Compare("Caduca", was.Expires.ToString("yyyy-MM-dd", Inv), now.Expires.ToString("yyyy-MM-dd", Inv));
            }
        );

    private void Listed<T>(
        ChangeArea area,
        Func<Architecture, List<T>> list,
        Func<T, string> key,
        Func<Architecture, T, string> name,
        Action<Fields, T, T> compare
    )
        where T : class
    {
        foreach (var (was, now) in Pair(list(_before), list(_after), key))
        {
            if (was is null)
                Add(area, ChangeKind.Added, null, name(_after, now!));
            else if (now is null)
                Add(area, ChangeKind.Removed, null, name(_before, was));
            else
            {
                var fields = new Fields();
                compare(fields, was, now);
                if (fields.Count > 0)
                    Add(area, ChangeKind.Changed, null, name(_after, now), fields);
            }
        }
    }

    private static IEnumerable<(T? Before, T? After)> Pair<T>(List<T> before, List<T> after, Func<T, string> key)
        where T : class
    {
        var now = after.ToLookup(key);
        var was = before.ToLookup(key);
        foreach (var b in was)
            yield return (b.First(), now[b.Key].FirstOrDefault());
        foreach (var a in now.Where(a => !was.Contains(a.Key)))
            yield return (null, a.First());
    }

    private void Add(ChangeArea area, ChangeKind kind, string? id, string name, IReadOnlyList<ChangedField>? fields = null) =>
        _changes.Add(new(area, kind, id, name, fields ?? []));

    private static string Describe(Node n) => $"{n.Name} ({ServiceCatalog.Find(n.Service)?.Name ?? n.Service})";

    private static string Describe(Architecture a, Link l) => $"{ServiceCatalog.Links[l.Kind].Label} de {NameOf(a, l.From)} a {NameOf(a, l.To)}";

    private static string NameOf(Architecture a, string id) =>
        a.Find(id)?.Name
        ?? (
            a.Links.FirstOrDefault(l => l.Id == id) is { } l ? Describe(a, l)
            : a.Requirements.FirstOrDefault(r => r.Id == id) is { } r ? $"{a.Find(r.From)?.Name} → {a.Find(r.To)?.Name}"
            : id
        );

    private static string? Names(Architecture a, List<string> ids) => ids.Count == 0 ? null : string.Join(", ", ids.Select(id => NameOf(a, id)));

    private static bool Far(double a, double b) => Math.Abs(a - b) > .5;

    private static string Json<T>(T v) => JsonSerializer.Serialize(v);

    private sealed class Fields : List<ChangedField>
    {
        public void Compare(string label, string? before, string? after) => Compare(label, before, after, before, after);

        /// <summary>Compara los valores y enseña sus nombres.</summary>
        public void Compare(string label, string? before, string? after, string? shownBefore, string? shownAfter)
        {
            static string? Text(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            if (Text(before) != Text(after))
                Add(new(label, Text(shownBefore), Text(shownAfter)));
        }

        public void Compare(PropDef[] defs, Dictionary<string, string> before, Dictionary<string, string> after)
        {
            var order = defs.Select(d => d.Key).Concat(before.Keys).Concat(after.Keys).Distinct();
            foreach (var key in order)
            {
                var def = Array.Find(defs, d => d.Key == key);
                var (b, a) = (before.GetValueOrDefault(key), after.GetValueOrDefault(key));
                Compare(def?.Label ?? key, b, a, def is null ? b : def.Show(b), def is null ? a : def.Show(a));
            }
        }
    }
}
