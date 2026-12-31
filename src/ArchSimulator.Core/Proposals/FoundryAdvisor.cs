using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Proposals;

/// <summary>
/// Qué modelos hay en la región de una cuenta de Foundry y dónde se procesan los datos. Son avisos y no reglas:
/// la disponibilidad cambia cada pocas semanas y actualizarla no puede cambiar un veredicto.
/// </summary>
public static class FoundryAdvisor
{
    /// <summary>Otra forma de tener el modelo: en otra región con el mismo despliegue, o en la misma con otro.</summary>
    /// <param name="Zone">Zona de datos donde se procesa. Nula si no está en ninguna.</param>
    /// <param name="Used">El diseño ya usa esa región.</param>
    private sealed record Option(AzureRegion Region, string Type, bool Used, AzureRegion Home)
    {
        public bool Global => Type.StartsWith("global", StringComparison.Ordinal);
        public bool Moves => Region.Code != Home.Code;
        public bool SameZone => Region.Zone == Home.Zone && (Region.Zone is not null || Region.Country == Home.Country);
    }

    /// <summary>Con una región en la misma zona de datos, las de fuera no se proponen.</summary>
    private static IEnumerable<Option> Near(IEnumerable<Option> options)
    {
        var all = options.ToList();
        return all.Any(o => o.SameZone) ? all.Where(o => o.SameZone) : all;
    }

    /// <summary>Qué se sugiere antes: lo que no saca los datos de su zona, después lo más próximo y lo global al final.</summary>
    private static IEnumerable<Option> Rank(IEnumerable<Option> options) =>
        options
            .OrderBy(o =>
                o.Global ? 2
                : o.SameZone ? 0
                : 1
            )
            .ThenBy(o => o.Moves)
            .ThenBy(o => !o.Used)
            .ThenBy(o => o.Region.Area != o.Home.Area)
            .ThenBy(o => o.Region.Name, StringComparer.Ordinal);

    public static List<NetworkHint> Hints(Architecture a, string id, CatalogData? data = null)
    {
        var ix = new ArchIndex(a);
        return ix.Node(id) switch
        {
            { Service: "foundryModel" } n => Model(ix, n, data),
            { Service: "foundryAccount" } n => Account(ix, n, data),
            _ => [],
        };
    }

    /// <summary>Dónde se procesan las peticiones y dónde queda lo guardado. Nulo si falta la región o el tipo.</summary>
    public static (string Processed, string Stored)? Residency(ArchIndex ix, Node model)
    {
        if (model.Get("deploymentType") is not { } type || ix.Region(model) is not { } code)
            return null;
        var region = RegionCatalog.Find(code);
        var place = region?.Country ?? code;
        return (
            type.StartsWith("global", StringComparison.Ordinal) ? "en cualquier región del mundo"
            : type.StartsWith("dataZone", StringComparison.Ordinal)
                ? region?.Zone switch
                {
                    "eu" => "en la zona de datos de la UE",
                    "us" => "en la zona de datos de Estados Unidos",
                    "apac" => "en la zona de datos de Asia-Pacífico",
                    _ => "en la zona de datos de su región",
                }
            : $"en {region?.Name ?? code}",
            place
        );
    }

    private static List<NetworkHint> Model(ArchIndex ix, Node n, CatalogData? data)
    {
        List<NetworkHint> hints = [.. Availability(ix, n, data)];
        if (Residency(ix, n) is var (processed, stored))
            hints.Add(new($"Las peticiones se procesan {processed}. Lo que se guarda queda en {stored}."));
        return hints;
    }

