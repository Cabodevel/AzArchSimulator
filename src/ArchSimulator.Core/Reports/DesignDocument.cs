using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using ArchSimulator.Core.Availability;
using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Cost;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Core.Trace;

namespace ArchSimulator.Core.Reports;

/// <summary>Documento para presentar y defender la arquitectura. Cuenta lo declarado: lo que falta lo dice, no lo rellena.</summary>
public static class DesignDocument
{
    /// <summary>Nombre de la imagen dentro del ZIP de Markdown.</summary>
    public const string ImageFile = "diagrama.png";
    private const string Undeclared = "Sin declarar";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // El contenido se describe una vez y se escribe en dos formatos.
    private abstract record Block;

    private sealed record Text(string Value, bool Note = false) : Block;

    private sealed record Title(string Value) : Block;

    /// <summary>Un párrafo con su etiqueta delante, que puede tener varias líneas.</summary>
    private sealed record Field(string Label, string Value) : Block;

    private sealed record Items(IReadOnlyList<string> Values) : Block;

    private sealed record Table(string[] Head, IReadOnlyList<string[]> Rows) : Block;

    private sealed record More(string Url) : Block;

    private sealed record Diagram : Block;

    private sealed record Section(string Name, IReadOnlyList<Block> Blocks);

    public static string Label(DecisionStatus s) =>
        s switch
        {
            DecisionStatus.Accepted => "Aceptada",
            DecisionStatus.Rejected => "Rechazada",
            DecisionStatus.Superseded => "Sustituida",
            _ => "Propuesta",
        };

    private static List<Section> Build(Architecture a, Report r, DateOnly today, CostReport? cost)
    {
        var ix = new ArchIndex(a);
        return
        [
            new("Resumen y contexto", Summary(a, r)),
            new("Diagrama", [new Diagram()]),
            new("Inventario", Inventory(ix)),
            new("Plan de direcciones", Addresses(ix)),
            new("Matriz de flujos", Flows(ix, r)),
            new("Requisitos de tráfico", Requirements(a, r)),
            new("Disponibilidad", Uptime(ix)),
            new("Coste mensual", Costs(cost)),
            new("Decisiones", Decisions(a)),
            new("Riesgos aceptados", Risks(a, today)),
            new("Gaps", Gaps(r)),
            new("Datos pendientes", Pending(a, r)),
        ];
    }

    private static string Name(Architecture a, string id) =>
        a.Find(id)?.Name
        ?? (
            a.Links.FirstOrDefault(l => l.Id == id) is { } l ? $"{ServiceCatalog.Links[l.Kind].Label} de {a.Find(l.From)?.Name} a {a.Find(l.To)?.Name}"
            : a.Requirements.FirstOrDefault(q => q.Id == id) is { } q ? $"{a.Find(q.From)?.Name} → {a.Find(q.To)?.Name}"
            : id
        );

    private static string Meta(Architecture a, string key)
    {
        var v = Guidance.Value(a, Guidance.Meta, key);
        var def = Guidance.Field(a, Guidance.Meta, key);
        return def?.Show(v) ?? v ?? Undeclared;
    }

    private static List<Block> Summary(Architecture a, Report r) =>
        [
            a.Meta.Description is { Length: > 0 } d ? new Text(d) : new Text("Falta la descripción: qué resuelve esta arquitectura y para quién.", true),
            new Table(
                ["Dato", "Valor"],
                [
                    ["Criticidad", Meta(a, "criticality")],
                    ["Clasificación de los datos", Meta(a, "dataClassification")],
                    ["Región principal", Meta(a, "primaryRegion")],
                    ["Región secundaria", a.Meta.SecondaryRegion ?? "Ninguna declarada"],
                    ["RTO (horas)", Meta(a, "rtoHours")],
                    ["RPO (horas)", Meta(a, "rpoHours")],
                    ["Objetivo de disponibilidad (%)", Meta(a, "targetSlo")],
                    ["Veredicto", ReportWriter.Label(r.Verdict)],
                ]
            ),
            new Table(["Pilar", "Puntuación"], [.. r.Scores.OrderBy(s => s.Key).Select(s => new[] { ReportWriter.Label(s.Key), s.Value.ToString(Inv) })]),
            new Text(ReportWriter.Disclaimer, true),
        ];

