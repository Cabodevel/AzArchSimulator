using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Rules;

/// <summary>Un dato sin declarar que alguna regla necesita.</summary>
/// <param name="Element">Nodo o conexión, o <see cref="Guidance.Meta"/> si es de la arquitectura.</param>
/// <param name="Severity">La de la regla más grave que lo pide.</param>
public sealed record MissingData(string Element, PropDef Prop, Severity Severity);

/// <summary>Qué cambia entre dos evaluaciones del mismo diseño.</summary>
/// <param name="Closed">Gaps que desaparecen.</param>
/// <param name="Opened">Gaps que antes no estaban.</param>
public sealed record Impact(
    Verdict Before,
    Verdict After,
    IReadOnlyList<(Pillar Pillar, int Before, int After)> Scores,
    int Closed,
    IReadOnlyList<Finding> Opened
)
{
    public static Impact Between(Report before, Report after)
    {
        var (was, now) = (before.Gaps.Select(Key).ToHashSet(), after.Gaps.Select(Key).ToHashSet());
        return new(
            before.Verdict,
            after.Verdict,
            [
                .. after
                    .Scores.Where(s => before.Scores.TryGetValue(s.Key, out var b) && b != s.Value)
                    .OrderBy(s => s.Key)
                    .Select(s => (s.Key, before.Scores[s.Key], s.Value)),
            ],
            was.Count(k => !now.Contains(k)),
            [.. after.Gaps.Where(f => !was.Contains(Key(f)))]
        );
    }

    // Declarar un dato puede convertir una duda en un fallo: es el mismo gap.
    private static string Key(Finding f) => f.Rule.Id + "|" + string.Join('|', f.Check.Elements);
}

/// <summary>Ordena lo que ya han dicho las reglas para saber por dónde seguir. No decide nada por su cuenta.</summary>
public static class Guidance
{
    public const string Meta = "meta";

    private static readonly Dictionary<string, PropDef> MetaProps = new[]
    {
        new PropDef("primaryRegion", "Región principal", PropType.Text, null, "Ejemplo: spaincentral"),
        new PropDef("secondaryRegion", "Región secundaria", PropType.Text),
        new PropDef("criticality", "Criticidad", PropType.Enum, ["low", "medium", "high", "missionCritical"])
        {
            Names = ["Baja", "Media", "Alta", "Misión crítica"],
        },
        new PropDef("dataClassification", "Clasificación de los datos", PropType.Enum, ["public", "internal", "confidential", "restricted"])
        {
            Names = ["Pública", "Interna", "Confidencial", "Restringida"],
        },
        new PropDef("rtoHours", "RTO (horas)", PropType.Int, null, "Horas enteras. Los decimales, en «Propiedades»."),
        new PropDef("rpoHours", "RPO (horas)", PropType.Int, null, "Horas enteras. Los decimales, en «Propiedades»."),
        new PropDef("targetSlo", "Objetivo de disponibilidad (%)", PropType.Text, null, "Ejemplo: 99.9"),
    }.ToDictionary(p => p.Key);

    /// <summary>Los grupos de gaps que más acercan a «Apta». Vacío si nada grave lo impide.</summary>
    public static List<IGrouping<(IRule Rule, RuleStatus Status), Finding>> Next(Report r, int count = 3)
    {
        var groups = r.Gaps.Where(f => f.Rule.Severity >= Severity.High).GroupBy(f => (f.Rule, f.Check.Status)).ToList();
        var broken = groups.Any(g => IsTrace(g.Key.Rule) && g.Key.Status == RuleStatus.Fail);
        return
        [
            .. groups
                .OrderByDescending(g => g.Key.Rule.Severity == Severity.Critical || broken && IsCause(g.Key))
                .ThenBy(g => g.Key.Status == RuleStatus.Unknown)
                .ThenBy(g => IsTrace(g.Key.Rule))
                .ThenBy(g => Fixes(g).Count == 0)
                .ThenBy(g => g.Key.Rule.Id, StringComparer.Ordinal)
                .Take(count),
        ];
    }

    // Una traza que falla suele ser la consecuencia de un fallo de red, que dice mejor qué cambiar.
    private static bool IsTrace(IRule r) => r.Id.StartsWith("TRC-", StringComparison.Ordinal) || r.Id.StartsWith("REQ-", StringComparison.Ordinal);

