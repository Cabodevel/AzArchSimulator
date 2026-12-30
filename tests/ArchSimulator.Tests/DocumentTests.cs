using System.IO.Compression;
using System.Text.RegularExpressions;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Reports;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public partial class DocumentTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47];

    private static Architecture Web() => Templates.All.First(t => t.Id == "web-paas").Create();

    private static (string Html, string Md) Write(Architecture a, byte[]? image = null)
    {
        var r = new Evaluator().Evaluate(a, Today);
        return (DesignDocument.Html(a, r, Today, image), DesignDocument.Markdown(a, r, Today, image is not null));
    }

    private static string Section(string md, string name) => md.Split("\n## ").Single(s => s.Contains($". {name}\n", StringComparison.Ordinal));

    [Fact]
    public void Lleva_todas_las_secciones_en_los_dos_formatos()
    {
        var (html, md) = Write(Web(), Png);
        Assert.Equal(12, Headings().Count(html));
        Assert.Equal(12, md.Split("\n## ").Length - 1);
        Assert.Contains("data:image/png;base64,iVBORw==", html);
        Assert.Contains($"![Diagrama]({DesignDocument.ImageFile})", md);
    }

    [Fact]
    public void Un_diseno_vacio_dice_lo_que_falta()
    {
        var (html, md) = Write(new());
        foreach (
            var text in new[]
            {
                "Falta la descripción",
                "No se ha podido crear la imagen",
                "no tiene servicios",
                "no tiene redes virtuales",
                "ninguna conexión de tráfico",
                "qué tráfico debe llegar",
                "ninguna decisión registrada",
                "No se ha estimado",
            }
        )
        {
            Assert.Contains(text, System.Net.WebUtility.HtmlDecode(html));
            Assert.Contains(text, md);
        }
    }

    [Fact]
    public void El_inventario_no_inventa_el_plan()
    {
        var a = new ArchBuilder("t").Node("a", "appService").Node("n", "nsg").Node("net", "internet").Arch;
        var inventory = Section(Write(a).Md, "Inventario");
        Assert.Contains("| a | App Service | Sin declarar | Sin declarar | Sin contenedor |", inventory);
        Assert.Contains("| n | Network Security Group | No aplica |", inventory);
        Assert.Contains("Sistemas externos", inventory);
    }

    [Fact]
    public void Solo_es_global_lo_que_no_vive_en_una_region()
    {
        var md = Write(Web()).Md;
        var inventory = Section(md, "Inventario");
        foreach (var regional in new[] { "nat-web", "nsg-endpoints", "log-central", "appi-web", "Sentinel" })
            Assert.Matches($@"\| {regional} \|.*\| spaincentral \|", inventory);
        foreach (var global in new[] { "afd-web", "dns-sql", "Entra ID" })
            Assert.Matches($@"\| {global} \|.*\| Global \|", inventory);
        Assert.Contains("| Managed identity |", Section(md, "Matriz de flujos"));
    }

    [Fact]
    public void El_plan_de_direcciones_descuenta_las_cinco_reservadas()
    {
        var a = new ArchBuilder("t").Node("v", "vnet", null, null, "addressSpace=10.0.0.0/16").Node("s", "subnet", "v", null, "prefix=10.0.0.0/27").Arch;
        Assert.Contains("| s | 10.0.0.0/27 | 27 | Ninguno | Ninguna |", Section(Write(a).Md, "Plan de direcciones"));
    }

    [Fact]
    public void Flujos_y_requisitos_dicen_lo_mismo_que_la_validacion()
    {
        var a = Web();
        a.Links.RemoveAll(l => l.Id == "dnslink-3");
        a.Requirements.Add(
            new()
            {
                Kind = RequirementKind.MustNotReach,
                From = "users",
                To = "sql",
                Reason = "PCI",
            }
        );
        var md = Write(a).Md;
        Assert.Matches(@"\| app-web \| sql-web \| Tcp/1433 .*\| Falla \|", Section(md, "Matriz de flujos"));
        Assert.Contains("| Usuarios | sql-web | Todos | No debe llegar | PCI | Cumple |", Section(md, "Requisitos de tráfico"));
        Assert.Contains("TRC-001", Section(md, "Gaps"));
    }

    [Fact]
    public void Las_excepciones_caducadas_se_senalan()
    {
        var a = Web();
        a.Exemptions.Add(
            new()
            {
                RuleId = "SEC-001",
                ElementId = "sql",
                Justification = "Migración",
                Owner = "Datos",
                Expires = Today.AddDays(-1),
            }
        );
        var risks = Section(Write(a).Md, "Riesgos aceptados");
        Assert.Contains("| sql-web | Migración | Datos |", risks);
        Assert.Contains("caducada", risks);
    }

    [Fact]
    public void Una_decision_sale_entera_con_sus_saltos_de_linea()
    {
        var a = Web();
        a.Decisions.Add(
            new()
            {
                Title = "SQL en lugar de Cosmos DB",
                Status = DecisionStatus.Accepted,
                Date = Today,
                Context = "Uno\nDos",
                Choice = "SQL",
                Elements = ["sql"],
            }
        );
        var (html, md) = Write(a);
        var section = Section(md, "Decisiones");
        Assert.Contains("### 1. SQL en lugar de Cosmos DB", section);
        Assert.Contains("Aceptada. 2026-12-30. Afecta a sql-web.", section);
        Assert.Contains("Uno  \nDos", section);
        Assert.Contains("**Alternativas**\n\nSin describir.", section);
        Assert.Contains("Uno\nDos", html);
    }

    [Fact]
    public void Nada_de_lo_escrito_se_ejecuta()
    {
        const string bad = "<script>alert(1)</script>";
        var a = new ArchBuilder(bad).Node("v", "vm", null, "<img src=x onerror=y> | [x](javascript:z)").Arch;
        a.Meta.Description = bad;
        a.Decisions.Add(new() { Title = bad, Context = bad });
        var (html, md) = Write(a, Png);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotContain("<script", md);
        Assert.DoesNotContain("[x](javascript", md);
    }

    [Fact]
    public void Una_regla_propia_no_cuela_un_enlace_peligroso()
    {
        var a = Web();
        var rule = new Rule("X", "t", Severity.High, Pillar.Coste, "network", "r", "javascript:alert(1)", _ => [new(RuleStatus.Fail, [], "m")]);
        var html = DesignDocument.Html(a, new Evaluator([rule]).Evaluate(a, Today), Today, null);
        Assert.DoesNotContain("javascript:", html);
    }

    [Fact]
    public void El_zip_lleva_el_texto_y_la_imagen()
    {
        var a = Web();
        var r = new Evaluator().Evaluate(a, Today);
        using var zip = new ZipArchive(new MemoryStream(DesignDocument.MarkdownZip(a, r, Today, Png)));
        Assert.Equal([DesignDocument.ImageFile, "diseno.md"], zip.Entries.Select(e => e.FullName).Order());
        using var none = new ZipArchive(new MemoryStream(DesignDocument.MarkdownZip(a, r, Today, null)));
        Assert.Single(none.Entries);
    }

    [Fact]
    public void Las_decisiones_se_guardan_y_un_archivo_roto_se_abre()
    {
        var a = Web();
        Assert.DoesNotContain("\"decisions\"", ArchJson.Serialize(a));
        a.Decisions.Add(
            new()
            {
                Id = "x",
                Title = " ",
                Context = new string('a', 9000),
                Elements = ["sql", "sql", "no-existe"],
            }
        );
        a.Decisions.Add(new() { Id = "x", Title = "Otra" });
        var back = a.Clone().Decisions;
        Assert.Equal([Decision.Untitled, "Otra"], back.Select(d => d.Title));
        Assert.Equal(["sql"], back[0].Elements);
        Assert.Equal(Decision.MaxText, back[0].Context!.Length);
        Assert.NotEqual(back[0].Id, back[1].Id);
    }

    [Fact]
    public void Editar_se_deshace_y_borrar_el_elemento_conserva_la_decision()
    {
        var s = new EditorState();
        s.Open(Web());
        var id = s.AddDecision("sql", Today)!.Id;
        s.EditDecision(id, d => d.Title = "Uso SQL");
        s.Undo();
        Assert.Equal(Decision.Untitled, Assert.Single(s.Arch.Decisions).Title);
        s.Redo();
        s.Mutate(a => a.Remove("sql"));
        var left = Assert.Single(s.Arch.Decisions);
        Assert.Equal("Uso SQL", left.Title);
        Assert.Empty(left.Elements);
    }

    [GeneratedRegex("<h2 ")]
    private static partial Regex Headings();
}
