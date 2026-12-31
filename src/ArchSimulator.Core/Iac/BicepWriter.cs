using System.Globalization;
using System.Text;

namespace ArchSimulator.Core.Iac;

/// <summary>Un módulo por resource group y otro para sus relaciones. Si los grupos se necesitan mutuamente, se parte también por etapas.</summary>
internal static class BicepWriter
{
    private const string Header = "// Generado por ArchSimulator. Revisa PENDIENTE.md antes de desplegar.\n\n";

    private sealed record Module(string Symbol, string Path, Group? Group, Sub Sub, List<Resource> Items);

    public static List<IacFile> Write(IacContext c)
    {
        var modules = Partition(c, r => r.Relation ? "_relaciones" : "") ?? Partition(c, ByDepth(c))!;
        var files = new List<IacFile>();
        var main = new StringBuilder(Header);
        main.Append(c.Options.SingleGroup ? "targetScope = 'resourceGroup'\n\n" : "targetScope = 'subscription'\n\n");
        Params(main, c.UsedParams(), c);

        var body = new StringBuilder();
        var groupModules = new Dictionary<Sub, string>();
        if (!c.Options.SingleGroup)
            foreach (var set in c.Groups.GroupBy(g => g.Sub))
            {
                var symbol = $"m_{set.Key.Symbol}_grupos";
                body.Clear().Append(Header).Append("targetScope = 'subscription'\n\n");
                var ps = Names(set.SelectMany(g => V.Walk(g.Location))).ToList();
                Params(body, ps.Select(c.ParamInfo), c);
                foreach (var g in set)
                    Resource(
                        body,
                        c,
                        g.Symbol,
                        "Microsoft.Resources/resourceGroups@2024-03-01",
                        V.O(("name", g.Name), ("location", g.Location), ("tags", g.Tags)),
                        []
                    );
                files.Add(new($"modulos/{symbol[2..]}.bicep", body.ToString()));
                Call(main, c, symbol, $"modulos/{symbol[2..]}.bicep", null, set.Key, ps, []);
                groupModules[set.Key] = symbol;
            }

        var home = modules.SelectMany(m => m.Items.Select(r => (r.Symbol, m))).ToDictionary(x => x.Symbol, x => x.m);
        foreach (var m in modules)
        {
            var refs = Closure(c, m);
            body.Clear().Append(Header);
            if (m.Group is null)
                body.Append("targetScope = 'subscription'\n\n");
            var outside = refs.Where(s => home[s] != m).ToList();
            var ps = Names(m.Items.SelectMany(Exprs)).Concat(Names(outside.SelectMany(s => V.Walk(c.Find(s).Name)))).ToHashSet();
            foreach (var r in outside.Select(c.Find).Where(r => r.Parent is null && r.Group != m.Group && r.Sub != m.Sub))
                ps.Add(Subscription(c, r.Sub));
            Params(body, ps.Select(c.ParamInfo), c);
            foreach (var r in outside.Select(c.Find))
            {
                body.Append(CultureInfo.InvariantCulture, $"resource {r.Symbol} '{r.Type}' existing = {{\n");
                if (r.Parent is not null)
                    body.Append(CultureInfo.InvariantCulture, $"  parent: {r.Parent}\n");
                body.Append(CultureInfo.InvariantCulture, $"  name: {Text(c, r.Name, 1)}\n");
                if (r.Parent is null && r.Group is { } g && g != m.Group)
                    body.Append(CultureInfo.InvariantCulture, $"  scope: resourceGroup({(r.Sub != m.Sub ? r.Sub.IdParam + ", " : "")}{c.Quote(g.Name)})\n");
                body.Append("}\n\n");
            }
            foreach (var r in m.Items)
            {
                var o = new Obj();
                if (r.Parent is not null)
                    o.Add("parent", IacContext.Raw(r.Parent));
                if (r.Scope is not null)
                    o.Add("scope", IacContext.Raw(r.Scope));
                if (r.Name is not null)
                    o.Add("name", r.Name);
                o.AddRange(r.Body);
                Resource(body, c, r.Symbol, r.Type, o, [.. r.DependsOn.Where(d => home[d] == m)]);
            }
            files.Add(new($"modulos/{m.Path}.bicep", body.ToString()));
            var after = Dependencies(c, m, home).Select(x => x.Symbol).Order(StringComparer.Ordinal).ToList();
            if (m.Group is { } own && groupModules.TryGetValue(own.Sub, out var gm))
                after.Insert(0, gm);
            Call(main, c, m.Symbol, $"modulos/{m.Path}.bicep", m.Group, m.Sub, ps, after);
        }
        files.Insert(0, new("main.bicep", main.ToString().TrimEnd('\n') + "\n"));
        // Los nombres de zona y las reglas del diagrama llevan dominios de Azure: ahí son datos, no direcciones escritas a mano.
        files.Add(
            new(
                "bicepconfig.json",
                "{\n  \"analyzers\": {\n    \"core\": {\n      \"rules\": {\n        \"no-hardcoded-env-urls\": {\n          \"level\": \"off\"\n        }\n      }\n    }\n  }\n}\n"
            )
        );
        if (!c.Options.SingleGroup)
            files.Insert(1, new("main.bicepparam", ParamFile(c)));
        return files;
    }

