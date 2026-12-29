using System.Text.RegularExpressions;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using YamlDotNet.RepresentationModel;

namespace ArchSimulator.Core.Rules;

/// <summary>Marcos regulatorios asociados al tema de cada regla.</summary>
public static class Frameworks
{
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string[]>> All { get; } = Load();

    public static string Controls(IRule r) =>
        string.Join("; ", All.Where(f => f.Value.ContainsKey(r.Theme)).Select(f => $"{f.Key}: {string.Join(", ", f.Value[r.Theme])}"));

    public static string Example() => Resource("ejemplo-reglas-propias.yaml");

    private static string Resource(string name)
    {
        using var s = typeof(Frameworks).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Falta el recurso {name}.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string[]>> Load()
    {
        var y = new YamlStream();
        using var reader = new StringReader(Resource("frameworks.yaml"));
        y.Load(reader);
        var root = (YamlMappingNode)((YamlMappingNode)y.Documents[0].RootNode)["marcos"];
        return root.ToDictionary(
            f => f.Key.ToString(),
            f =>
                (IReadOnlyDictionary<string, string[]>)
                    ((YamlMappingNode)f.Value).ToDictionary(t => t.Key.ToString(), t => ((YamlSequenceNode)t.Value).Select(c => c.ToString()).ToArray())
        );
    }
}

/// <summary>Reglas propias declarativas. Se leen como datos: no hay código ni tipos arbitrarios.</summary>
public static class CustomRules
{
    private static readonly HashSet<string> RuleKeys = ["id", "titulo", "severidad", "servicios", "exige", "prohibido", "remediacion", "tema"];
    private static readonly HashSet<string> NeedKeys = ["region", "nombre", "propiedad", "conexion"];

    public static (List<IRule> Rules, List<string> Errors) Parse(string? yaml)
    {
        var rules = new List<IRule>();
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(yaml))
            return (rules, errors);
        if (yaml.Length > 200_000)
            return (rules, ["El archivo de reglas es demasiado grande."]);
        YamlNode root;
        try
        {
            var y = new YamlStream();
            using var reader = new StringReader(yaml);
            y.Load(reader);
            if (y.Documents.Count == 0)
                return (rules, errors);
            root = y.Documents[0].RootNode;
        }
        catch (Exception e) when (e is YamlDotNet.Core.YamlException or ArgumentException)
        {
            return (rules, [$"YAML no válido: {e.Message}"]);
        }

