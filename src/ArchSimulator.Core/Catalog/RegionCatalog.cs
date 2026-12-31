using System.Text.RegularExpressions;

namespace ArchSimulator.Core.Catalog;

/// <summary>Una región de Azure, con lo que hace falta para elegirla.</summary>
/// <param name="Zone">Zona de datos de Foundry: eu, us o apac. Nulo si no está en ninguna.</param>
/// <param name="Restricted">Hay que pedir acceso a Microsoft.</param>
/// <param name="Soon">Anunciada, aún sin abrir.</param>
public sealed record AzureRegion(string Code, string Name, string Country, string Area, string? Zone, bool Restricted, bool Soon)
{
    public string Label => $"{Name}, {Country}{(Restricted ? ", acceso restringido" : Soon ? ", aún sin abrir" : "")}";
}

/// <summary>Regiones públicas de Azure. Solo sugiere: se admite cualquier otra, como las de nubes soberanas.</summary>
public static partial class RegionCatalog
{
    private static readonly Lazy<string[]> Own = new(() =>
    {
        using var text = new StreamReader(typeof(RegionCatalog).Assembly.GetManifestResourceStream("ArchSimulator.Core.Catalog.regiones.txt")!);
        return [.. text.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l[0] != '#')];
    });
    private static readonly Lazy<IReadOnlyList<AzureRegion>> List = new(() => Parse(Own.Value));
    private static readonly Lazy<Dictionary<string, AzureRegion>> ByCode = new(() => List.Value.ToDictionary(r => r.Code));

    public static IReadOnlyList<AzureRegion> All => List.Value;

    /// <summary>Los datos que trae la app: «código|nombre|país|continente|zona de datos|acceso».</summary>
    public static string[] Lines => Own.Value;

    public static IReadOnlyList<AzureRegion> Of(CatalogData? data) => data is { Regions.Length: > 0 } ? Parse(data.Regions) : All;

    /// <summary>«Spain Central» y «spaincentral» son la misma. Nulo si no hay texto.</summary>
    public static string? Code(string? text) =>
        text is not null && string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant() is { Length: > 0 } code ? code : null;

    public static AzureRegion? Find(string? text) => Code(text) is { } code ? ByCode.Value.GetValueOrDefault(code) : null;

    /// <summary>La región de ese código o nombre. Nulo si no figura.</summary>
    /// <param name="data">Datos actualizados desde Azure, si los hay.</param>
    public static AzureRegion? Find(string? text, CatalogData? data) => Code(text) is { } code ? Of(data).FirstOrDefault(r => r.Code == code) : null;

    /// <summary>El código si es una región conocida. Si no, lo escrito.</summary>
    public static string? Canonical(string? text) => Find(text)?.Code ?? (string.IsNullOrWhiteSpace(text) ? null : text.Trim());

    /// <summary>Nombre para leer. Lo desconocido se queda como está.</summary>
    public static string NameOf(string text) => Find(text)?.Name ?? text;

    private static List<AzureRegion> Parse(IEnumerable<string> lines) =>
        [
            .. from l in lines
            let f = l.Split('|')
            where f.Length == 6
            select new AzureRegion(f[0], f[1], f[2], f[3], f[4].Length > 0 ? f[4] : null, f[5] == "restricted", f[5] == "preview"),
        ];

    private static readonly Dictionary<string, string> Areas = new()
    {
        ["Americas"] = "América",
        ["Europe"] = "Europa",
        ["Middle East"] = "Oriente Medio",
        ["Africa"] = "África",
        ["Asia Pacific"] = "Asia-Pacífico",
    };

    /// <summary>
    /// Lee «Azure regions list» de Microsoft Learn en Markdown. No dice el país en español ni la zona de datos:
    /// se conservan los que trae la app, y en una región nueva queda la geografía de Microsoft y ninguna zona.
    /// </summary>
    /// <exception cref="InvalidDataException">La tabla no tiene la forma esperada.</exception>
    public static string[] Read(string markdown)
    {
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        string? area = null;
        foreach (var line in markdown.Split('\n').Select(l => l.Trim()))
        {
            if (line.StartsWith('#'))
                area = AreaTab().Match(line) is { Success: true } m ? Areas.GetValueOrDefault(m.Groups[1].Value) : null;
            if (
                area is null
                || !line.StartsWith('|')
                || line.StartsWith("| Region |", StringComparison.Ordinal)
                || line.StartsWith("| ---", StringComparison.Ordinal)
            )
                continue;
            var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (cells.Length != 6)
                throw new InvalidDataException("Tabla de regiones no prevista.");
            var name = Picture().Replace(cells[0], "").Trim();
            var code = cells[5];
            if (Code(name) != code || !Plain().IsMatch(name) || !Plain().IsMatch(cells[4]))
                throw new InvalidDataException("Región no prevista.");
            var access =
                cells[0].Contains("restricted", StringComparison.OrdinalIgnoreCase) ? "restricted"
                : cells[0].Contains("coming soon", StringComparison.OrdinalIgnoreCase) ? "preview"
                : "";
            var known = Find(code);
            found[code] = $"{code}|{name}|{known?.Country ?? cells[4]}|{area}|{known?.Zone}|{access}";
        }
        // En el mismo orden que la app, y las nuevas al final.
        string[] order = [.. All.Select(r => r.Code)];
        return [.. found.OrderBy(f => Array.IndexOf(order, f.Key) is >= 0 and var i ? i : int.MaxValue).Select(f => f.Value)];
    }

    [GeneratedRegex(@"\A# \[([A-Za-z ]+)\]")]
    private static partial Regex AreaTab();

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")]
    private static partial Regex Picture();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9 ]{1,40}\z")]
    private static partial Regex Plain();
}