    private static IEnumerable<Expr> Exprs(Resource r) => V.Walk(r.Name).Concat(V.Walk(r.Body));

    private static IEnumerable<string> Names(IEnumerable<Expr> e) => e.SelectMany(x => x.Params).Distinct();

    private static IEnumerable<string> Direct(Resource r) =>
        Exprs(r).SelectMany(e => e.Refs).Concat(r.DependsOn).Append(r.Parent!).Append(r.Scope!).Where(s => s is not null);

    /// <summary>Símbolos que el módulo menciona, con los padres de los que vienen de fuera.</summary>
    private static List<string> Closure(IacContext c, Module m)
    {
        var own = m.Items.Select(r => r.Symbol).ToHashSet();
        var used = m.Items.SelectMany(r => Exprs(r).SelectMany(e => e.Refs).Append(r.Parent!).Append(r.Scope!)).Where(s => s is not null).ToList();
        var all = new List<string>();
        for (var i = 0; i < used.Count; i++)
            if (!all.Contains(used[i]))
            {
                all.Add(used[i]);
                if (!own.Contains(used[i]) && c.Find(used[i]).Parent is { } p)
                    used.Add(p);
            }
        return all;
    }

    private static List<Module> Dependencies(IacContext c, Module m, Dictionary<string, Module> home) =>
        [.. m.Items.SelectMany(Direct).Select(s => home[s]).Where(x => x != m).Distinct()];

    /// <summary>Etapas según lo lejos que está cada recurso de los que no dependen de nada: así nunca hay ciclos.</summary>
    private static Func<Resource, string> ByDepth(IacContext c)
    {
        var known = new Dictionary<string, int>();
        int Depth(string s) =>
            known.TryGetValue(s, out var d) ? d : known[s] = Direct(c.Find(s)).Where(x => x != s).Select(x => Depth(x) + 1).DefaultIfEmpty(0).Max();
        return r => $"_etapa_{Depth(r.Symbol) + 1}";
    }

    /// <summary>Nulo si algún par de módulos se necesita mutuamente.</summary>
    private static List<Module>? Partition(IacContext c, Func<Resource, string> tail)
    {
        var modules = c
            .Resources.GroupBy(r => (r.Group, r.Sub, Tail: r.Group is null ? "" : tail(r)))
            .Select(g =>
            {
                var symbol = (g.Key.Group?.Symbol ?? $"{g.Key.Sub.Symbol}_gobierno") + g.Key.Tail;
                return new Module($"m_{symbol}", symbol, g.Key.Group, g.Key.Sub, [.. g]);
            })
            .ToList();
        var home = modules.SelectMany(m => m.Items.Select(r => (r.Symbol, m))).ToDictionary(x => x.Symbol, x => x.m);
        var pending = modules.ToDictionary(m => m, m => Dependencies(c, m, home));
        var sorted = new List<Module>();
        while (pending.Count > 0)
        {
            var ready = pending.Where(p => p.Value.All(sorted.Contains)).Select(p => p.Key).ToList();
            if (ready.Count == 0)
                return null;
            foreach (var r in ready)
            {
                sorted.Add(r);
                pending.Remove(r);
            }
        }
        return sorted;
    }

    private static string Subscription(IacContext c, Sub s) => c.SubscriptionParam(s);

    private static void Call(StringBuilder b, IacContext c, string symbol, string path, Group? group, Sub sub, IEnumerable<string> ps, List<string> after)
    {
        var id = sub.Primary ? null : c.SubscriptionParam(sub);
        b.Append(CultureInfo.InvariantCulture, $"module {symbol} '{path}' = {{\n  name: '{(symbol.Length > 60 ? symbol[..60] : symbol)}'\n");
        if (group is not null && !c.Options.SingleGroup)
            b.Append(CultureInfo.InvariantCulture, $"  scope: resourceGroup({(id is null ? "" : id + ", ")}{c.Quote(group.Name)})\n");
        else if (group is null && id is not null)
            b.Append(CultureInfo.InvariantCulture, $"  scope: subscription({id})\n");
        var list = ps.Order(StringComparer.Ordinal).ToList();
        if (list.Count > 0)
        {
            b.Append("  params: {\n");
            foreach (var p in list)
                b.Append(CultureInfo.InvariantCulture, $"    {p}: {(c.Subs.Any(s => s.Primary && s.IdParam == p) ? "subscription().subscriptionId" : p)}\n");
            b.Append("  }\n");
        }
        if (after.Count > 0)
        {
            b.Append("  dependsOn: [\n");
            foreach (var a in after)
                b.Append(CultureInfo.InvariantCulture, $"    {a}\n");
            b.Append("  ]\n");
        }
        b.Append("}\n\n");
    }

