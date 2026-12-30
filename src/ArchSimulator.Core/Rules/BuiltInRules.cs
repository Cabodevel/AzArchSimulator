using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;
using ArchSimulator.Core.Trace;
using static ArchSimulator.Core.Rules.Pillar;
using static ArchSimulator.Core.Rules.Severity;

namespace ArchSimulator.Core.Rules;

public static partial class BuiltInRules
{
    private const string L = "https://learn.microsoft.com/azure/";
    public static IReadOnlyList<IRule> All { get; } = [.. Network(), .. Security(), .. Containers(), .. Reliability(), .. Platform(), .. Ai()];

    // ---- constructores de resultados
    private static Check Ok(params Node[] n) => new(RuleStatus.Pass, Ids(n), "");

    private static Check Bad(string m, params Node[] n) => new(RuleStatus.Fail, Ids(n), m);

    private static Check Dunno(string m, string? prop, params Node[] n) => new(RuleStatus.Unknown, Ids(n), m, null, prop);

    private static string[] Ids(Node[] n) => n.Select(x => x.Id).ToArray();

    private static Check When(bool ok, string bad, params Node[] n) => ok ? Ok(n) : Bad(bad, n);

    private static Rule Requirement(string id, string title, RequirementKind kind, Pillar pillar, string remediation, string url) =>
        new(id, title, Severity.Critical, pillar, "network", remediation, L + url, ix =>
        {
            var engine = new TraceEngine(ix);
            // El requisito va primero: una excepción vale para él, no para todos los del mismo origen.
            return ix
                .Arch.Requirements.Where(r => r.Kind == kind)
                .Select(r => (r, c: engine.Check(r)))
                .Select(x => new Check(x.c.Status, [x.r.Id, x.r.From, x.r.To], x.c.Message, null, x.c.Missing));
        });

    /// <summary>Comprueba una propiedad: ausente es desconocido.</summary>
    private static Check Prop(ArchIndex ix, Node n, string key, Func<string, bool> ok, string bad, string? fix = null)
    {
        var v = n.Get(key);
        var label = ix.Def(n)?.Prop(key)?.Label ?? key;
        var f = fix is null ? null : new PropFix(n.Id, key, fix);
        return v is null ? new(RuleStatus.Unknown, [n.Id], $"{n.Name}: no se ha declarado «{label}».", f, key)
            : ok(v) ? Ok(n)
            : new(RuleStatus.Fail, [n.Id], $"{n.Name}: {bad}", f);
    }

    private static IEnumerable<Check> Each(ArchIndex ix, string key, Func<string, bool> ok, string bad, string? fix, params string[] services) =>
        (services.Length > 0 ? ix.Of(services) : ix.Arch.Nodes.Where(n => ix.Def(n)?.Prop(key) is not null))
            .Where(n => ix.Applies(n, key))
            .Select(n => Prop(ix, n, key, ok, bad, fix));

    private static bool True(string v) => v == "true";

    private static Func<string, bool> AtLeast(int min) => v => int.TryParse(v, out var i) && i >= min;

    private static Func<string, bool> In(params string[] o) => v => o.Contains(v, StringComparer.OrdinalIgnoreCase);

    private static bool Sensitive(ArchIndex ix) => ix.Arch.Meta.DataClassification is "confidential" or "restricted";

    private static bool Critical(ArchIndex ix) => ix.Arch.Meta.Criticality is "high" or "missionCritical";

    private static bool HasWorkload(ArchIndex ix) => Evaluator.Workload(ix).Any();

    private static bool HasAi(ArchIndex ix) => ix.Of("foundryModel", "agentService", "foundryAccount").Any();

    private static readonly string[] Compute = ["vm", "vmss", "aks", "appService", "functionApp", "containerApps", "containerInstance"];

    private static bool Encrypts(string v) => v is "1.2" or "1.3";
}
