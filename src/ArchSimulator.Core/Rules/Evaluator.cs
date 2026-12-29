using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Rules;

public enum Verdict
{
    Vacia,
    NoApta,
    Incompleta,
    ConGaps,
    Apta,
}

public sealed record Finding(IRule Rule, Check Check, Exemption? Exemption)
{
    public bool Open => Check.Status != RuleStatus.Pass && Exemption is null;
}

public sealed class Report
{
    public required IReadOnlyList<Finding> Findings { get; init; }
    public required IReadOnlyList<IRule> NotApplicable { get; init; }
    public required Verdict Verdict { get; init; }

    /// <summary>0-100 por pilar, ponderado por severidad. Lo desconocido cuenta como no cumplido.</summary>
    public required IReadOnlyDictionary<Pillar, int> Scores { get; init; }
    public IEnumerable<Finding> Gaps =>
        Findings.Where(f => f.Open).OrderByDescending(f => f.Rule.Severity).ThenBy(f => f.Check.Status == RuleStatus.Unknown).ThenBy(f => f.Rule.Id);

    public int Count(RuleStatus s) => Findings.Count(f => f.Check.Status == s && f.Exemption is null);
}

public sealed class Evaluator(IEnumerable<IRule>? extra = null)
{
    private readonly IReadOnlyList<IRule> _rules = [.. BuiltInRules.All, .. extra ?? []];
    public IReadOnlyList<IRule> Rules => _rules;

    public Report Evaluate(Architecture arch, DateOnly today)
    {
        var ix = new ArchIndex(arch);
        var findings = new List<Finding>();
        var na = new List<IRule>();
        foreach (var rule in _rules)
        {
            var checks = rule.Evaluate(ix).ToList();
            if (checks.Count == 0)
                na.Add(rule);
            foreach (var c in checks)
                findings.Add(
                    new(
                        rule,
                        c,
                        c.Status == RuleStatus.Pass
                            ? null
                            : arch.Exemptions.FirstOrDefault(e =>
                                e.RuleId == rule.Id
                                && e.Expires >= today
                                && e.Justification.Trim().Length > 0
                                && e.Owner.Trim().Length > 0
                                && (e.ElementId is null || c.Elements.Contains(e.ElementId))
                            )
                    )
                );
        }

        var scores = findings
            .Where(f => f.Exemption is null)
            .GroupBy(f => f.Rule.Pillar)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    double total = g.Sum(f => Weight(f.Rule.Severity)),
                        ok = g.Where(f => f.Check.Status == RuleStatus.Pass).Sum(f => Weight(f.Rule.Severity));
                    // Un fallo crítico no se compensa con muchas reglas que cumplen.
                    var cap = g.Any(f => f.Rule.Severity == Severity.Critical && f.Check.Status == RuleStatus.Fail) ? 49 : 100;
                    return Math.Min(cap, (int)Math.Floor(100 * ok / total));
                }
            );
        var open = findings.Where(f => f.Open).ToList();
        var verdict =
            !Workload(ix).Any() ? Verdict.Vacia
            : open.Any(f => f.Rule.Severity == Severity.Critical && f.Check.Status == RuleStatus.Fail) ? Verdict.NoApta
            : open.Any(f => f.Rule.Severity == Severity.Critical) ? Verdict.Incompleta
            : open.Any(f => f.Rule.Severity == Severity.High) ? Verdict.ConGaps
            : Verdict.Apta;
        return new Report
        {
            Findings = findings,
            NotApplicable = na,
            Verdict = verdict,
            Scores = scores,
        };
    }

    internal static IEnumerable<Node> Workload(ArchIndex ix) =>
        ix.Arch.Nodes.Where(n => ix.Def(n) is { } d && (!d.IsContainer || n.Service == "foundryAccount") && d.Category != Catalog.Category.Externo);

    private static int Weight(Severity s) =>
        s switch
        {
            Severity.Critical => 10,
            Severity.High => 5,
            Severity.Medium => 2,
            _ => 1,
        };
}
