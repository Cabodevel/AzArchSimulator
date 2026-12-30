using ArchSimulator.Core.Model;
using ArchSimulator.Core.Reports;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class CompareTests
{
    private static Architecture Web() => Templates.All.First(t => t.Id == "web-paas").Create();

    private static ArchDiff After(Action<Architecture> change)
    {
        var (before, after) = (Web(), Web());
        change(after);
        return ArchDiff.Between(before, after);
    }

    [Fact]
    public void Un_diseno_consigo_mismo_no_da_cambios()
    {
        foreach (var t in Templates.All)
        {
            var a = t.Create();
            var d = ArchDiff.Between(a, a.Clone());
            Assert.True(d.IsSame && d.Related, t.Id);
            Assert.Empty(d.Redrawn);
            Assert.Equal(0, d.Annotations);
            Assert.Equal(ArchJson.Serialize(a.Clone()), ArchJson.Serialize(d.Merged));
        }
    }

    [Fact]
    public void Mover_y_dar_formato_no_cambia_la_arquitectura()
    {
        var d = After(a =>
        {
            a.Find("sql")!.X += 80;
            a.Find("kv")!.Text = new() { Italic = true };
            a.Links[0].Route = new() { Bends = [new(5, 5)] };
            a.Annotations.Add(new() { Id = "n", Text = "Nota" });
        });
        Assert.True(d.IsSame);
        Assert.Equal(3, d.Redrawn.Count);
        Assert.Contains("sql-web", d.Redrawn);
        Assert.Equal(1, d.Annotations);
    }

    [Fact]
    public void Una_propiedad_se_lee_con_su_nombre()
    {
        var d = After(a =>
        {
            a.Find("sql")!.Props["publicNetworkAccess"] = "enabled";
            a.Find("sql")!.Props.Remove("zoneRedundant");
            a.Meta.Criticality = "low";
        });
        var sql = Assert.Single(d.Changes, c => c.Area == ChangeArea.Elements);
        Assert.Equal((ChangeKind.Changed, "sql"), (sql.Kind, sql.Id));
        Assert.Contains(new("Acceso público", "disabled", "enabled"), sql.Fields);
        Assert.Contains(new("Redundancia de zona", "Sí", null), sql.Fields);
        Assert.Equal([new("Criticidad", "Alta", "Baja")], Assert.Single(d.Changes, c => c.Area == ChangeArea.Data).Fields);
    }

    [Fact]
    public void Lo_quitado_se_dibuja_con_sus_conexiones()
    {
        var d = After(a =>
        {
            a.Remove("sql");
            a.Find("kv")!.Parent = null;
        });
        Assert.Contains("sql", d.Ids(ChangeKind.Removed));
        Assert.Equal("sql-web", d.Merged.Find("sql")!.Name);
        Assert.True(d.Changes.Count(c => c is { Area: ChangeArea.Links, Kind: ChangeKind.Removed }) >= 2);
        Assert.All(d.Merged.Links, l => Assert.True(d.Merged.Find(l.From) is not null && d.Merged.Find(l.To) is not null));
        Assert.Contains(d.Changes, c => c.Id == "kv" && c.Fields.Any(f => f is { Label: "Dentro de", Before: "rg-web-prod", After: null }));
    }

    [Fact]
    public void Lo_quitado_acompana_a_su_contenedor()
    {
        var before = new ArchBuilder("t").Node("v", "vnet").Node("s", "subnet", "v").Node("m", "vm", "s").Arch;
        var after = before.Clone();
        after.Remove("m");
        after.Find("s")!.X += 100;
        var d = ArchDiff.Between(before, after);
        Assert.Equal(before.Find("m")!.X + 100, d.Merged.Find("m")!.X, 1);
        Assert.Equal("s", d.Merged.Find("m")!.Parent);
    }

    [Fact]
    public void El_mismo_id_con_otro_servicio_es_otro_elemento()
    {
        var before = new ArchBuilder("a").Node("x", "vm").Node("y", "keyVault").Link(LinkKind.Traffic, "x", "y").Arch;
        var after = new ArchBuilder("b").Node("x", "storage").Arch;
        var d = ArchDiff.Between(before, after);
        Assert.False(d.Related);
        Assert.Equal(["x"], d.Ids(ChangeKind.Added));
        Assert.Equal(3, d.Ids(ChangeKind.Removed).Count());
        Assert.Equal(d.Merged.Nodes.Count, d.Merged.Nodes.Select(n => n.Id).Distinct().Count());
        Assert.Equal("vm", d.Merged.Find(Assert.Single(d.Merged.Links).From)!.Service);
    }

    [Fact]
    public void Requisitos_decisiones_y_excepciones_tambien_cuentan()
    {
        var before = Web();
        before.Requirements.Add(
            new()
            {
                Id = "r",
                From = "users",
                To = "sql",
            }
        );
        before.Decisions.Add(new() { Id = "d", Title = "SQL" });
        var after = before.Clone();
        after.Requirements[0].Kind = RequirementKind.MustNotReach;
        after.Decisions[0].Status = DecisionStatus.Accepted;
        after.Exemptions.Add(
            new()
            {
                RuleId = "SEC-001",
                ElementId = "sql",
                Owner = "Datos",
            }
        );
        var d = ArchDiff.Between(before, after);
        Assert.Equal([ChangeArea.Requirements, ChangeArea.Decisions, ChangeArea.Exemptions], d.Changes.Select(c => c.Area));
        Assert.Contains(new("Requisito", "Debe llegar", "No debe llegar"), d.Changes[0].Fields);
        Assert.Contains(new("Estado", "Propuesta", "Aceptada"), d.Changes[1].Fields);
        Assert.Equal("SEC-001 en sql-web", d.Changes[2].Name);
    }

    [Fact]
    public void Comparar_es_de_solo_lectura_y_se_puede_invertir()
    {
        var s = new EditorState();
        s.Open(Web());
        var old = Web();
        old.Name = "Antes";
        s.SetProp("sql", "publicNetworkAccess", "enabled");
        s.Mutate(a => a.Remove("kv"));
        var own = ArchJson.Serialize(s.Arch);

        s.Compare(old);
        var c = s.Comparison!;
        Assert.Equal((Verdict.Apta, Verdict.NoApta), (c.Impact.Before, c.Impact.After));
        Assert.NotEmpty(c.Impact.Opened);
        Assert.NotNull(s.Shown.Find("kv"));
        Assert.False(s.CanUndo);
        s.SetProp("app", "sku", "F1");
        s.Undo();
        s.DeleteSelected();
        Assert.Equal(own, ArchJson.Serialize(s.Arch));

        s.SwapComparison();
        Assert.Equal((s.Arch.Name, "Antes"), (s.Comparison!.BeforeName, s.Comparison.AfterName));
        Assert.Contains("kv", s.Comparison.Diff.Ids(ChangeKind.Added));
        Assert.Equal(c.Impact.Opened.Count, s.Comparison.Closed.Count);
        s.SwapComparison();
        Assert.Equal("Antes", s.Comparison!.BeforeName);

        s.ShowChange("kv");
        s.CloseComparison();
        Assert.Null(s.SelectedId);
        Assert.Null(s.Preview);
        Assert.Equal(own, ArchJson.Serialize(s.Arch));
    }

    [Fact]
    public void Ver_un_cambio_muestra_su_capa()
    {
        var s = new EditorState();
        s.Open(Web());
        var link = s.Arch.Links.First(l => l.Kind == LinkKind.DnsLink).Id;
        var old = Web();
        s.Mutate(a => a.Remove(link));
        s.Compare(old);
        Assert.Contains(LinkKind.DnsLink, s.Hidden);
        s.ShowChange(link);
        Assert.DoesNotContain(LinkKind.DnsLink, s.Hidden);
    }
}
