using System.Text.Json;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Proposals;
using ArchSimulator.Core.Rules;
using ArchSimulator.Shared.Editor;

namespace ArchSimulator.Tests;

public class AnnotationTests
{
    private static EditorState Editor()
    {
        var st = new EditorState();
        st.Open(AutoLayout.Arrange(new ArchBuilder("t").Node("v", "vnet").Node("s", "subnet", "v").Node("a", "vm", "s").Node("b", "vm", "s").Arch));
        return st;
    }

    private static (double, double) Tip(EditorState st, string id) => AnnotationGeometry.At(st.Arch, st.Arch.Annotations.First(n => n.Id == id).End!);

    private static Annotation Callout(EditorState st)
    {
        var a = st.Arch.Find("a")!;
        return st.PlaceAnnotation(AnnotationKind.Callout, a.X + 50, a.Y + 20, a);
    }

    [Fact]
    public void Guardar_y_abrir_conserva_todos_los_tipos()
    {
        var st = Editor();
        foreach (var (k, _) in AnnotationGeometry.Kinds)
            st.PlaceAnnotation(k, 300, 300, st.Arch.Find("a"));
        st.EditAnnotation(st.SelectedId!, n =>
        {
            n.Text = "Ñandú\nsegunda línea";
            n.Style = new() { Size = 20, Color = "#b0271f" };
            n.Dashed = true;
        });
        Assert.Equal(ArchJson.Serialize(st.Arch), ArchJson.Serialize(st.Arch.Clone()));
        Assert.Equal(AnnotationGeometry.Kinds.Length, st.Arch.Annotations.Select(n => n.Id).Distinct().Count());
    }

    [Fact]
    public void Un_archivo_manipulado_no_mete_css_ni_rompe_el_lienzo()
    {
        var a = ArchJson.Deserialize(
            """
            {"nodes":[{"id":"a","service":"vm"}],"links":[],"annotations":[
              {"id":"a","kind":"note","text":null,"x":0,"y":0,"w":-5,"h":1e5,"fill":"red;x:url(//e)","stroke":"#12345g","strokeWidth":900,"style":{"size":999,"color":"x"},"end":{"x":1,"y":1,"target":"noexiste"}},
              {"id":"f","kind":"arrow","x":0,"y":0}, {"id":"g","kind":99,"x":0,"y":0}, {"id":"h","kind":"text","x":1e300,"y":0}, null]}
            """
        );
        var n = Assert.Single(a.Annotations);
        Assert.NotEqual("a", n.Id);
        Assert.Equal((16d, 20000d, 12d), (n.W, n.H, n.StrokeWidth));
        Assert.Null(n.Fill);
        Assert.Null(n.Stroke);
        Assert.Null(n.Style!.Color);
        Assert.Null(n.End!.Target);
        Assert.Equal("", n.Text);
        Assert.Empty(ArchJson.Deserialize("""{"nodes":[],"links":[],"annotations":null}""").Annotations);
    }

    [Fact]
    public void Las_anotaciones_no_cambian_la_validacion()
    {
        foreach (var t in Templates.All)
        {
            var a = t.Create();
            var date = new DateOnly(2026, 1, 1);
            string Run()
            {
                var r = new Evaluator().Evaluate(a, date);
                return JsonSerializer.Serialize(r.Gaps.Select(g => new { g.Rule.Id, g.Check }))
                    + r.Verdict
                    + JsonSerializer.Serialize(r.Scores.OrderBy(s => s.Key).Select(s => s.Value));
            }
            var before = Run();
            foreach (var (k, _) in AnnotationGeometry.Kinds)
            {
                var n = AnnotationGeometry.Create(k, 100, 100, a.Nodes[^1]);
                n.Id = a.NewId("n");
                n.Text = "0.0.0.0/0 backup";
                a.Annotations.Add(n);
            }
            foreach (var l in a.Links)
                l.Label = "público";
            Assert.Equal(before, Run());
        }
        var st = new EditorState();
        st.PlaceAnnotation(AnnotationKind.Note, 0, 0, null);
        Assert.False(st.IsEmpty);
        Assert.True(st.Dirty);
        Assert.Equal(Verdict.Vacia, st.Report.Verdict);
    }

