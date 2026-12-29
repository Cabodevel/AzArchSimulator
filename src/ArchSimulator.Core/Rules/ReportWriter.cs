using System.Globalization;
using System.Net;
using System.Text;
using ArchSimulator.Core.Model;

namespace ArchSimulator.Core.Rules;

public static class ReportWriter
{
    public static string Label(Verdict v) =>
        v switch
        {
            Verdict.NoApta => "No apta",
            Verdict.Incompleta => "Incompleta",
            Verdict.ConGaps => "Con gaps",
            Verdict.Apta => "Apta",
            _ => "Sin contenido",
        };

    public static string Label(Severity s) =>
        s switch
        {
            Severity.Critical => "Crítica",
            Severity.High => "Alta",
            Severity.Medium => "Media",
            _ => "Baja",
        };

    public static string Label(RuleStatus s) =>
        s switch
        {
            RuleStatus.Fail => "Falla",
            RuleStatus.Unknown => "Sin declarar",
            _ => "Cumple",
        };

    public static string Label(Pillar p) =>
        p switch
        {
            Pillar.Operacion => "Operación",
            _ => p.ToString(),
        };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public const string Disclaimer = "Evalúa el diseño declarado, no un despliegue real. No sustituye una revisión de arquitectura ni una auditoría.";

    public static string Markdown(Architecture a, Report r, DateOnly date, Func<IRule, string>? controls = null)
    {
        var s = new StringBuilder();
        s.AppendLine(Inv, $"# {Md(a.Name)}")
            .AppendLine()
            .AppendLine(Inv, $"Fecha: {date:yyyy-MM-dd}  ")
            .AppendLine(Inv, $"Veredicto: **{Label(r.Verdict)}**")
            .AppendLine()
            .AppendLine(Inv, $"> {Disclaimer}")
            .AppendLine();
        s.AppendLine("| Pilar | Puntuación |").AppendLine("|---|---|");
        foreach (var (p, v) in r.Scores.OrderBy(x => x.Key))
            s.AppendLine(Inv, $"| {Label(p)} | {v} |");
        s.AppendLine().AppendLine(Inv, $"## Gaps ({r.Gaps.Count()})").AppendLine();
        foreach (var g in r.Gaps.GroupBy(f => f.Rule))
        {
            s.AppendLine(Inv, $"### {g.Key.Id} {g.Key.Title}")
                .AppendLine()
                .AppendLine(Inv, $"Severidad {Label(g.Key.Severity).ToLowerInvariant()}, {Label(g.Key.Pillar).ToLowerInvariant()}")
                .AppendLine();
            foreach (var f in g)
                s.AppendLine(Inv, $"- {Label(f.Check.Status)}: {Md(f.Check.Message)}");
            s.AppendLine().AppendLine(Inv, $"Qué hacer: {g.Key.Remediation} [Documentación]({g.Key.Url})");
            if (controls?.Invoke(g.Key) is { Length: > 0 } c)
                s.AppendLine().AppendLine(Inv, $"Controles: {c}");
            s.AppendLine();
        }
        var ex = r.Findings.Where(f => f.Exemption is not null).ToList();
        if (ex.Count > 0)
        {
            s.AppendLine("## Excepciones aceptadas").AppendLine();
            foreach (var f in ex)
                s.AppendLine(
                    Inv,
                    $"- {f.Rule.Id} {Md(f.Check.Message)} Motivo: {Md(f.Exemption!.Justification)} Responsable: {Md(f.Exemption.Owner)}. Caduca: {f.Exemption.Expires:yyyy-MM-dd}."
                );
            s.AppendLine();
        }
        s.AppendLine(Inv, $"Reglas que no aplican a este diseño: {string.Join(", ", r.NotApplicable.Select(x => x.Id))}.");
        return s.ToString();
    }

    public static string Html(Architecture a, Report r, DateOnly date, Func<IRule, string>? controls = null)
    {
        static string H(string? v) => WebUtility.HtmlEncode(v ?? "");
        var s = new StringBuilder();
        s.Append(
            Inv,
            $"<!doctype html><html lang=es><meta charset=utf-8><title>{H(a.Name)}</title><style>body{{font:15px/1.55 'Segoe UI',system-ui,sans-serif;color:#17313a;max-width:820px;margin:40px auto;padding:0 20px}}h1,h2,h3{{font-family:Bahnschrift,'Segoe UI',sans-serif;line-height:1.2}}h3{{margin:28px 0 4px}}table{{border-collapse:collapse}}td,th{{border-bottom:1px solid #c5d0d1;padding:6px 18px 6px 0;text-align:left}}.v{{font-size:22px}}small{{color:#4b636b}}section{{break-inside:avoid}}</style>"
        );
        s.Append(
            Inv,
            $"<h1>{H(a.Name)}</h1><p class=v>Veredicto: <strong>{Label(r.Verdict)}</strong></p><p>{date:yyyy-MM-dd}. {Disclaimer}</p><table><tr><th>Pilar<th>Puntuación"
        );
        foreach (var (p, v) in r.Scores.OrderBy(x => x.Key))
            s.Append(Inv, $"<tr><td>{Label(p)}<td>{v}");
        s.Append(Inv, $"</table><h2>Gaps ({r.Gaps.Count()})</h2>");
        foreach (var g in r.Gaps.GroupBy(f => f.Rule))
        {
            s.Append(
                Inv,
                $"<section><h3>{H(g.Key.Id)} {H(g.Key.Title)}</h3><small>Severidad {Label(g.Key.Severity).ToLowerInvariant()}, {Label(g.Key.Pillar).ToLowerInvariant()}</small><ul>"
            );
            foreach (var f in g)
                s.Append(Inv, $"<li>{Label(f.Check.Status)}: {H(f.Check.Message)}");
            s.Append(Inv, $"</ul><p>{H(g.Key.Remediation)} <a href=\"{H(g.Key.Url)}\">Documentación</a></p>");
            if (controls?.Invoke(g.Key) is { Length: > 0 } c)
                s.Append(Inv, $"<p><small>Controles: {H(c)}</small></p>");
            s.Append("</section>");
        }
        var ex = r.Findings.Where(f => f.Exemption is not null).ToList();
        if (ex.Count > 0)
        {
            s.Append("<h2>Excepciones aceptadas</h2><ul>");
            foreach (var f in ex)
                s.Append(
                    Inv,
                    $"<li>{H(f.Rule.Id)} {H(f.Check.Message)} Motivo: {H(f.Exemption!.Justification)} Responsable: {H(f.Exemption.Owner)}. Caduca: {f.Exemption.Expires:yyyy-MM-dd}."
                );
            s.Append("</ul>");
        }
        return s.Append("</html>").ToString();
    }

    private static string Md(string v) =>
        v.Replace("\\", "\\\\").Replace("*", "\\*").Replace("_", "\\_").Replace("<", "&lt;").Replace("|", "\\|").Replace("\n", " ");
}
