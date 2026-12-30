using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class GuidanceTests
{
    private static EditorState Open(Architecture a)
    {
        var s = new EditorState();
        s.Open(a);
        return s;
    }

    private static Architecture Web(params (string Id, string Key, string? Value)[] set)
    {
        var a = Templates.All.First(t => t.Id == "web-paas").Create();
        foreach (var (id, key, value) in set)
            if (value is null)
                a.Find(id)!.Props.Remove(key);
            else
                a.Find(id)!.Props[key] = value;
        return a;
    }

    /// <summary>Las plantillas sin ningún dato: todas las reglas preguntan.</summary>
    public static TheoryData<string> Names => [.. Templates.All.Select(t => t.Id)];

    private static Architecture Bare(string template)
    {
        var a = Templates.All.First(t => t.Id == template).Create();
        a.Meta = new();
        foreach (var p in a.Nodes.Select(n => n.Props).Concat(a.Links.Select(l => l.Props)))
            p.Clear();
        return a;
    }

    [Fact]
    public void Una_plantilla_apta_no_tiene_nada_urgente() => Assert.Empty(Guidance.Next(Open(Web()).Report));

    [Fact]
    public void Primero_lo_critico_que_falla_y_como_mucho_tres()
    {
        var next = Guidance.Next(Open(Bare("web-paas")).Report);
        Assert.Equal(3, next.Count);
        var a = Web(("sql", "publicNetworkAccess", "enabled"), ("app", "httpsOnly", null));
        next = Guidance.Next(Open(a).Report);
        Assert.Equal(("SEC-001", RuleStatus.Fail), (next[0].Key.Rule.Id, next[0].Key.Status));
    }

    [Fact]
    public void La_causa_va_antes_que_la_traza_que_falla()
    {
        var a = Web();
        a.Links.RemoveAll(l => l.Id == "dnslink-3");
        Assert.Equal(["NET-011", "TRC-001"], Guidance.Next(Open(a).Report).Select(g => g.Key.Rule.Id));
    }

    [Fact]
    public void El_arreglo_conjunto_no_declara_nada()
    {
        var s = Open(Web(("sql", "publicNetworkAccess", "enabled"), ("kv", "publicNetworkAccess", null)));
        Assert.Contains(s.Report.Gaps, f => f.Check is { Status: RuleStatus.Unknown, Fix.ElementId: "kv" });
        var fixes = Guidance.Fixes(s.Report.Gaps);
        Assert.Contains(fixes, f => f.ElementId == "sql");
        Assert.DoesNotContain(fixes, f => f.ElementId == "kv");
    }

    [Theory, MemberData(nameof(Names))]
    public void Todo_arreglo_es_un_valor_valido(string template)
    {
        var r = Open(Bare(template)).Report;
        var fixes = r.Findings.Select(f => f.Check.Fix).OfType<PropFix>().ToList();
        Assert.NotEmpty(fixes);
        var a = Bare(template);
        Assert.DoesNotContain(fixes, f => Guidance.Field(a, f.ElementId, f.Key) is not { } p || ProposalApplier.Invalid(p, f.Key, f.Value) is not null);
    }

    [Theory, MemberData(nameof(Names))]
    public void Todo_dato_que_piden_las_reglas_tiene_campo(string template)
    {
        var a = Bare(template);
        var r = Open(a).Report;
        var asked = r.Gaps.Where(f => f.Check.Missing is not null).ToList();
        Assert.NotEmpty(asked);
        Assert.Empty(asked.Where(f => !Guidance.Resolve(a, f.Check).Any()).Select(f => $"{f.Rule.Id} {f.Check.Missing} {f.Check.Message}"));
        Assert.All(Guidance.Missing(a, r), m => Assert.Null(Guidance.Value(a, m.Element, m.Prop.Key)));
    }

    [Fact]
    public void Arreglar_varios_se_ve_antes_y_se_deshace_de_una_vez()
    {
        var s = Open(Web(("sql", "publicNetworkAccess", "enabled"), ("sql", "localAuth", "enabled"), ("app", "httpsOnly", "false")));
        var before = ArchJson.Serialize(s.Arch);
        var fixes = Guidance.Fixes(s.Report.Gaps);
        Assert.True(fixes.Count >= 3);
        s.ShowFixes(fixes);
        Assert.Equal(before, ArchJson.Serialize(s.Arch));
        Assert.Empty(s.Preview!.Errors);
        Assert.Equal((Verdict.NoApta, Verdict.Apta), (s.PreviewImpact!.Before, s.PreviewImpact.After));
        s.AcceptProposal();
        Assert.Equal(Verdict.Apta, s.Report.Verdict);
        Assert.Equal(Verdict.Apta, s.LastImpact!.After);
        s.Undo();
        Assert.Equal(before, ArchJson.Serialize(s.Arch));
        Assert.Null(s.LastImpact);
    }

    [Fact]
    public void Avisa_de_lo_que_un_arreglo_rompe()
    {
        // La aplicación llega a SQL por su dirección pública: cerrarla la deja sin base de datos.
        var a = Web(("sql", "publicNetworkAccess", "enabled"));
        a.Remove("pe-sql");
        var s = Open(a);
        s.ShowFixes([new("sql", "publicNetworkAccess", "disabled")]);
        Assert.Contains(s.PreviewImpact!.Opened, f => f.Rule.Id == "TRC-001");
    }

    [Fact]
    public void Tras_un_arreglo_dice_cuanto_ha_mejorado()
    {
        var s = Open(Web(("sql", "publicNetworkAccess", "enabled")));
        s.Fix(new PropFix("sql", "publicNetworkAccess", "disabled"));
        Assert.Equal((Verdict.NoApta, Verdict.Apta), (s.LastImpact!.Before, s.LastImpact.After));
        Assert.Contains(s.LastImpact.Scores, x => x.Pillar == Pillar.Seguridad && x.After > x.Before);
        Assert.True(s.LastImpact.Closed > 0);
        Assert.Empty(s.LastImpact.Opened);
        s.SetProp("sql", "publicNetworkAccess", "enabled");
        Assert.Null(s.LastImpact);
    }

    [Fact]
    public void Declarar_datos_de_un_elemento_y_de_la_arquitectura()
    {
        var a = Web(("kv", "publicNetworkAccess", null));
        a.Meta.RtoHours = null;
        var s = Open(a);
        Assert.Equal(
            ["kv.publicNetworkAccess", "meta.rtoHours"],
            Guidance.Missing(s.Arch, s.Report).Select(m => $"{m.Element}.{m.Prop.Key}").Distinct().Order()
        );
        s.Declare("kv", "publicNetworkAccess", "disabled");
        s.Declare(Guidance.Meta, "rtoHours", "4");
        Assert.Equal(4, s.Arch.Meta.RtoHours);
        Assert.Empty(Guidance.Missing(s.Arch, s.Report));
        s.Declare(Guidance.Meta, "rtoHours", "");
        Assert.Null(s.Arch.Meta.RtoHours);
    }
}
