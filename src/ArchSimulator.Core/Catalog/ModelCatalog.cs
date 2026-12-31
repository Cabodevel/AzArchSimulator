using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace ArchSimulator.Core.Catalog;

/// <summary>Regiones en las que Microsoft ofrece un modelo con un tipo de despliegue.</summary>
public sealed record ModelOffer(string Model, string Version, string Type, string[] Regions)
{
    public string Name => $"{Model} {Version}";
}

/// <summary>
/// En qué regiones está cada modelo de Foundry. Caduca en semanas, así que solo sirve para sugerir y avisar: ninguna regla lo lee.
/// Cada línea es «modelo|versión|tipo de despliegue|regiones».
/// </summary>
public static partial class ModelCatalog
{
    /// <summary>Cuándo se leyeron los datos que trae la app.</summary>
    public const string ReadAt = "diciembre de 2026";

    /// <summary>Títulos de las secciones de Microsoft y el tipo de despliegue del catálogo.</summary>
    private static readonly Dictionary<string, string> Sections = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Global Standard"] = "globalStandard",
        ["Data Zone Standard"] = "dataZoneStandard",
        ["Standard/Regional"] = "standard",
        ["Global Provisioned Managed"] = "globalProvisioned",
        ["Data Zone Provisioned Managed"] = "dataZoneProvisioned",
        ["Regional Provisioned Managed"] = "provisioned",
    };

    private static readonly Lazy<string[]> Own = new(() =>
    {
        using var text = new StreamReader(typeof(ModelCatalog).Assembly.GetManifestResourceStream("ArchSimulator.Core.Catalog.modelos.txt")!);
        return [.. text.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l[0] != '#')];
    });

    private static readonly ConditionalWeakTable<string[], IReadOnlyList<ModelOffer>> Parsed = [];

    /// <summary>Los datos que trae la app.</summary>
    public static string[] Lines => Own.Value;

    public static IReadOnlyList<ModelOffer> Of(CatalogData? data) =>
        Parsed.GetValue(data is { Models.Length: > 0 } ? data.Models : Lines, lines => [.. lines.Select(Offer).OfType<ModelOffer>()]);

    private static ModelOffer? Offer(string line) =>
        line.Split('|') is [var model, var version, var type, var regions] ? new(model, version, type, regions.Split(',')) : null;

    /// <summary>«gpt-5.1 2025-11-13» en modelo y versión. Nulo si no parece un modelo.</summary>
    public static (string Model, string? Version)? Split(string? text) =>
        ModelText().Match(text?.Trim() ?? "") is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : null) : null;

    /// <summary>Lee las tablas de disponibilidad de una página de Microsoft Learn en Markdown.</summary>
    /// <exception cref="InvalidDataException">Una tabla no tiene la forma esperada.</exception>
    public static string[] Read(string markdown)
    {
        var found = new Dictionary<(string Model, string Version, string Type), SortedSet<string>>();
        string? type = null;
        var variant = false;
        string[]? header = null;
        foreach (var line in markdown.Split('\n').Select(l => l.Trim()))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("### ", StringComparison.Ordinal))
                (type, variant) = (Sections.GetValueOrDefault(line.TrimStart('#').Trim()), false);
            // «Flex processing» y otras variantes no son el despliegue normal.
            else if (line.StartsWith("#### ", StringComparison.Ordinal))
                variant = !line.StartsWith("#### Availability for", StringComparison.Ordinal);
            if (line.Length == 0 || line[0] != '|')
            {
                header = null;
                continue;
            }
            if (type is null || variant)
                continue;
            var cells = line.Trim('|').Split('|').Select(c => c.Trim().Trim('*')).ToArray();
            if (header is null)
            {
                if (cells is not ["Model", "Version", _, ..] || !cells.Skip(2).All(c => RegionCode().IsMatch(c)))
                    throw new InvalidDataException("Tabla de modelos no prevista.");
                header = cells;
                continue;
            }
            if (cells.All(c => c.Trim('-', ':').Length == 0))
                continue;
            if (cells.Length != header.Length || Split($"{cells[0]} {cells[1]}") is not { Version: not null })
                throw new InvalidDataException("Fila de modelos no prevista.");
            var key = (cells[0], cells[1], type);
            for (var i = 2; i < cells.Length; i++)
                if (cells[i].StartsWith('✅'))
                    (found.TryGetValue(key, out var set) ? set : found[key] = new(StringComparer.Ordinal)).Add(header[i]);
        }
        return [.. found.Select(f => $"{f.Key.Model}|{f.Key.Version}|{f.Key.Type}|{string.Join(',', f.Value)}").Order(StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"\A([A-Za-z][\w.-]{0,80})(?:[\s:@,]+(\d[\w.-]{0,30}))?\z")]
    private static partial Regex ModelText();

    [GeneratedRegex(@"\A[a-z][a-z0-9]{2,30}\z")]
    private static partial Regex RegionCode();
}