    private static List<Block> Inventory(ArchIndex ix)
    {
        string Plan(Node n) => ix.Def(n)?.Prop("sku") is null || !ix.Applies(n, "sku") ? "No aplica" : n.Get("sku") ?? Undeclared;
        string Place(Node n) => ix.Parent(n)?.Name ?? ix.Node(n.Scope)?.Name ?? "Sin contenedor";
        var own = ix.Arch.Nodes.Where(n => ix.Def(n) is { IsGroup: false } d && d.Category != Category.Externo).ToList();
        var outside = ix.Arch.Nodes.Where(n => ix.Def(n)?.Category == Category.Externo).ToList();
        List<Block> b = [];
        if (own.Count == 0)
            b.Add(new Text("El diseño no tiene servicios.", true));
        else
            b.Add(
                new Table(
                    ["Nombre", "Servicio", "SKU o plan", "Región", "Dentro de"],
                    [
                        .. own.OrderBy(n => ix.Def(n)!.Category)
                            .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
                            .Select(n =>
                                new[]
                                {
                                    n.Name,
                                    ix.Def(n)!.Name,
                                    Plan(n),
                                    ServiceCatalog.Worldwide.Contains(n.Service) ? "Global" : ix.Region(n) ?? Undeclared,
                                    Place(n),
                                }
                            ),
                    ]
                )
            );
        var models = ix.Of("foundryModel").ToList();
        if (models.Count > 0)
        {
            b.Add(new Title("Modelos de IA y residencia de los datos"));
            b.Add(
                new Table(
                    ["Despliegue", "Modelo", "Tipo", "Región", "Las peticiones se procesan", "Lo guardado queda en"],
                    [
                        .. models.Select(n =>
                        {
                            var data = FoundryAdvisor.Residency(ix, n);
                            return new[]
                            {
                                n.Name,
                                n.Get("model") ?? Undeclared,
                                n.Get("deploymentType") is { } t ? FoundryAdvisor.TypeName(t) : Undeclared,
                                ix.Region(n) ?? Undeclared,
                                data?.Processed ?? Undeclared,
                                data?.Stored ?? Undeclared,
                            };
                        }),
                    ]
                )
            );
        }
        if (outside.Count > 0)
        {
            b.Add(new Title("Sistemas externos"));
            b.Add(new Table(["Nombre", "Tipo"], [.. outside.Select(n => new[] { n.Name, ix.Def(n)!.Name })]));
        }
        return b;
    }

    private static List<Block> Addresses(ArchIndex ix)
    {
        List<Block> b = [];
        foreach (var v in ix.Of("vnet"))
        {
            b.Add(new Title(v.Name));
            b.Add(new Text($"Espacio de direcciones: {v.Get("addressSpace") ?? Undeclared}. Región: {ix.Region(v) ?? Undeclared}."));
            var subnets = ix.Descendants(v).Where(n => n.Service == "subnet").ToList();
            b.Add(
                subnets.Count == 0
                    ? new Text("No tiene subnets.", true)
                    : new Table(
                        ["Subnet", "Prefijo", "Direcciones utilizables", "NSG", "Tabla de rutas"],
                        [
                            .. subnets
                                .OrderBy(s => ix.Prefix(s)?.Base ?? uint.MaxValue)
                                .Select(s =>
                                    new[]
                                    {
                                        s.Name,
                                        s.Get("prefix") ?? Undeclared,
                                        // Azure reserva cinco direcciones de cada subnet.
                                        ix.Prefix(s)
                                            is { } p
                                            ? Math.Max(0, p.Size - 5).ToString(Inv)
                                            : Undeclared,
                                        ix.Associated(s, "nsg")?.Name ?? "Ninguno",
                                        ix.Associated(s, "routeTable")?.Name ?? "Ninguna",
                                    }
                                ),
                        ]
                    )
            );
        }
        var ranges = ix.Of("onPremises").Select(n => new[] { n.Name, n.Get("cidr") ?? Undeclared }).ToList();
        if (ranges.Count > 0)
        {
            b.Add(new Title("Redes on-premises"));
            b.Add(new Table(["Red", "Rangos"], ranges));
        }
        return b.Count > 0 ? b : [new Text("El diseño no tiene redes virtuales.", true)];
    }

