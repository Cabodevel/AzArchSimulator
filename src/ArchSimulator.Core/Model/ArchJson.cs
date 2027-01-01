using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ArchSimulator.Core.Catalog;

namespace ArchSimulator.Core.Model;

public static class ArchJson
{
    private const double MaxUsage = 1e12;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitEmpty } },
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static void OmitEmpty(JsonTypeInfo t)
    {
        foreach (var p in t.Properties.Where(p => p.PropertyType == typeof(List<Requirement>) || p.PropertyType == typeof(List<Decision>)))
            p.ShouldSerialize = (_, v) => v is System.Collections.ICollection { Count: > 0 };
    }

    public static string Serialize(Architecture a) => JsonSerializer.Serialize(a, Options);

    public static Architecture Deserialize(string json) =>
        JsonSerializer.Deserialize<Architecture>(json, Options) ?? throw new JsonException("Documento vacío.");

    /// <summary>Rechaza lo que no se puede abrir y corrige lo demás.</summary>
    internal static void Check(Architecture a)
    {
        if (a.SchemaVersion > Architecture.CurrentSchema)
            throw new JsonException($"El archivo usa el formato {a.SchemaVersion}; esta versión admite hasta el {Architecture.CurrentSchema}.");
        if (a.Nodes.Count > Architecture.MaxNodes)
            throw new JsonException($"El diseño tiene {a.Nodes.Count} elementos; el máximo es {Architecture.MaxNodes}.");
        // Limpiar quita los ciclos: después, subir por los contenedores siempre termina.
        Clean(a);
        var ids = a.Nodes.ToDictionary(n => n.Id);
        foreach (var n in a.Nodes)
        {
            var depth = 1;
            for (var p = n.Parent; p is not null; p = ids[p].Parent)
                if (++depth > Architecture.MaxDepth)
                    throw new JsonException($"El diseño tiene más de {Architecture.MaxDepth} contenedores uno dentro de otro.");
        }
    }

    /// <summary>Corrige lo que venga mal, sea de un archivo o de un cambio a medias.</summary>
    internal static Architecture Clean(Architecture a)
    {
        if (a.Nodes.Any(n => string.IsNullOrEmpty(n.Id)) || a.Nodes.GroupBy(n => n.Id).Any(g => g.Count() > 1))
            throw new JsonException("El archivo contiene identificadores vacíos o repetidos.");
        if (a.Meta.TargetSlo is not (null or > 0 and <= 100))
            a.Meta.TargetSlo = null;
        var ids = a.Nodes.ToDictionary(n => n.Id);
        a.Links.RemoveAll(l => !ids.ContainsKey(l.From) || !ids.ContainsKey(l.To));
        foreach (var l in a.Links)
        {
            l.Route = l.Route?.Clean();
            l.Text = l.Text?.Clean();
            if (l.Label?.Length > Link.MaxLabel)
                l.Label = l.Label[..Link.MaxLabel];
        }
        a.Annotations = [.. (a.Annotations ?? []).Where(n => n is not null && n.Clean(ids.ContainsKey)).Take(Annotation.MaxCount)];
        var used = ids.Keys.Concat(a.Links.Select(l => l.Id)).ToHashSet();
        foreach (var n in a.Annotations.Where(n => string.IsNullOrEmpty(n.Id) || !used.Add(n.Id)))
        {
            n.Id = Guid.NewGuid().ToString("n");
            used.Add(n.Id);
        }
        a.Decisions = [.. (a.Decisions ?? []).Where(d => d is not null).Take(Decision.MaxCount)];
        var decisions = new HashSet<string>();
        foreach (var d in a.Decisions)
        {
            d.Clean(a.Exists);
            if (string.IsNullOrEmpty(d.Id) || !decisions.Add(d.Id))
                d.Id = Guid.NewGuid().ToString("n");
        }
        var reqs = new HashSet<string>();
        a.Requirements = [.. (a.Requirements ?? []).Where(r => r is not null && r.Clean(ids.ContainsKey)).Take(Requirement.MaxCount)];
        foreach (var r in a.Requirements.Where(r => string.IsNullOrEmpty(r.Id) || used.Contains(r.Id) || !reqs.Add(r.Id)))
            r.Id = Guid.NewGuid().ToString("n");
        foreach (var n in a.Nodes)
        {
            n.Text = n.Text?.Clean();
            n.Fill = TextStyle.Hex(n.Fill);
            n.Stroke = TextStyle.Hex(n.Stroke);
            n.Usage = n.Usage?.Where(u => u.Value is >= 0 and <= MaxUsage).ToDictionary() is { Count: > 0 } usage ? usage : null;
            if (n.Parent is not null && !ids.ContainsKey(n.Parent))
                n.Parent = null;
            // un ciclo de contenedores colgaría cualquier recorrido
            var seen = new HashSet<string> { n.Id };
            for (var p = n.Parent; p is not null; )
            {
                if (!ids.TryGetValue(p, out var parent) || !seen.Add(p))
                {
                    n.Parent = null;
                    break;
                }
                p = parent.Parent;
            }
        }
        // Lo que hay dentro tiene que verse.
        foreach (var n in a.Nodes)
            if (n.Parent is { } p && ServiceCatalog.Find(ids[p].Service)?.Expandable == true)
                ids[p].Open = true;
        return a;
    }
}
