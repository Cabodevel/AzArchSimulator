using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Catalog;

/// <summary>Qué ofrecer en un campo de texto libre.</summary>
public static class Suggestions
{
    /// <summary>Opciones por grupos. Vacío si no hay nada que sugerir.</summary>
    /// <param name="element">Elemento o conexión al que pertenece la propiedad.</param>
    /// <param name="data">Datos actualizados desde Azure, si los hay.</param>
    public static IReadOnlyList<OptionGroup> For(Architecture arch, string element, PropDef prop, CatalogData? data = null)
    {
        if (prop.Type != PropType.Text)
            return [];
        if (prop.Key is "region" or "primaryRegion" or "secondaryRegion")
            return Regions(arch, data);
        if (prop.Key == "model" && arch.Find(element) is { Service: "foundryModel" } deployment)
            return Models(arch, deployment, data);
        // El rol depende de a qué se da acceso.
        if (prop.Key == "role" && arch.Links.FirstOrDefault(l => l.Id == element) is { Kind: LinkKind.Rbac } link)
            return arch.Find(link.To) is { } to ? RoleCatalog.For(to.Service, data) : [];
        if (prop.Suggestions.Length == 0)
            return [];
        if (data is null || arch.Find(element) is not { } node)
            return [new("", prop.Suggestions)];
        var plans = data.PlansOf(node.Service, prop.Key);
        string[] more = [.. plans.Except(prop.Suggestions)];
        if (more.Length == 0)
            return [new("", prop.Suggestions)];
        var machines = ReferenceEquals(plans, data.Plans.GetValueOrDefault(CatalogData.MachinePlans));
        return [new("Habituales", prop.Suggestions), new(machines ? $"Otros tamaños en {data.Region}" : RoleCatalog.NewTitle, more)];
    }

    /// <summary>Primero las del diseño: lo normal es repetir una.</summary>
    private static IReadOnlyList<OptionGroup> Regions(Architecture arch, CatalogData? data)
    {
        string[] used =
        [
            .. new[] { arch.Meta.PrimaryRegion, arch.Meta.SecondaryRegion }
                .Concat(arch.Nodes.Select(n => n.Get("region")))
                .Select(RegionCatalog.Code)
                .OfType<string>()
                .Distinct(),
        ];
        return
        [
            .. new OptionGroup[] { new("En este diseño", used) }
                .Concat(RegionCatalog.Of(data).GroupBy(r => r.Area).Select(g => new OptionGroup(g.Key, [.. g.Select(r => r.Code).Except(used)])))
                .Where(g => g.Values.Count > 0)
                .Select(g => g with { Note = v => RegionCatalog.Find(v, data)?.Label }),
        ];
    }

    /// <summary>Primero los modelos que están en la región con ese tipo de despliegue.</summary>
    private static IReadOnlyList<OptionGroup> Models(Architecture arch, Node deployment, CatalogData? data)
    {
        var (region, type) = (new ArchIndex(arch).Region(deployment), deployment.Get("deploymentType"));
        var offers = ModelCatalog.Of(data);
        string[] all = [.. offers.Select(o => o.Name).Distinct()];
        if (region is null)
            return [new("", all)];
        string[] here = [.. offers.Where(o => (type is null || o.Type == type) && o.Regions.Contains(region)).Select(o => o.Name).Distinct()];
        var how = type is null ? "" : $" como {Proposals.FoundryAdvisor.TypeName(type)}";
        return
        [
            .. new OptionGroup[]
            {
                new($"En {RegionCatalog.NameOf(region)}{how}", here),
                new("En otra región o con otro despliegue", [.. all.Except(here)]),
            }.Where(g => g.Values.Count > 0),
        ];
    }

    /// <summary>Qué región tiene un elemento y de dónde le viene.</summary>
    public static string RegionNote(Architecture arch, string element, CatalogData? data = null)
    {
        if (arch.Find(element) is not { } n)
            return "";
        if (n.Get("region") is { } own)
            return RegionNote(own, data) + (n.Service == "resourceGroup" ? " La usan los recursos del grupo que no declaren otra." : "");
        return new ArchIndex(arch).RegionOf(n) switch
        {
            null => "Sin declarar. Elígela aquí, en su grupo o en la arquitectura.",
            (var code, null) => $"La de la arquitectura: {RegionCatalog.NameOf(code)}.",
            (var code, var from) => $"Heredada de {from.Name}: {RegionCatalog.NameOf(code)}.",
        };
    }

    /// <summary>Qué se sabe de una región escrita a mano.</summary>
    public static string RegionNote(string? region, CatalogData? data = null) =>
        string.IsNullOrWhiteSpace(region) ? "Ejemplo: spaincentral"
        : RegionCatalog.Find(region, data) is not { } r ? $"«{region.Trim()}» no está en la lista de regiones de Azure. Comprueba el código."
        : r.Restricted ? $"{r.Name}, {r.Country}. Es de acceso restringido: hay que pedirlo a Microsoft."
        : r.Soon ? $"{r.Name}, {r.Country}. Microsoft aún no la ha abierto."
        : $"{r.Name}, {r.Country}.";
}
