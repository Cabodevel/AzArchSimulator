using System.Globalization;
using System.Text;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Core.Iac;

/// <summary>Lo que hay que saber antes de desplegar.</summary>
internal static class PendingReport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Write(Architecture arch, IacFormat format, IReadOnlyList<IacParam> ps, IReadOnlyList<IacNote> notes, Report? report)
    {
        var s = new StringBuilder();
        s.Append(Inv, $"# Pendiente: {Md(arch.Name)}\n\n");
        s.Append("Este código sale del diagrama sin inventar lo que falta. Revísalo antes de desplegar: que compile no garantiza que Azure lo acepte.\n\n");

        var required = ps.Where(p => p.Required).ToList();
        s.Append(Inv, $"## Datos que debes dar ({required.Count})\n\n");
        s.Append(
            required.Count == 0
                ? "Ninguno.\n"
                : $"Escríbelos en `{(format == IacFormat.Bicep ? "main.bicepparam" : "terraform.tfvars")}`. Los secretos van en variables de entorno.\n\n"
        );
        foreach (var p in required)
            s.Append(
                Inv,
                $"- `{p.Name}`: {Md(p.Description)}{(p.Secure ? " Es un secreto." : "")}{(p.Allowed.Length > 0 ? $" Valores: {string.Join(", ", p.Allowed)}." : "")}\n"
            );

        Section(s, "Elementos que no se generan", notes, IacNoteKind.NotGenerated);
        Section(s, "Declarado en el diagrama y no generado", notes, IacNoteKind.Partial);
        Section(s, "Nombres y ubicaciones que cambian", notes, IacNoteKind.Changed);
        Section(s, "Sin declarar: se aplica el valor predeterminado de Azure", notes, IacNoteKind.Undeclared);

        if (report is not null)
        {
            var gaps = report.Gaps.ToList();
            s.Append(Inv, $"\n## Validación del diseño: {ReportWriter.Label(report.Verdict)}\n\n");
            s.Append(gaps.Count == 0 ? "Sin gaps con las reglas incluidas.\n" : "El código reproduce el diseño, también lo que falla:\n\n");
            foreach (var g in gaps.OrderByDescending(g => g.Rule.Severity))
                s.Append(Inv, $"- {g.Rule.Id}, {ReportWriter.Label(g.Rule.Severity).ToLowerInvariant()}: {Md(g.Check.Message)}\n");
        }

        s.Append("\n## Cómo probarlo\n\n");
        s.Append(
            format == IacFormat.Bicep
                ? "```\naz bicep build --file main.bicep\naz deployment sub what-if --location REGION --parameters main.bicepparam\n```\n\nSe despliega sobre la suscripción activa de `az`. `what-if` muestra los cambios y no crea nada.\n"
                : "```\nterraform init\nterraform validate\nterraform plan\n```\n\n`plan` muestra los cambios y no crea recursos, pero registra en la suscripción los proveedores que falten. El archivo de estado puede contener secretos: guárdalo en un lugar protegido.\n"
        );
        return s.ToString();
    }

    private static void Section(StringBuilder s, string title, IReadOnlyList<IacNote> notes, IacNoteKind kind)
    {
        var list = notes.Where(n => n.Kind == kind).ToList();
        if (list.Count == 0)
            return;
        s.Append(Inv, $"\n## {title} ({list.Count})\n\n");
        foreach (var n in list)
            s.Append(Inv, $"- {(n.Element.Length > 0 ? $"**{Md(n.Element)}**: " : "")}{Md(n.Text)}\n");
    }

    private static string Md(string v) =>
        BicepWriter
            .OneLine(v)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("*", "\\*", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal);
}