    [Fact]
    public void La_punta_sigue_al_icono_y_el_globo_se_queda()
    {
        var st = Editor();
        var n = Callout(st);
        var a = st.Arch.Find("a")!;
        var (x, y) = Tip(st, n.Id);
        var box = (n.X, n.Y);
        Geometry.Move(st.Arch, a, 70, 30);
        st.Evaluate();
        Assert.Equal((x + 70, y + 30), Tip(st, n.Id));
        Assert.Equal(box, (n.X, n.Y));
        Assert.Equal((x + 70, y + 30), (n.End!.X, n.End.Y));
        Geometry.Resize(st.Arch, a, a.X + 300, a.Y + 200);
        Assert.Equal(LinkPath.Point(a, n.End.Anchor!), Tip(st, n.Id));
    }

    [Fact]
    public void Al_borrar_el_icono_la_punta_se_suelta_donde_estaba()
    {
        var st = Editor();
        var n = Callout(st);
        var tip = Tip(st, n.Id);
        st.Select("a");
        st.DeleteSelected();
        n = Assert.Single(st.Arch.Annotations);
        Assert.Null(n.End!.Target);
        Assert.Equal(tip, (n.End.X, n.End.Y));
        st.Undo();
        Assert.Equal("a", st.Arch.Annotations[0].End!.Target);
    }

    [Fact]
    public void Ordenar_y_las_propuestas_llevan_la_nota_con_su_elemento()
    {
        var st = Editor();
        var n = Callout(st);
        var a = st.Arch.Find("a")!;
        Geometry.Move(st.Arch, a, 500, 400);
        st.Evaluate();
        var (dx, dy) = (n.X - a.X, n.Y - a.Y);
        st.Mutate(x => AutoLayout.Arrange(x));
        Assert.Equal(dx, n.X - a.X, 6);
        Assert.Equal(dy, n.Y - a.Y, 6);
        var p = new Proposal
        {
            Add =
            [
                new()
                {
                    Id = "kv",
                    Service = "keyVault",
                    Name = "kv",
                },
                new() { Id = n.Id, Service = "vm" },
            ],
        };
        var r = ProposalApplier.Apply(st.Arch, p);
        Assert.Single(r.Errors);
        Assert.Equal(dx, r.Result.Annotations[0].X - r.Result.Find("a")!.X, 6);
    }

    [Fact]
    public void Lo_que_esta_dentro_de_un_contenedor_viaja_con_el()
    {
        var st = Editor();
        var v = st.Arch.Find("v")!;
        v.W = 800;
        v.H = 600;
        var inside = st.PlaceAnnotation(AnnotationKind.Note, v.X + 600, v.Y + 400, null);
        var outside = st.PlaceAnnotation(AnnotationKind.Note, v.X + 2000, v.Y, null);
        var (x, ox) = (inside.X, outside.X);
        Assert.Equal([inside], AnnotationGeometry.Inside(st.Arch, v));
        Geometry.Move(st.Arch, v, 40, 0, AnnotationGeometry.Inside(st.Arch, v));
        Assert.Equal((x + 40, ox), (inside.X, outside.X));
    }

    [Fact]
    public void Los_pasos_se_renumeran_y_se_reordenan()
    {
        var st = new EditorState();
        var ids = Enumerable.Range(0, 3).Select(i => st.PlaceAnnotation(AnnotationKind.Step, i * 50d, 0, null).Id).ToList();
        int[] Numbers() => [.. ids.Select(i => st.Arch.Annotations.FirstOrDefault(n => n.Id == i) is { } n ? AnnotationGeometry.StepNumber(st.Arch, n) : 0)];
        Assert.Equal([1, 2, 3], Numbers());
        st.Mutate(a => AnnotationGeometry.SetStepNumber(a, a.Annotations.First(n => n.Id == ids[2]), 1));
        Assert.Equal([2, 3, 1], Numbers());
        st.Select(ids[0]);
        st.DeleteSelected();
        Assert.Equal([0, 2, 1], Numbers());
    }

