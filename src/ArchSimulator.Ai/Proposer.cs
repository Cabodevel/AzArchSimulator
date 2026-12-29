using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ArchSimulator.Ai.Providers;
using ArchSimulator.Core.Abstractions;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using Microsoft.Extensions.AI;

namespace ArchSimulator.Ai;

/// <summary>Topología, propiedades y hasta dos rondas de corrección guiadas por el motor.</summary>
public static partial class Proposer
{
    public const int MaxFixRounds = 2;

    public static async Task<ProposeResult> ProposeAsync(IChatClient chat, ProposeRequest rq, CancellationToken ct)
    {
        var doc = rq.Document;
        var source = new StringBuilder();
        source.AppendLine("Arquitectura actual:").AppendLine(Data("arquitectura", Describe(rq.Arch)));
        if (doc is not null)
            source.AppendLine("Documento:").AppendLine(Data("documento", doc.Text));
        source.AppendLine("Petición del usuario:").AppendLine(rq.Instructions.Length > 0 ? rq.Instructions : "Crea la arquitectura que describe el documento.");

        var mode = doc is null ? FromRequest : FromDocument;
        var p = await Ask<Proposal>(
            chat,
            Base + TopologyRules + mode,
            $"Catálogo de servicios (id: nombre):\n{Catalog()}\n\nPropiedades de las conexiones:\n{LinkCatalog()}\n\n{source}",
            Schemas.Topology,
            ct
        );
        Normalize(p);
        var dropped = new List<string>();
        CheckQuotes(p, doc, dropped);

        var current = ProposalApplier.Apply(rq.Arch, p);
        var services = (
            current.Added.Count > 0 && rq.Instructions.Length == 0 ? current.Result.Nodes.Where(n => current.Added.Contains(n.Id)) : current.Result.Nodes
        )
            .Select(n => n.Service)
            .Distinct()
            .ToList();
        if (services.Count > 0)
        {
            var quoteRule = doc is null
                ? "quote va a \"\". Declara los valores que debe tener un diseño de producción."
                : "quote es la copia literal del fragmento que afirma ese valor. Si el documento no lo afirma, no incluyas la propiedad: quedará como dato sin declarar.";
            var extra = await Ask<Proposal>(
                chat,
                Base + PropertyRules + quoteRule,
                $"Catálogo de propiedades:\n{PropertyCatalog(services)}\n\nElementos:\n{Data("arquitectura", Describe(current.Result))}\n\n{(doc is null ? "" : "Documento:\n" + Data("documento", doc.Text))}\nPetición del usuario:\n{(rq.Instructions.Length > 0 ? rq.Instructions : "Crea la arquitectura que describe el documento.")}",
                Schemas.Properties,
                ct
            );
            extra.Add = [];
            extra.Connect = [];
            extra.Remove = [];
            Normalize(extra);
            CheckQuotes(extra, doc, dropped);
            LinkSetsToConnect(p, extra, current);
            ProposalApplier.Merge(p, extra);
        }

        var known = Gaps(rq.Arch).Select(Key).ToHashSet();
        var rounds = 0;
        List<string> errors;
        while (true)
        {
            var rejected = new HashSet<object>();
            current = ProposalApplier.Apply(rq.Arch, p, rejected);
            errors = current.Errors;
            // Un documento se representa tal cual: sus gaps son el resultado, no algo que corregir.
            var gaps = doc is null && !p.IsEmpty ? Gaps(current.Result).Where(g => !known.Contains(Key(g))).Take(15).ToList() : [];
            if (rounds == MaxFixRounds || errors.Count == 0 && gaps.Count == 0)
                break;
            rounds++;
            ProposalApplier.Prune(p, rejected);
            var issues = string.Join(
                "\n",
                errors
                    .Select(e => $"- No válido: {e}")
                    .Concat(gaps.Select(g => $"- {g.Rule.Id} [{string.Join(", ", g.Check.Elements)}] {g.Check.Message} Solución: {g.Rule.Remediation}"))
            );
            var fix = await Ask<Proposal>(
                chat,
                Base
                    + TopologyRules
                    + "Tarea adicional: corrige los problemas indicados con el menor número de cambios. Devuelve SOLO las operaciones nuevas o corregidas, no todo el diseño. set cambia propiedades de elementos que ya existen.\n"
                    + mode,
                $"Catálogo de servicios:\n{Catalog()}\n\nPropiedades de las conexiones:\n{LinkCatalog()}\n\nCatálogo de propiedades:\n{PropertyCatalog(current.Result.Nodes.Select(n => n.Service).Distinct())}\n\nDiseño resultante:\n{Data("arquitectura", Describe(current.Result))}\n\n{(doc is null ? "" : "Documento:\n" + Data("documento", doc.Text) + "\n\n")}Problemas:\n{Data("problemas", issues)}",
                Schemas.Fix,
                ct
            );
            Normalize(fix);
            CheckQuotes(fix, doc, dropped);
            LinkSetsToConnect(p, fix, current);
            if (fix.IsEmpty)
                continue;
            // La corrección no puede borrar elementos que el usuario ya tenía ni los que el documento respalda.
            fix.Remove.RemoveAll(id => p.Add.Any(a => a.Id == id && a.Quote.Length > 0) || rq.Arch.Find(id) is not null || rq.Arch.Links.Any(l => l.Id == id));
            ProposalApplier.Merge(p, fix);
        }
        return new(p, [.. errors, .. dropped], rounds);
    }