        if (Get(root, "reglas") is not YamlSequenceNode list)
            return (rules, ["Falta la lista «reglas»."]);
        var ids = BuiltInRules.All.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (n, i) in list.Select((n, i) => (n, i + 1)))
        {
            try
            {
                var r = Build(n);
                if (!ids.Add(r.Id))
                    throw new FormatException($"el id {r.Id} ya existe");
                rules.Add(r);
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                errors.Add($"Regla {i}: {e.Message}.");
            }
        }
        return (rules, errors);
    }

    private static Rule Build(YamlNode n)
    {
        if (n is not YamlMappingNode map)
            throw new FormatException("debe ser un bloque con id, titulo y servicios");
        foreach (var k in map.Children.Keys)
            if (!RuleKeys.Contains(k.ToString()))
                throw new FormatException($"clave desconocida «{k}»");
        var id = Text(n, "id") ?? throw new FormatException("falta «id»");
        var title = Text(n, "titulo") ?? throw new FormatException("falta «titulo»");
        var sev = Text(n, "severidad") switch
        {
            "baja" => Severity.Low,
            null or "media" => Severity.Medium,
            "alta" => Severity.High,
            "critica" or "crítica" => Severity.Critical,
            var s => throw new FormatException($"severidad «{s}» no válida"),
        };
        var services = List(n, "servicios") ?? throw new FormatException("falta «servicios»");
        foreach (var s in services)
            if (s != "*" && ServiceCatalog.Find(s) is null)
                throw new FormatException($"el servicio «{s}» no existe");
        var checks = new List<Func<ArchIndex, Node, Check>>();
        if (Text(n, "prohibido") == "true")
            checks.Add((_, x) => new(RuleStatus.Fail, [x.Id], $"{x.Name}: {ServiceCatalog.Find(x.Service)?.Name} no está permitido."));
        if (Get(n, "exige") is YamlMappingNode need)
        {
            foreach (var k in need.Children.Keys)
                if (!NeedKeys.Contains(k.ToString()))
                    throw new FormatException($"condición desconocida «{k}»");
            if (List(need, "region") is { } regions)
                checks.Add(
                    (ix, x) =>
                        ix.Region(x) is not { } r
                            ? new(RuleStatus.Unknown, [x.Id], $"{x.Name}: región sin declarar.", null, "region")
                            : new(regions.Contains(r, StringComparer.OrdinalIgnoreCase) ? RuleStatus.Pass : RuleStatus.Fail, [x.Id], $"{x.Name} está en {r}.")
                );
            if (Text(need, "nombre") is { } pattern)
            {
                // NonBacktracking: un patrón no puede bloquear la aplicación.
                Regex re;
                try
                {
                    re = new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
                }
                catch (NotSupportedException)
                {
                    throw new FormatException("el patrón de «nombre» usa retrocesos o búsquedas alrededor, que no se admiten");
                }
                checks.Add((_, x) => new(re.IsMatch(x.Name) ? RuleStatus.Pass : RuleStatus.Fail, [x.Id], $"{x.Name} no cumple el patrón {pattern}."));
            }
            if (Get(need, "propiedad") is { } p)
            {
                var key = Text(p, "clave") ?? throw new FormatException("«propiedad» necesita «clave»");
                var yes = List(p, "en");
                var no = List(p, "no_en");
                if (yes is null == no is null)
                    throw new FormatException("«propiedad» necesita «en» o «no_en», solo uno");
                if (services.All(s => s != "*" && ServiceCatalog.Get(s).Prop(key) is null))
                    throw new FormatException($"ningún servicio indicado tiene la propiedad «{key}»");
                checks.Add(
                    (ix, x) =>
                        ix.Def(x)?.Prop(key) is null ? new(RuleStatus.Pass, [x.Id], "")
                        : x.Get(key) is not { } v ? new(RuleStatus.Unknown, [x.Id], $"{x.Name}: «{key}» sin declarar.", null, key)
                        : new(
                            (yes?.Contains(v, StringComparer.OrdinalIgnoreCase) ?? !no!.Contains(v, StringComparer.OrdinalIgnoreCase))
                                ? RuleStatus.Pass
                                : RuleStatus.Fail,
                            [x.Id],
                            $"{x.Name}: «{key}» es {v}."
                        )
                );
            }
            if (Get(need, "conexion") is { } c)
            {
                if (!Enum.TryParse<LinkKind>(Text(c, "tipo"), true, out var kind))
                    throw new FormatException($"tipo de conexión no válido; usa {string.Join(", ", Enum.GetNames<LinkKind>())}");
                var with = List(c, "con") ?? [];
                checks.Add(
                    (ix, x) =>
                        new(
                            ix.Linked(x, kind, [.. with]).Any() ? RuleStatus.Pass : RuleStatus.Fail,
                            [x.Id],
                            $"{x.Name} no tiene la conexión obligatoria {(with.Count > 0 ? "con " + string.Join(" o ", with) : kind.ToString())}."
                        )
                );
            }
        }
        if (checks.Count == 0)
            throw new FormatException("indica «exige» o «prohibido: true»");
        var any = services.Contains("*");
        return new Rule(id, title, sev, Pillar.Operacion, Text(n, "tema") ?? "governance", Text(n, "remediacion") ?? "Consulta la norma interna.", "", ix =>
            (any ? ix.Arch.Nodes.Where(x => ix.Def(x) is { Placement: Placement.Injected or Placement.Paas }) : ix.Of([.. services])).SelectMany(x =>
                checks.Select(f => f(ix, x))
            )
        );
    }

    private static YamlNode? Get(YamlNode n, string key) => n is YamlMappingNode m && m.Children.TryGetValue(new YamlScalarNode(key), out var v) ? v : null;

    private static string? Text(YamlNode n, string key) => Get(n, key) is YamlScalarNode { Value: { Length: > 0 } v } ? v : null;

    private static List<string>? List(YamlNode n, string key) =>
        Get(n, key) switch
        {
            YamlSequenceNode s => s.Select(x => x.ToString()).ToList(),
            YamlScalarNode { Value: { Length: > 0 } v } => [v],
            _ => null,
        };
}