    private static void Params(StringBuilder b, IEnumerable<IacParam> ps, IacContext c)
    {
        foreach (var p in ps.OrderBy(p => !p.Required).ThenBy(p => p.Name, StringComparer.Ordinal))
        {
            b.Append(CultureInfo.InvariantCulture, $"@description({c.Quote(p.Description)})\n");
            if (p.Secure)
                b.Append("@secure()\n");
            if (p.Name == "sufijo")
                b.Append("@maxLength(4)\n");
            if (p.Allowed.Length > 0)
                b.Append(CultureInfo.InvariantCulture, $"@allowed([\n{string.Concat(p.Allowed.Select(a => $"  {c.Quote(a)}\n"))}])\n");
            b.Append(
                CultureInfo.InvariantCulture,
                $"param {p.Name} {(p.Number ? "int" : "string")}{(p.Default is { } d ? " = " + (p.Number ? d : c.Quote(d)) : "")}\n\n"
            );
        }
    }

    private static string ParamFile(IacContext c)
    {
        var b = new StringBuilder(
            "// Quita las barras de cada línea y escribe el valor. Hasta entonces, el archivo da error a propósito.\nusing 'main.bicep'\n"
        );
        foreach (var p in c.UsedParams())
        {
            b.Append(CultureInfo.InvariantCulture, $"\n// {OneLine(p.Description)}\n");
            if (p.Allowed.Length > 0)
                b.Append(CultureInfo.InvariantCulture, $"// Valores: {string.Join(", ", p.Allowed)}\n");
            if (p.Secure)
                b.Append(
                    CultureInfo.InvariantCulture,
                    $"// Secreto: se lee de una variable de entorno para no guardarlo aquí.\nparam {p.Name} = readEnvironmentVariable('{p.Name.ToUpperInvariant()}')\n"
                );
            else if (p.Default is { } d)
                b.Append(CultureInfo.InvariantCulture, $"param {p.Name} = {(p.Number ? d : c.Quote(d))}\n");
            else
                b.Append(CultureInfo.InvariantCulture, $"// param {p.Name} = {(p.Number ? "0" : "''")}\n");
        }
        return b.ToString();
    }

    public static string OneLine(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void Resource(StringBuilder b, IacContext c, string symbol, string type, Obj body, string[] after)
    {
        if (after.Length > 0)
            body = [.. body, ("dependsOn", after.Select(IacContext.Raw).ToArray())];
        b.Append(CultureInfo.InvariantCulture, $"resource {symbol} '{type}' = {Text(c, body, 0)}\n\n");
    }

    private static string Text(IacContext c, object? v, int depth)
    {
        var pad = new string(' ', depth * 2 + 2);
        var end = new string(' ', depth * 2);
        switch (v)
        {
            case Expr e:
                return e.Code.Replace("\u0001", "", StringComparison.Ordinal).Replace("\u0002", "", StringComparison.Ordinal);
            case string s:
                return c.Quote(s);
            case bool b:
                return b ? "true" : "false";
            case int i:
                return i.ToString(CultureInfo.InvariantCulture);
            case long l:
                return l.ToString(CultureInfo.InvariantCulture);
            case Obj o:
                if (o.IsEmpty)
                    return "{}";
                return $"{{\n{string.Concat(o.Where(x => x.Value is not null).Select(x => $"{pad}{Key(c, x.Key)}: {Text(c, x.Value, depth + 1)}\n"))}{end}}}";
            case System.Collections.IEnumerable l:
                var items = l.Cast<object?>().ToList();
                return items.Count == 0 ? "[]" : $"[\n{string.Concat(items.Select(x => $"{pad}{Text(c, x, depth + 1)}\n"))}{end}]";
            default:
                throw new InvalidOperationException($"Valor sin forma en Bicep: {v?.GetType().Name}");
        }
    }

    private static string Key(IacContext c, object key) =>
        key is string s
            ? s.Length > 0 && !char.IsAsciiDigit(s[0]) && s.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_')
                ? s
                : c.Quote(s)
            : Text(c, key, 0);
}