    private static List<Block> Flows(ArchIndex ix, Report r)
    {
        var engine = new TraceEngine(ix);
        var rows = ix
            .Arch.Links.Where(l => l.Kind is LinkKind.Traffic or LinkKind.AgentTool && ix.Node(l.From) is not null && ix.Node(l.To) is not null)
            .Select(l =>
            {
                var tool = l.Kind == LinkKind.AgentTool;
                var auth = ServiceCatalog.Links[l.Kind].Props.FirstOrDefault(p => p.Key == "auth");
                return new[]
                {
                    ix.Node(l.From)!.Name,
                    ix.Node(l.To)!.Name,
                    tool
                        ? "Herramienta de un agente"
                        : $"{l.Get("protocol") ?? "Tcp"}/{engine.PortOf(l, 443)}{(l.Get("port") is null ? " (predeterminado)" : "")}",
                    auth is null ? "No aplica" : auth.Show(l.Get("auth")) ?? Undeclared,
                    tool
                        ? "No aplica"
                        : l.Get("encrypted") switch
                        {
                            "true" => "Sí",
                            "false" => "No",
                            _ => Undeclared,
                        },
                    r.Findings.FirstOrDefault(f => f.Rule.Id == "TRC-001" && f.Check.Elements.Contains(l.Id)) is { } f ? State(f) : "Sin comprobar",
                };
            })
            .ToList();
        return rows.Count > 0
            ? [new Table(["Origen", "Destino", "Protocolo y puerto", "Autenticación", "Cifrado", "Comprobación"], rows)]
            : [new Text("No hay ninguna conexión de tráfico declarada.", true)];
    }

    private static string State(Finding f) => f.Exemption is not null ? "Excepción aceptada" : ReportWriter.Label(f.Check.Status);

    private static List<Block> Requirements(Architecture a, Report r) =>
        a.Requirements.Count == 0
            ? [new Text("No se ha declarado qué tráfico debe llegar y cuál no.", true)]
            :
            [
                new Table(
                    ["Origen", "Destino", "Puerto", "Requisito", "Motivo", "Estado"],
                    [
                        .. a.Requirements.Select(q =>
                            new[]
                            {
                                Name(a, q.From),
                                Name(a, q.To),
                                q.Port is { } p ? $"{q.Protocol}/{p}"
                                : q.Kind == RequirementKind.MustReach ? "El del servicio"
                                : "Todos",
                                q.Kind == RequirementKind.MustReach ? "Debe llegar"
                                : q.AllowProxy ? "No debe llegar, salvo por un proxy"
                                : "No debe llegar",
                                q.Reason ?? "Sin motivo",
                                r.Findings.FirstOrDefault(f => f.Check.Elements.FirstOrDefault() == q.Id) is { } f ? State(f) : Undeclared,
                            }
                        ),
                    ]
                ),
            ];

    private static List<Block> Uptime(ArchIndex ix)
    {
        var report = AvailabilityReport.Of(ix);
        if (report.Flows.Count == 0)
            return [new Text("No hay flujos de tráfico de los que calcular la disponibilidad.", true)];
        var target = ix.Arch.Meta.TargetSlo;
        var zone = OutageReport.Simulate(ix.Arch, new(OutageKind.Zone), report).Flows.ToDictionary(f => f.Flow);
        List<Block> b =
        [
            new Text(AvailabilityReport.Caution, true),
            new Table(
                ["Flujo", "Techo teórico", "Sin servicio, como mucho", "Objetivo", "Si cae una zona"],
                [
                    .. report.Flows.Select(f =>
                        new[]
                        {
                            f.Via.Length > 0 ? $"{f.Name}, por {f.Via}" : f.Name,
                            f.Ceiling is { } c ? AvailabilityReport.Percent(c)
                            : f.Problem is not null ? "El flujo no llega"
                            : "Sin dato de " + string.Join(", ", f.Unknown.Select(p => p.Node.Name)),
                            f.Ceiling is { } d ? AvailabilityReport.Downtime(d) : "No se puede calcular",
                            target is not { } t ? Undeclared
                            : f.Ceiling is not { } v ? "No se puede comparar"
                            : v < t ? "No se alcanza"
                            : "Cabe bajo el techo",
                            zone.GetValueOrDefault(f)?.Effect switch
                            {
                                Effect.Up => "Sigue",
                                Effect.Down => "Se corta",
                                null => "No aplica",
                                _ => "No se sabe",
                            },
                        }
                    ),
                ]
            ),
            new Title("SLA de cada servicio"),
            new Table(
                ["Servicio", "SLA", "Condición"],
                [
                    .. report
                        .Flows.SelectMany(f => f.Parts)
                        .DistinctBy(p => p.Node)
                        .Select(p => new[] { p.Node.Name, p.Sla.Percent is { } s ? AvailabilityReport.Percent(s) : "Sin dato", p.Sla.Note }),
                ]
            ),
            new Text($"Cifras del documento de SLA de Microsoft, edición de {SlaCatalog.Edition}."),
            new More(SlaCatalog.Url),
        ];
        if (report.Truncated)
            b.Insert(1, new Text($"Hay más flujos: se incluyen los primeros {AvailabilityReport.MaxFlows}.", true));
        return b;
    }

