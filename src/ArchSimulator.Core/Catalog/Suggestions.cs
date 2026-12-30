using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Catalog;

/// <summary>Qué ofrecer en un campo de texto libre.</summary>
public static class Suggestions
{
    /// <param name="element">Elemento o conexión al que pertenece la propiedad.</param>
    public static IReadOnlyList<OptionGroup> For(Architecture arch, string element, PropDef prop)
    {
        if (prop.Type != PropType.Text)
            return [];
        // El rol depende de a qué se da acceso.
        if (prop.Key == "role" && arch.Links.FirstOrDefault(l => l.Id == element) is { Kind: LinkKind.Rbac } link)
            return arch.Find(link.To) is { } to ? RoleCatalog.For(to.Service) : [];
        return prop.Suggestions.Length > 0 ? [new("", prop.Suggestions)] : [];
    }
}
