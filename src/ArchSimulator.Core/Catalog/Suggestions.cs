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
}
