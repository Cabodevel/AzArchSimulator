using System.Security.Cryptography;
using System.Text;

namespace ArchSimulator.Core.Catalog;

/// <summary>
/// Datos de Azure más recientes que los de esta versión de la app. Vacío: valen los de la app.
/// Solo sirven para sugerir, dibujar y exportar: ninguna regla los lee, así que actualizar no cambia un veredicto.
/// </summary>
public sealed record CatalogData
{
    public static readonly CatalogData Empty = new();

    /// <summary>Todos los roles integrados: nombre e identificador.</summary>
    public Dictionary<string, string> Roles { get; init; } = [];

    /// <summary>Roles que la app no traía, por servicio.</summary>
    public Dictionary<string, string[]> ServiceRoles { get; init; } = [];

    /// <summary>Planes por «servicio.propiedad», como «appService.sku».</summary>
    public Dictionary<string, string[]> Plans { get; init; } = [];

    /// <summary>SVG de los iconos distintos de los de la app, por servicio.</summary>
    public Dictionary<string, string> Icons { get; init; } = [];

    /// <summary>Disponibilidad de los modelos de Foundry, con las líneas de <see cref="ModelCatalog"/>.</summary>
    public string[] Models { get; init; } = [];

    /// <summary>Regiones, con las líneas de <see cref="RegionCatalog"/>.</summary>
    public string[] Regions { get; init; } = [];

    /// <summary>Región de la que salen los tamaños de máquina.</summary>
    public string? Region { get; init; }
    public DateTimeOffset? At { get; init; }

    /// <summary>Datos de la app sobre los que se calculó. Si una versión trae otros, estos ya no valen.</summary>
    public string Base { get; init; } = "";

    /// <summary>Huella de los datos que trae esta versión.</summary>
    public static string AppBase => Fingerprint.Value;

    private static readonly Lazy<string> Fingerprint = new(() =>
    {
        var text = new StringBuilder();
        foreach (var (name, id) in RoleCatalog.Ids)
            text.Append(name).Append(id);
        foreach (var s in ServiceCatalog.All)
            text.Append(s.Id).Append(s.Icon).AppendJoin(',', s.Props.SelectMany(p => p.Suggestions));
        text.AppendJoin(';', ModelCatalog.Lines).AppendJoin(';', RegionCatalog.Lines);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    });

    /// <summary>Planes de una propiedad. Las máquinas comparten lista.</summary>
    public string[] PlansOf(string service, string key) =>
        Plans.GetValueOrDefault((service, key) is ("vmss", "sku") or ("aks", "nodeSize") ? MachinePlans : $"{service}.{key}", []);

    public const string MachinePlans = "vm.sku";

    /// <summary>Qué cambia para el usuario al pasar de unos datos a otros.</summary>
    public static IReadOnlyList<CatalogChange> Changes(CatalogData from, CatalogData to)
    {
        var list = new List<CatalogChange>();
        IReadOnlyDictionary<string, string> before = from.Roles.Count > 0 ? from.Roles : RoleCatalog.Ids,
            after = to.Roles.Count > 0 ? to.Roles : RoleCatalog.Ids;
        var old = before.GroupBy(r => r.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        var now = after.Select(r => r.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, id) in after.OrderBy(r => r.Key, StringComparer.Ordinal))
            if (!old.TryGetValue(id, out var was))
            {
                var on = to.ServiceRoles.Where(s => s.Value.Contains(name)).Select(s => ServiceCatalog.Find(s.Key)?.Name ?? s.Key).ToList();
                list.Add(new(UpdateKind.Added, "Roles", on.Count == 0 ? name : $"{name} ({string.Join(", ", on)})"));
            }
            else if (was != name)
                list.Add(new(UpdateKind.Changed, "Roles", $"{was} se llama ahora {name}"));
        foreach (var (id, name) in old.OrderBy(r => r.Value, StringComparer.Ordinal))
            if (!now.Contains(id))
                list.Add(new(UpdateKind.Removed, "Roles", name));

        foreach (var key in from.Plans.Keys.Union(to.Plans.Keys).Order(StringComparer.Ordinal))
        {
            var name = ServiceCatalog.Find(key.Split('.')[0])?.Name ?? key;
            string[] a = from.Plans.GetValueOrDefault(key, []),
                b = to.Plans.GetValueOrDefault(key, []);
            var known = Known(key);
            if (key == MachinePlans && from.Region != to.Region)
            {
                // Otra región es otra lista: enumerar las diferencias no diría nada.
                if (b.Length > 0)
                    list.Add(new(UpdateKind.Changed, "Planes", $"{name}: {b.Length} tamaños de {to.Region}"));
                continue;
            }
            Add(UpdateKind.Added, b.Except(a).Except(known));
            Add(UpdateKind.Removed, a.Except(b).Except(known));

            void Add(UpdateKind kind, IEnumerable<string> plans)
            {
                if (plans.ToList() is { Count: > 0 } p)
                    list.Add(new(kind, "Planes", $"{name}: {string.Join(", ", p.Take(20))}{(p.Count > 20 ? $" y {p.Count - 20} más" : "")}"));
            }
        }

        foreach (var s in ServiceCatalog.All)
            if (from.Icons.GetValueOrDefault(s.Id) != to.Icons.GetValueOrDefault(s.Id))
                list.Add(new(UpdateKind.Changed, "Iconos", s.Name));
        list.AddRange(RegionChanges(from, to));
        list.AddRange(ModelChanges(from, to));
        return list;
    }