    private static List<Block> Costs(CostReport? cost)
    {
        if (cost is null)
            return [new Text("No se ha estimado. Pulsa «Estimar coste», en la pestaña «Análisis», antes de crear el documento.", true)];
        if (cost.Nodes.Count == 0)
            return [new Text("El diseño no tiene elementos cuyo coste se sepa estimar.", true)];
        List<Block> b =
        [
            new Text($"{CostReport.Euros(cost.Total)} al mes, de lo que se puede estimar. {cost.Coverage}"),
            new Table(
                ["Elemento", "Parte", "Al mes", "Detalle"],
                [
                    .. cost.Nodes.SelectMany(n =>
                        n.Lines.Select(l => new[] { n.Node.Name, l.Label, l.Amount is { } v ? CostReport.Euros(v) : "Sin incluir", l.Note })
                    ),
                ]
            ),
        ];
        if (cost.Pending.Count > 0)
            b.Add(new Text($"Aún no se estiman: {string.Join(", ", cost.Pending.Select(n => n.Name))}.", true));
        b.Add(new Text((cost.At is { } at ? $"Precios del {at.ToLocalTime():yyyy-MM-dd}. " : "") + CostReport.Caution, true));
        b.Add(new More(CostReport.Url));
        return b;
    }

    private static List<Block> Decisions(Architecture a)
    {
        if (a.Decisions.Count == 0)
            return [new Text("No hay ninguna decisión registrada: el documento no explica por qué se eligió este diseño.", true)];
        List<Block> b = [];
        foreach (var (d, i) in a.Decisions.Select((d, i) => (d, i + 1)))
        {
            b.Add(new Title($"{i}. {d.Title}"));
            b.Add(
                new Text(
                    $"{Label(d.Status)}. {(d.Date is { } t ? t.ToString("yyyy-MM-dd", Inv) : "Sin fecha")}. {(d.Elements.Count == 0 ? "Sin elementos concretos" : "Afecta a " + string.Join(", ", d.Elements.Select(e => Name(a, e))))}."
                )
            );
            b.Add(new Field("Contexto", d.Context ?? "Sin describir."));
            b.Add(new Field("Alternativas", d.Alternatives ?? "Sin describir."));
            b.Add(new Field("Decisión", d.Choice ?? "Sin describir."));
            b.Add(new Field("Consecuencias", d.Consequences ?? "Sin describir."));
        }
        return b;
    }

    private static List<Block> Risks(Architecture a, DateOnly today) =>
        a.Exemptions.Count == 0
            ? [new Text("No se ha aceptado ninguna excepción.")]
            :
            [
                new Table(
                    ["Regla", "Elemento", "Justificación", "Responsable", "Caduca"],
                    [
                        .. a.Exemptions.Select(e =>
                            new[]
                            {
                                BuiltInRules.All.FirstOrDefault(x => x.Id == e.RuleId) is { } rule ? $"{rule.Id} {rule.Title}" : e.RuleId,
                                e.ElementId is null ? "Toda la arquitectura" : Name(a, e.ElementId),
                                e.Justification,
                                e.Owner,
                                e.Expires.ToString("yyyy-MM-dd", Inv) + (e.Expires < today ? " (caducada: ya no se aplica)" : ""),
                            }
                        ),
                    ]
                ),
            ];

