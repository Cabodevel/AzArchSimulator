namespace ArchSimulator.Core.Catalog;

/// <param name="Zone">Zona de datos de Foundry: eu, us o apac. Nulo si no está en ninguna.</param>
/// <param name="Restricted">Hay que pedir acceso a Microsoft.</param>
/// <param name="Soon">Anunciada, aún sin abrir.</param>
public sealed record AzureRegion(string Code, string Name, string Country, string Area, string? Zone, bool Restricted, bool Soon)
{
    public string Label => $"{Name}, {Country}{(Restricted ? ", acceso restringido" : Soon ? ", aún sin abrir" : "")}";
}

/// <summary>Regiones públicas de Azure. Solo sugiere: se admite cualquier otra, como las de nubes soberanas.</summary>
public static class RegionCatalog
{
    private static readonly Lazy<IReadOnlyList<AzureRegion>> List = new(Read);
    private static readonly Lazy<Dictionary<string, AzureRegion>> ByCode = new(() => List.Value.ToDictionary(r => r.Code));

    public static IReadOnlyList<AzureRegion> All => List.Value;

    /// <summary>«Spain Central» y «spaincentral» son la misma. Nulo si no hay texto.</summary>
    public static string? Code(string? text) =>
        text is not null && string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant() is { Length: > 0 } code ? code : null;

    public static AzureRegion? Find(string? text) => Code(text) is { } code ? ByCode.Value.GetValueOrDefault(code) : null;

    /// <summary>El código si es una región conocida. Si no, lo escrito.</summary>
    public static string? Canonical(string? text) => Find(text)?.Code ?? (string.IsNullOrWhiteSpace(text) ? null : text.Trim());

    /// <summary>Nombre para leer. Lo desconocido se queda como está.</summary>
    public static string NameOf(string text) => Find(text)?.Name ?? text;

    private static List<AzureRegion> Read()
    {
        using var text = new StreamReader(typeof(RegionCatalog).Assembly.GetManifestResourceStream("ArchSimulator.Core.Catalog.regiones.txt")!);
        List<AzureRegion> all = [];
        while (text.ReadLine() is { } line)
            if (line.Length > 0 && line[0] != '#' && line.Split('|') is [var code, var name, var country, var area, var zone, var access])
                all.Add(new(code, name, country, area, zone.Length > 0 ? zone : null, access == "restricted", access == "preview"));
        return all;
    }
}