    public static async Task<AdviceResult> AdviseAsync(IChatClient chat, AdviceRequest rq, CancellationToken ct)
    {
        var report = new Evaluator().Evaluate(rq.Arch, DateOnly.FromDateTime(DateTime.Now));
        var gaps = string.Join(
            "\n",
            report.Gaps.Take(60).Select(g => $"- {g.Rule.Id} {ReportWriter.Label(g.Rule.Severity)} {ReportWriter.Label(g.Check.Status)}: {g.Check.Message}")
        );
        var r = await Ask<AdviceDto>(
            chat,
            Base
                + """
                Tarea: responde a la pregunta sobre el diseño. El motor de reglas ya ha calculado los gaps y su veredicto es el que vale: no lo contradigas ni repitas la lista.
                Aporta lo que las reglas no ven: encaje del patrón, simplificaciones, costes operativos, riesgos y orden de prioridad. Máximo seis observaciones, concretas. En elements pon los ids afectados. Si no estás seguro de un dato de Azure, dilo.
                """,
            $"Diseño:\n{Data("arquitectura", Describe(rq.Arch))}\n\nGaps del motor ({ReportWriter.Label(report.Verdict)}):\n{Data("gaps", gaps)}\n\nPregunta:\n{(rq.Question.Length > 0 ? rq.Question : "Revisa el diseño.")}",
            Schemas.Advice,
            ct
        );
        return new(
            r.Summary ?? "",
            [.. (r.Observations ?? []).Where(o => o.Title is not null).Select(o => new Observation(o.Title, o.Detail ?? "", o.Elements ?? []))]
        );
    }

    private sealed record AdviceDto(string? Summary, List<Observation>? Observations);