    private static List<Block> Gaps(Report r)
    {
        List<Block> b = [];
        foreach (var g in r.Gaps.Where(f => f.Check.Status == RuleStatus.Fail).GroupBy(f => f.Rule))
        {
            b.Add(new Title($"{g.Key.Id} {g.Key.Title}"));
            b.Add(new Text($"Severidad {ReportWriter.Label(g.Key.Severity).ToLowerInvariant()}, {ReportWriter.Label(g.Key.Pillar).ToLowerInvariant()}."));
            b.Add(new Items([.. g.Select(f => f.Check.Message)]));
            b.Add(new Field("Qué hacer", g.Key.Remediation));
            if (g.Key.Url.StartsWith("https://", StringComparison.Ordinal) || g.Key.Url.StartsWith("http://", StringComparison.Ordinal))
                b.Add(new More(g.Key.Url));
        }
        return b.Count > 0 ? b : [new Text("Ninguna regla falla con lo declarado.")];
    }

    private static List<Block> Pending(Architecture a, Report r)
    {
        var open = r.Gaps.Where(f => f.Check.Status == RuleStatus.Unknown).ToList();
        if (open.Count == 0)
            return [new Text("No falta ningún dato de los que piden las reglas.")];
        return
        [
            new Text("Las reglas no pueden pronunciarse sin estos datos."),
            new Items([.. open.Select(f => $"{f.Rule.Id}, severidad {ReportWriter.Label(f.Rule.Severity).ToLowerInvariant()}. {f.Check.Message}").Distinct()]),
        ];
    }

    // ---- HTML
    private const string Style =
        "body{font:15px/1.55 'Segoe UI',system-ui,sans-serif;color:#17313a;max-width:980px;margin:40px auto;padding:0 20px}"
        + "h1,h2,h3{font-family:Bahnschrift,'Segoe UI',sans-serif;line-height:1.2;break-after:avoid}h2{margin:44px 0 10px;padding-top:12px;border-top:2px solid #17313a}h3{margin:26px 0 6px}"
        + "table{border-collapse:collapse;width:100%;margin:12px 0}td,th{border-bottom:1px solid #c5d0d1;padding:6px 14px 6px 0;text-align:left;vertical-align:top;overflow-wrap:anywhere}tr{break-inside:avoid}"
        + "img{max-width:100%;height:auto;border:1px solid #c5d0d1}.note{color:#4b636b;font-style:italic}.field{white-space:pre-wrap;margin:6px 0}.field strong{display:block}"
        + "nav ol{columns:2;padding-left:22px}a{color:#0b5f73}@page{margin:18mm 15mm}@media print{body{margin:0;max-width:none;padding:0}a{color:inherit}}";

    /// <summary>Página autónoma: sin archivos aparte ni código. Se imprime a PDF desde el navegador.</summary>
    /// <param name="image">El diagrama en PNG. Nulo si no se ha podido crear.</param>
    public static string Html(Architecture a, Report r, DateOnly today, byte[]? image, CostReport? cost = null)
    {
        static string H(string v) => WebUtility.HtmlEncode(v);
        var sections = Build(a, r, today, cost);
        var s = new StringBuilder();
        s.Append(
            Inv,
            $"<!doctype html><html lang=es><head><meta charset=utf-8><meta name=viewport content=\"width=device-width\"><meta http-equiv=Content-Security-Policy content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\"><title>{H(a.Name)}</title><style>{Style}</style></head><body><header><h1>{H(a.Name)}</h1><p>Documento de diseño. {today:yyyy-MM-dd}.</p></header><nav aria-label=\"Contenido\"><ol>"
        );
        foreach (var (x, i) in sections.Select((x, i) => (x, i + 1)))
            s.Append(Inv, $"<li><a href=\"#s{i}\">{H(x.Name)}</a></li>");
        s.Append("</ol></nav><main>");
        foreach (var (x, i) in sections.Select((x, i) => (x, i + 1)))
        {
            s.Append(Inv, $"<section><h2 id=\"s{i}\">{i}. {H(x.Name)}</h2>");
            foreach (var b in x.Blocks)
                switch (b)
                {
                    case Text t:
                        s.Append(Inv, $"<p{(t.Note ? " class=note" : " class=field")}>{H(t.Value)}</p>");
                        break;
                    case Title t:
                        s.Append(Inv, $"<h3>{H(t.Value)}</h3>");
                        break;
                    case Field f:
                        s.Append(Inv, $"<p class=field><strong>{H(f.Label)}</strong>{H(f.Value)}</p>");
                        break;
                    case Items l:
                        s.Append("<ul>").AppendJoin("", l.Values.Select(v => $"<li>{H(v)}</li>")).Append("</ul>");
                        break;
                    case Table t:
                        s.Append("<table><thead><tr>").AppendJoin("", t.Head.Select(h => $"<th scope=col>{H(h)}</th>")).Append("</tr></thead><tbody>");
                        foreach (var row in t.Rows)
                            s.Append("<tr>").AppendJoin("", row.Select(c => $"<td>{H(c)}</td>")).Append("</tr>");
                        s.Append("</tbody></table>");
                        break;
                    case More m:
                        s.Append(Inv, $"<p><a href=\"{H(m.Url)}\">Documentación</a></p>");
                        break;
                    case Diagram:
                        s.Append(
                            image is null
                                ? $"<p class=note>{NoImage}</p>"
                                : $"<img alt=\"Diagrama de {H(a.Name)}\" src=\"data:image/png;base64,{Convert.ToBase64String(image)}\">"
                        );
                        break;
                }
            s.Append("</section>");
        }
        return s.Append("</main></body></html>").ToString();
    }