    [Fact]
    public void Duplicar_y_deshacer()
    {
        var st = Editor();
        var n = Callout(st);
        st.DuplicateSelected();
        var c = st.SelectedAnnotation!;
        Assert.NotEqual(n.Id, c.Id);
        Assert.Equal((n.X + 24, "a"), (c.X, c.End!.Target));
        st.Undo();
        Assert.Single(st.Arch.Annotations);
        Assert.Null(st.SelectedId);
        var f = st.PlaceAnnotation(AnnotationKind.Arrow, 0, 0, st.Arch.Find("a"));
        Assert.Equal("a", f.Start!.Target);
        st.DuplicateSelected();
        Assert.Null(st.SelectedAnnotation!.Start!.Target);
    }

    [Fact]
    public void Un_texto_vacio_no_se_queda_invisible()
    {
        var st = new EditorState();
        var n = st.PlaceAnnotation(AnnotationKind.Text, 0, 0, null);
        st.EditAnnotation(n.Id, x => x.Text = " ");
        Assert.Empty(st.Arch.Annotations);
        Assert.Null(st.SelectedId);
        var b = st.PlaceAnnotation(AnnotationKind.Rectangle, 0, 0, null);
        st.EditAnnotation(b.Id, x => x.Text = "");
        Assert.Single(st.Arch.Annotations);
    }

    [Fact]
    public void El_marco_solo_se_pulsa_por_el_borde_o_el_titulo()
    {
        var a = new Architecture();
        var z = AnnotationGeometry.Create(AnnotationKind.Zone, 0, 0, null);
        z.Text = "DMZ";
        Assert.True(z.Behind);
        Assert.False(AnnotationGeometry.Hit(a, z, 0, 0, 7));
        Assert.True(AnnotationGeometry.Hit(a, z, z.X + 2, 0, 7));
        Assert.True(AnnotationGeometry.Hit(a, z, z.X + 20, z.Y + 14, 7));
    }

    [Fact]
    public void La_caja_crece_hasta_que_cabe_el_texto()
    {
        var st = new EditorState();
        var n = st.PlaceAnnotation(AnnotationKind.Ellipse, 0, 0, null);
        st.EditAnnotation(n.Id, x => x.Text = string.Join(" ", Enumerable.Repeat("palabra", 60)));
        st.Text.Lines(n);
        var asked = st.Text.TakePending();
        st.Text.Learn(asked, [.. asked.Select(TextLayout.Estimate)]);
        Assert.True(st.Text.Settle(st.Arch));
        Assert.False(st.Text.Settle(st.Arch));
        Assert.True(n.H >= AnnotationGeometry.HeightFor(n, st.Text.Lines(n).Length));
        Assert.All(TextLayout.Estimate(new(new string('x', 500) + " fin", 100, 12, false, false)), l => Assert.True(l.Length <= 15));
    }

    [Fact]
    public void El_pico_del_globo_llega_al_punto_por_cualquier_lado()
    {
        var a = new Architecture();
        var n = AnnotationGeometry.Create(AnnotationKind.Callout, 0, 0, null);
        foreach (var (x, y) in new[] { (0, -200), (0, 200), (-300, 0), (300, 0), (290, 210) })
        {
            n.End = new(x, y);
            Assert.Contains($"L{x} {y}L", AnnotationGeometry.Draw(a, n, 1).Outline);
        }
        n.End = new(0, 0);
        Assert.DoesNotContain("L0 0L", AnnotationGeometry.Draw(a, n, 1).Outline);
    }

    [Fact]
    public void El_resumen_para_la_ia_respeta_el_limite()
    {
        var a = new Architecture { Links = [new() { Id = "l", Label = "réplica" }] };
        for (var i = 0; i < 5; i++)
            a.Annotations.Add(
                new()
                {
                    Id = $"n{i}",
                    Kind = AnnotationKind.Note,
                    Text = new('x', 1500),
                }
            );
        a.Annotations.Add(new() { Id = "r", Kind = AnnotationKind.Rectangle });
        var d = NotesDigest.Of(a);
        Assert.True(d.Trimmed);
        Assert.Equal(NotesDigest.MaxChars, d.Notes.Sum(n => n.Text.Length) + d.Labels["l"].Length);
        a.Annotations.RemoveRange(1, 4);
        Assert.False(NotesDigest.Of(a).Trimmed);
        Assert.Single(NotesDigest.Of(a).Notes);
    }
}
