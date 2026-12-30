using ArchSimulator.Core.Catalog;

namespace ArchSimulator.Shared.Editor;

public sealed partial class EditorState
{
    private Dictionary<string, string> _icons = [];

    /// <summary>Datos actualizados desde Azure. Vacío: los de la app.</summary>
    public CatalogData Catalog { get; private set; } = CatalogData.Empty;

    public void SetCatalog(CatalogData data)
    {
        Catalog = data;
        // Como imagen incrustada: funciona igual en la web y en Windows, y un SVG así no puede ejecutar código.
        _icons = data.Icons.ToDictionary(i => i.Key, i => "data:image/svg+xml;charset=utf-8," + Uri.EscapeDataString(i.Value));
        Notify();
    }

    public string Icon(string service) => _icons.GetValueOrDefault(service) ?? $"_content/ArchSimulator.Shared/icons/{service}.svg";
}