    private const string NoImage = "No se ha podido crear la imagen del diagrama.";

    // ---- Markdown
    public static string Markdown(Architecture a, Report r, DateOnly today, bool image, CostReport? cost = null)
    {
        var s = new StringBuilder().Append(Inv, $"# {Md(a.Name)}\n\nDocumento de diseño. {today:yyyy-MM-dd}.\n");
        foreach (var (x, i) in Build(a, r, today, cost).Select((x, i) => (x, i + 1)))
        {
            s.Append(Inv, $"\n## {i}. {x.Name}\n");
            foreach (var b in x.Blocks)
            {
                s.Append('\n');
                switch (b)
                {
                    case Text t:
                        s.Append(t.Note ? $"_{Md(t.Value)}_" : Lines(t.Value)).Append('\n');
                        break;
                    case Title t:
                        s.Append(Inv, $"### {Md(t.Value)}\n");
                        break;
                    case Field f:
                        s.Append(Inv, $"**{f.Label}**\n\n{Lines(f.Value)}\n");
                        break;
                    case Items l:
                        foreach (var v in l.Values)
                            s.Append(Inv, $"- {Md(v)}\n");
                        break;
                    case Table t:
                        s.Append(Inv, $"| {string.Join(" | ", t.Head)} |\n|{string.Concat(t.Head.Select(_ => "---|"))}\n");
                        foreach (var row in t.Rows)
                            s.Append(Inv, $"| {string.Join(" | ", row.Select(Md))} |\n");
                        break;
                    case More m:
                        s.Append(
                            Inv,
                            $"[Documentación]({m.Url.Replace(")", "%29", StringComparison.Ordinal).Replace(" ", "%20", StringComparison.Ordinal)})\n"
                        );
                        break;
                    case Diagram:
                        s.Append(image ? $"![Diagrama]({ImageFile})\n" : $"_{NoImage}_\n");
                        break;
                }
            }
        }
        return s.ToString();
    }

    /// <summary>El Markdown y su imagen: un visor no muestra imágenes incrustadas.</summary>
    public static byte[] MarkdownZip(Architecture a, Report r, DateOnly today, byte[]? image, CostReport? cost = null)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var md = zip.CreateEntry("diseno.md").Open())
                md.Write(Encoding.UTF8.GetBytes(Markdown(a, r, today, image is not null, cost)));
            if (image is not null)
                using (var png = zip.CreateEntry(ImageFile, CompressionLevel.NoCompression).Open())
                    png.Write(image);
        }
        return ms.ToArray();
    }

    // Conserva los saltos de línea de lo escrito a mano.
    private static string Lines(string v) => string.Join("  \n", v.ReplaceLineEndings("\n").Split('\n').Select(Md));

    private static string Md(string v)
    {
        var s = new StringBuilder(v.Length);
        foreach (var c in v.ReplaceLineEndings(" "))
            if (c == '<')
                s.Append("&lt;");
            else if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '|' or '#')
                s.Append('\\').Append(c);
            else
                s.Append(c);
        return s.ToString();
    }
}