    private static IEnumerable<NetworkHint> Availability(ArchIndex ix, Node n, CatalogData? data)
    {
        if (n.Get("model") is not { } text)
            yield break;
        if (ModelCatalog.Split(text) is not var (model, version))
        {
            yield return new("Elige modelo y versión para saber si está en esta región.");
            yield break;
        }
        var offers = Offers(model, version, data);
        if (offers.Count == 0)
        {
            var known = Offers(model, null, data).Count > 0;
            yield return new(
                known
                    ? $"No conozco la versión {version} de {model}, así que no sé en qué regiones está. {Source(data)}"
                    : $"No conozco «{model}», así que no sé en qué regiones está. {Source(data)}"
            );
            yield break;
        }
        if (ix.Region(n) is not { } code)
        {
            yield return new($"Falta la región de Foundry: de ella depende que {model} esté disponible.");
            yield break;
        }
        var here = offers.Where(o => o.Regions.Contains(code)).Select(o => o.Type).Distinct().ToList();
        if (n.Get("deploymentType") is not { } type)
        {
            yield return new(
                here.Count > 0
                    ? $"En {RegionCatalog.NameOf(code)}, {text} está como {string.Join(", ", here.Select(TypeName))}."
                    : $"{text} no figura en {RegionCatalog.NameOf(code)} con ningún tipo de despliegue. {Source(data)}"
            );
            yield break;
        }
        if (here.Contains(type))
            yield break;
        var places = offers
            .Where(o => o.Type == type)
            .SelectMany(o => o.Regions)
            .Distinct()
            .Select(r => (Name: RegionCatalog.NameOf(r), Region: RegionCatalog.Find(r, data)))
            // Las de su zona primero: son las que se suelen buscar.
            .OrderBy(r => r.Region?.Zone != RegionCatalog.Find(code, data)?.Zone)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => r.Name)
            .ToList();
        yield return new(
            $"{text} no figura en {RegionCatalog.NameOf(code)} como {TypeName(type)}. "
                + (
                    places.Count == 0
                        ? "Tampoco en ninguna otra región. "
                        : $"Sí en {string.Join(", ", places.Take(5))}{(places.Count > 5 ? $" y {places.Count - 5} más" : "")}. "
                )
                + Source(data)
        );
        if (RegionCatalog.Find(code, data) is not { } home || ix.Parent(n) is not { Service: "foundryAccount" } account)
            yield break;
        var used = ix.Arch.Nodes.Select(ix.Region).ToHashSet();
        // Pasar de pago por uso a capacidad reservada, o al revés, es otra decisión.
        var others = here.Where(t => Reserved(t) == Reserved(type)).Select(t => new Option(home, t, true, home));
        var regions = offers
            .Where(o => o.Type == type)
            .SelectMany(o => o.Regions)
            .Distinct()
            .Select(r => RegionCatalog.Find(r, data))
            .Where(r => r is { Restricted: false, Soon: false } && r.Code != code)
            .Select(r => new Option(r!, type, used.Contains(r!.Code), home));
        var moves = 0;
        // Dos regiones bastan para elegir: las demás están en el texto.
        foreach (var o in Rank(others.Concat(Near(regions))).Where(o => !o.Moves || ++moves <= 2))
            yield return o.Moves ? Move(ix, account, o.Region, data) : Retype(n, text, o);
    }

    private static NetworkHint Retype(Node n, string text, Option o) =>
        new(
            $"En {o.Region.Name} está como {TypeName(o.Type)}{(o.Global ? ": los datos se pueden procesar en cualquier región del mundo" : "")}.",
            $"Usar {TypeName(o.Type)}",
            new()
            {
                Summary = $"{text} como {TypeName(o.Type)}",
                Set =
                [
                    new()
                    {
                        Id = n.Id,
                        Key = "deploymentType",
                        Value = o.Type,
                    },
                ],
            }
        );

    private static NetworkHint Move(ArchIndex ix, Node account, AzureRegion to, CatalogData? data)
    {
        var lost = Models(ix, account)
            .Where(m => In(m, ix.Region(account), data) == true && In(m, to.Code, data) == false)
            .Select(m => m.Get("model")!)
            .Distinct()
            .ToList();
        var losing = lost.Count == 0 ? "" : $" {string.Join(", ", lost)} {(lost.Count == 1 ? "dejaría" : "dejarían")} de estar.";
        return new(
            $"Cambiar a {to.Name} mueve toda la cuenta {account.Name}.{losing}",
            $"Llevar a {to.Name}",
            new()
            {
                Summary = $"{account.Name} en {to.Name}",
                Set =
                [
                    new()
                    {
                        Id = account.Id,
                        Key = "region",
                        Value = to.Code,
                    },
                ],
                Assumptions =
                [
                    $"La región es de la cuenta: cambia para todos los modelos, proyectos y agentes de {account.Name}. Una cuenta ya creada no se puede mover, hay que crear otra.",
                    .. lost.Count == 0 ? Array.Empty<string>() : [$"En {to.Name} no figura {string.Join(", ", lost)} con su tipo de despliegue."],
                ],
            }
        );
    }

    private static List<NetworkHint> Account(ArchIndex ix, Node n, CatalogData? data)
    {
        var region = ix.Region(n);
        var missing = Models(ix, n).Where(m => In(m, region, data) == false).ToList();
        if (missing.Count == 0)
            return [];
        List<NetworkHint> hints =
        [
            new(
                $"En {RegionCatalog.NameOf(region!)} no figura{(missing.Count == 1 ? "" : "n")} {string.Join(", ", missing.Select(m => $"{m.Get("model")} ({TypeName(m.Get("deploymentType")!)})"))}. {Source(data)}"
            ),
        ];
        if (RegionCatalog.Find(region, data) is not { } home)
            return hints;
        var used = ix.Arch.Nodes.Select(ix.Region).ToHashSet();
        var all = RegionCatalog
            .Of(data)
            .Where(r => !r.Restricted && !r.Soon && r != home && Models(ix, n).All(m => In(m, r.Code, data) != false))
            .Select(r => new Option(r, "", used.Contains(r.Code), home));
        hints.AddRange(Rank(Near(all)).Take(2).Select(o => Move(ix, n, o.Region, data)));
        return hints;
    }

    private static IEnumerable<Node> Models(ArchIndex ix, Node account) => ix.Children(account).Where(c => c.Service == "foundryModel");

    /// <summary>¿Figura el modelo en la región? Nulo si no se puede saber.</summary>
    private static bool? In(Node model, string? region, CatalogData? data) =>
        region is null || model.Get("deploymentType") is not { } type || ModelCatalog.Split(model.Get("model")) is not var (name, version) ? null
        : Offers(name, version, data) is { Count: > 0 } offers ? offers.Any(o => o.Type == type && o.Regions.Contains(region))
        : null;

    private static List<ModelOffer> Offers(string model, string? version, CatalogData? data) =>
        [
            .. ModelCatalog
                .Of(data)
                .Where(o =>
                    o.Model.Equals(model, StringComparison.OrdinalIgnoreCase)
                    && (version is null || o.Version.Equals(version, StringComparison.OrdinalIgnoreCase))
                ),
        ];

    private static bool Reserved(string type) => type.EndsWith("rovisioned", StringComparison.Ordinal);

    public static string TypeName(string type) => ServiceCatalog.Get("foundryModel").Prop("deploymentType")!.Show(type)!;

    private static string Source(CatalogData? data) =>
        $"Datos de Microsoft de {(data is { Models.Length: > 0, At: { } at } ? at.ToString("d/M/yyyy", System.Globalization.CultureInfo.InvariantCulture) : ModelCatalog.ReadAt)}.";
}