    private static IEnumerable<CatalogChange> RegionChanges(CatalogData from, CatalogData to)
    {
        var before = RegionCatalog.Of(from).ToDictionary(r => r.Code);
        var after = RegionCatalog.Of(to).ToDictionary(r => r.Code);
        foreach (var r in after.Values)
            if (!before.TryGetValue(r.Code, out var was))
                yield return new(UpdateKind.Added, "Regiones", $"{r.Label} ({r.Code})");
            else if ((was.Restricted, was.Soon) != (r.Restricted, r.Soon))
                yield return new(
                    UpdateKind.Changed,
                    "Regiones",
                    $"{r.Name}: {(r.Restricted ? "acceso restringido" : r.Soon ? "aún sin abrir" : "abierta a todos")}"
                );
        foreach (var r in before.Values.Where(r => !after.ContainsKey(r.Code)))
            yield return new(UpdateKind.Removed, "Regiones", $"{r.Name} ({r.Code})");
    }

    private static IEnumerable<CatalogChange> ModelChanges(CatalogData from, CatalogData to)
    {
        static string Places(IEnumerable<string> codes) => string.Join(", ", codes.Select(RegionCatalog.NameOf));
        var before = ModelCatalog.Of(from).ToDictionary(o => (o.Name, o.Type));
        var after = ModelCatalog.Of(to).ToDictionary(o => (o.Name, o.Type));
        foreach (var (key, o) in after)
        {
            var label = $"{o.Name}, {Proposals.FoundryAdvisor.TypeName(o.Type)}";
            if (!before.TryGetValue(key, out var was))
            {
                yield return new(UpdateKind.Added, "Modelos de Foundry", $"{label}: {Places(o.Regions)}");
                continue;
            }
            string[] more = [.. o.Regions.Except(was.Regions)],
                less = [.. was.Regions.Except(o.Regions)];
            if (more.Length > 0)
                yield return new(UpdateKind.Changed, "Modelos de Foundry", $"{label}: ahora en {Places(more)}");
            if (less.Length > 0)
                yield return new(UpdateKind.Changed, "Modelos de Foundry", $"{label}: ya no en {Places(less)}");
        }
        foreach (var o in before.Where(b => !after.ContainsKey(b.Key)).Select(b => b.Value))
            yield return new(UpdateKind.Removed, "Modelos de Foundry", $"{o.Name}, {Proposals.FoundryAdvisor.TypeName(o.Type)}");
    }

    private static string[] Known(string key) => key.Split('.') is [var service, var prop] ? ServiceCatalog.Find(service)?.Prop(prop)?.Suggestions ?? [] : [];
}

public enum UpdateKind
{
    Added,
    Changed,
    Removed,
}

/// <summary>Una diferencia entre dos versiones de los datos, tal como se enseña.</summary>
/// <param name="Group">Roles, planes, iconos, regiones o modelos.</param>
public sealed record CatalogChange(UpdateKind Kind, string Group, string Text);

/// <summary>Resultado de buscar cambios. Aún no se ha aplicado nada.</summary>
/// <param name="Id">Lo que hay que aplicar. Vacío si no hay cambios.</param>
/// <param name="Problems">Fuentes que no se han podido leer. De ellas se conserva lo anterior.</param>
public sealed record CatalogCheck(string Id, IReadOnlyList<CatalogChange> Changes, IReadOnlyList<string> Problems);