    private static bool IsCause((IRule Rule, RuleStatus Status) g) => g.Status == RuleStatus.Fail && g.Rule.Id.StartsWith("NET-", StringComparison.Ordinal);

    /// <summary>
    /// Arreglos que se pueden aplicar juntos. Solo de fallos: declarar que un dato cumple afirma un hecho, y eso lo decide una persona.
    /// </summary>
    public static List<PropFix> Fixes(IEnumerable<Finding> gaps) =>
        [
            .. gaps.Where(f => f.Open && f.Check.Status == RuleStatus.Fail)
                .OrderByDescending(f => f.Rule.Severity)
                .Select(f => f.Check.Fix)
                .OfType<PropFix>()
                .DistinctBy(f => (f.ElementId, f.Key)),
        ];

    /// <summary>Datos sin declarar que se pueden rellenar en un formulario, de más a menos grave.</summary>
    public static List<MissingData> Missing(Architecture a, Report r) =>
        [
            .. r
                .Gaps.Where(f => f.Check.Status == RuleStatus.Unknown)
                .SelectMany(f => Resolve(a, f.Check).Select(m => new MissingData(m.Element, m.Prop, f.Rule.Severity)))
                .DistinctBy(m => (m.Element, m.Prop.Key)),
        ];

    /// <summary>El campo del catálogo de una propiedad, o nulo si no existe.</summary>
    public static PropDef? Field(Architecture a, string element, string key) =>
        element == Meta ? MetaProps.GetValueOrDefault(key)
        : a.Find(element) is { } n ? ServiceCatalog.Find(n.Service)?.Prop(key)
        : a.Links.FirstOrDefault(l => l.Id == element) is { } link ? ServiceCatalog.Links[link.Kind].Props.FirstOrDefault(p => p.Key == key)
        : null;

    public static string? Value(Architecture a, string element, string key) =>
        element == Meta
            ? key switch
            {
                "primaryRegion" => a.Meta.PrimaryRegion,
                "secondaryRegion" => a.Meta.SecondaryRegion,
                "criticality" => a.Meta.Criticality,
                "dataClassification" => a.Meta.DataClassification,
                "rtoHours" => a.Meta.RtoHours?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "rpoHours" => a.Meta.RpoHours?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "targetSlo" => a.Meta.TargetSlo?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            }
            : a.Find(element)?.Get(key) ?? a.Links.FirstOrDefault(l => l.Id == element)?.Get(key);

    public static void ClearMeta(ArchMetadata m, string key)
    {
        switch (key)
        {
            case "primaryRegion":
                m.PrimaryRegion = null;
                break;
            case "secondaryRegion":
                m.SecondaryRegion = null;
                break;
            case "criticality":
                m.Criticality = null;
                break;
            case "dataClassification":
                m.DataClassification = null;
                break;
            case "rtoHours":
                m.RtoHours = null;
                break;
            case "rpoHours":
                m.RpoHours = null;
                break;
            case "targetSlo":
                m.TargetSlo = null;
                break;
        }
    }

    internal static IEnumerable<(string Element, PropDef Prop)> Resolve(Architecture a, Check c)
    {
        if (c.Missing is not { } missing)
            return [];
        string[] meta = missing switch
        {
            "meta.region" => ["primaryRegion"],
            "meta.criticality" => ["criticality", "dataClassification"],
            "meta.rto" => ["rtoHours", "rpoHours"],
            _ => [],
        };
        if (meta.Length > 0)
            return meta.Where(k => Value(a, Meta, k) is null).Select(k => (Meta, MetaProps[k]));
        // Sin región propia ni heredada, falta la de la arquitectura: con ella se resuelven todas.
        if ((missing == "region" || missing.EndsWith(".region", StringComparison.Ordinal)) && a.Meta.PrimaryRegion is null)
            return [(Meta, MetaProps["primaryRegion"])];
        // "elemento.propiedad", o solo la propiedad del primer elemento de la comprobación.
        var dot = missing.LastIndexOf('.');
        var (element, key) = dot > 0 ? (missing[..dot], missing[(dot + 1)..]) : (c.Elements.FirstOrDefault() ?? "", missing);
        return Field(a, element, key) is { } p ? [(element, p)] : [];
    }
}