    private static async Task<T> Ask<T>(IChatClient chat, string system, string user, JsonElement schema, CancellationToken ct)
    {
        var options = new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "respuesta") };
        if (chat.GetService(typeof(LocalModelMarker)) is not null)
            options.Reasoning = new() { Effort = ReasoningEffort.None };
        var text = (await chat.GetResponseAsync([new(ChatRole.System, system), new(ChatRole.User, user)], options, ct)).Text;
        int a = text.IndexOf('{'),
            b = text.LastIndexOf('}');
        try
        {
            if (a >= 0 && b > a)
                return JsonSerializer.Deserialize<T>(text[a..(b + 1)], JsonSerializerOptions.Web)!;
        }
        catch (JsonException)
        {
            // Se explica abajo, igual que si no hubiera JSON.
        }
        throw new UserFacingException(
            "El modelo no ha devuelto una respuesta con el formato esperado. Vuelve a intentarlo, acorta la petición o usa otro modelo."
        );
    }

    private static void Normalize(Proposal p)
    {
        p.Summary ??= "";
        p.Add ??= [];
        p.Connect ??= [];
        p.Set ??= [];
        p.Remove ??= [];
        p.Assumptions ??= [];
        p.Questions ??= [];
        p.Add.RemoveAll(x => x is null);
        p.Connect.RemoveAll(x => x is null);
        p.Set.RemoveAll(x => x is null);
        p.Remove.RemoveAll(string.IsNullOrWhiteSpace);
        foreach (var c in p.Connect)
        {
            c.Props ??= [];
            c.Props.RemoveAll(k => string.IsNullOrWhiteSpace(k?.Key) || string.IsNullOrWhiteSpace(k.Value));
        }
        p.Set.RemoveAll(s => string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Key) || string.IsNullOrWhiteSpace(s.Value));
    }

    /// <summary>El código comprueba que cada cita existe en el documento; lo que no se sostiene no se da por hecho.</summary>
    public static void CheckQuotes(Proposal p, DocumentText? doc, List<string> dropped)
    {
        if (doc is null)
        {
            foreach (var a in p.Add)
                a.Quote = "";
            return;
        }
        var text = Squash(doc.Text);
        bool Found(string? q) => Squash(q ?? "") is { Length: >= 3 } s && text.Contains(s, StringComparison.OrdinalIgnoreCase);
        foreach (var a in p.Add.Where(a => !Found(a.Quote)))
        {
            a.Quote = "";
            if (ServiceCatalog.Find(a.Service) is { IsContainer: false })
                p.Assumptions.Add($"{(string.IsNullOrWhiteSpace(a.Name) ? a.Id : a.Name)}: el modelo no ha citado un fragmento del documento que lo respalde.");
        }
        foreach (var c in p.Connect)
        {
            foreach (var k in c.Props.Where(k => !Found(k.Quote)).ToList())
            {
                c.Props.Remove(k);
                dropped.Add($"{c.Kind} {c.From}->{c.To}.{k.Key} = {k.Value}: sin cita en el documento; queda sin declarar.");
            }
        }
        foreach (var s in p.Set.Where(s => !Found(s.Quote)).ToList())
        {
            p.Set.Remove(s);
            dropped.Add($"{s.Id}.{s.Key} = {s.Value}: sin cita en el documento; queda sin declarar.");
        }
    }

    /// <summary>Las conexiones nuevas aún no tienen id estable: sus propiedades se guardan en la propia operación.</summary>
    private static void LinkSetsToConnect(Proposal p, Proposal extra, ApplyResult current)
    {
        foreach (var s in extra.Set.ToList())
        {
            if (!current.Added.Contains(s.Id) || current.Result.Links.FirstOrDefault(l => l.Id == s.Id) is not { } l)
                continue;
            extra.Set.Remove(s);
            var c = p.Connect.LastOrDefault(c => c.From == l.From && c.To == l.To && c.Kind.Equals(l.Kind.ToString(), StringComparison.OrdinalIgnoreCase));
            if (c is null)
                continue;
            c.Props.RemoveAll(k => k.Key == s.Key);
            c.Props.Add(
                new()
                {
                    Key = s.Key,
                    Value = s.Value,
                    Quote = s.Quote,
                }
            );
        }
    }

    private static IEnumerable<Finding> Gaps(Architecture a) =>
        new Evaluator().Evaluate(a, DateOnly.FromDateTime(DateTime.Now)).Gaps.Where(g => g.Rule.Severity >= Severity.High);

    private static string Key(Finding f) => f.Rule.Id + "|" + string.Join(",", f.Check.Elements);

    private static string Squash(string s) => Spaces().Replace(s, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
